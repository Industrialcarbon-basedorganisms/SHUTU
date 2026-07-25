using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace TiaOpennessWpf.Services;

/// <summary>
/// MCP 传输方式。
/// - Stdio：拉起 net48 子进程通过标准输入输出通信（最稳定）。
/// - Http：通过可配置的"访问地址"连接 MCP 服务器（服务器也可由本程序在本机启动）。
/// - Sse：远程 SSE 事件流（仅用于 AI 客户端配置向导展示，TiaMcpClient 内部把 Sse 当 Http 处理）。
/// </summary>
public enum McpTransport
{
    Http,
    Stdio,
    Sse,
}

/// <summary>
/// TIA Openness MCP 客户端。
/// - 启动时按需拉起本机 net48 服务器（--url 指定访问地址），随后通过 SSE 建立事件流并完成 initialize 握手；
/// - 调用工具时通过 POST /messages 发送请求，响应经 SSE 流回传。
/// 同时保留 stdio 传输作为可选项。
/// </summary>
public sealed class TiaMcpClient : IDisposable
{
    private readonly McpTransport _transport;
    private readonly string? _serverExe;
    private readonly Uri _baseUri;
    private readonly bool _launchLocal;
    private readonly bool _showTiaUi;

    // stdio 模式相关
    private Process? _process;
    private StreamWriter? _stdin;
    private StreamReader? _stdout;
    private Task? _readerTask;

    // http 模式相关
    private HttpClient? _http;
    private string? _messagesPath;          // 形如 /messages?sessionId=GUID
    private Task? _sseTask;
    // SSE 长连接的响应对象：持有底层 socket，必须在 Dispose 时显式释放，避免反复重连耗尽连接池。
    private System.Net.Http.HttpResponseMessage? _sseResp;
    // 本地托管服务器时生成的访问令牌。启动子进程时通过 --token 传入，并在本客户端的
    // 每个 HTTP 请求里以 Authorization: Bearer 带上，防止本机其他进程无鉴权驱动 TIA 危险工具。
    private readonly string? _authToken;

    private readonly object _lock = new();
    private int _idCounter = 1;
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _lifeCts = new();
    private readonly TaskCompletionSource<string> _endpointTcs = new();

    public bool IsStarted { get; private set; }

    /// <summary>
    /// 本地托管的服务器进程意外退出时触发（参数：退出码，可能为 null）。
    /// 由 MainViewModel 订阅，用于即时刷新 IsMcpRunning、Toast 提示用户、
    /// 避免用户在"显示运行中但实际已崩溃"的状态下点击工具等到 15 分钟超时。
    /// </summary>
    public event Action<int?>? ServerExited;

    public TiaMcpClient(string serverAddress, McpTransport transport, string? serverExe = null, bool launchLocal = true, bool showTiaUi = false)
    {
        _transport = transport;
        _serverExe = serverExe;
        _launchLocal = launchLocal;
        _showTiaUi = showTiaUi;
        // 不生成鉴权 token：本地托管的 HTTP/SSE 服务器以无鉴权模式运行，
        // 使外部 AI 客户端（zcode / Cursor / 通义灵码 等）可直接通过 SSE/HTTP 连接同一服务器。
        // 注意：服务器仅监听环回地址(127.0.0.1)，无 token 意味着本机进程均可经该端口驱动 TIA。
        _authToken = null;
        var addr = (serverAddress ?? "http://localhost:5180").TrimEnd('/') + "/";
        // 归一化 localhost -> 127.0.0.1：Windows 上 localhost 常解析到 IPv6(::1)，
        // 而 http.sys 绑定/URL 预留对 IPv4/IPv6 不匹配，会导致 WPF 连不上本机服务器。
        var tmp = new Uri(addr);
        if (tmp.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            addr = new UriBuilder(tmp) { Host = "127.0.0.1" }.Uri.ToString();
        _baseUri = new Uri(addr);
    }

    /// <summary>启动服务器（如需本机启动）并建立 MCP 连接（initialize 握手）。</summary>
    public async Task StartAsync()
    {
        if (IsStarted)
            return;
        if (_transport == McpTransport.Stdio)
            await StartStdioAsync();
        else
            await StartHttpAsync();
        IsStarted = true;
    }

    // ---------------------------------------------------------------------
    // stdio 模式
    // ---------------------------------------------------------------------

    private async Task StartStdioAsync()
    {
        if (string.IsNullOrEmpty(_serverExe) || !File.Exists(_serverExe))
            throw new FileNotFoundException("未找到 MCP 服务器进程：" + _serverExe, _serverExe);

        PinTargetTiaVersionEnv();

        _process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _serverExe,
                WorkingDirectory = Path.GetDirectoryName(_serverExe),
                Arguments = _showTiaUi ? "--with-ui" : "",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }
        };
        _process.Start();

        _stdin = new StreamWriter(_process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
        _stdout = new StreamReader(_process.StandardOutput.BaseStream, new UTF8Encoding(false));
        _readerTask = Task.Run(StdioReadLoop);

        await InitializeAsync();
    }

    private async Task StdioReadLoop()
    {
        try
        {
            if (_stdout == null) return;
            string? line;
            while (!_lifeCts.IsCancellationRequested && (line = await _stdout.ReadLineAsync()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (line.Length > 0 && line[0] == '\uFEFF') line = line.Substring(1);
                JsonElement doc;
                try { doc = JsonSerializer.Deserialize<JsonElement>(line); }
                catch { continue; }
                Dispatch(doc);
            }
            // 读到 EOF（服务器 stdout 关闭）但不是取消 —— 子进程退出了，让在途调用失败而不是空等超时
            if (!_lifeCts.IsCancellationRequested)
            {
                FailAllPending("MCP 服务器 stdout 已关闭（进程退出或管道断开）。请重新启动服务。");
                IsStarted = false;
                ServerExited?.Invoke(null);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // 之前的空 catch 会让 stdio 异常静默丢失，所有在途调用空等 15 分钟超时。
            // 现在写入诊断信息并通知 UI。
            if (!_lifeCts.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine("StdioReadLoop 异常: " + ex);
                FailAllPending("与 MCP 服务器的 stdio 连接异常: " + ex.Message);
                IsStarted = false;
                ServerExited?.Invoke(null);
            }
        }
    }

    // ---------------------------------------------------------------------
    // http(SSE) 模式
    // ---------------------------------------------------------------------

    private async Task StartHttpAsync()
    {
        if (_launchLocal && !string.IsNullOrEmpty(_serverExe) && File.Exists(_serverExe))
        {
            StartLocalServer();
            await WaitForReadyAsync();
        }

        _http = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            // 关键：禁用系统代理。否则本机 localhost/127.0.0.1 请求可能被 HTTP_PROXY 劫持而连不上。
            UseProxy = false
        })
{
    BaseAddress = _baseUri,
    // 服务端在工具执行前即返回 202，真正的响应经 SSE 回传，因此 POST 本身很快；
    // 此处放宽超时仅作兜底，避免极端情况下 POST 往返被截断。
    Timeout = TimeSpan.FromMinutes(10)
};
        // 本地托管时带 Bearer token，与服务端 --token 配对，防止本机其他进程无鉴权驱动 TIA。
        if (_authToken != null)
            _http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _authToken);

        // sseReq 用 using 包：HTTP 请求对象必须释放，否则反复连接累积句柄。
        using var sseReq = new HttpRequestMessage(HttpMethod.Get, "sse");
        // resp 持有底层 SSE 长连接 socket，整个会话期间都要保活（不能 using 在本作用域），
        // 故保存到 _sseResp 字段，Dispose 时统一释放。
        _sseResp = await _http.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead, _lifeCts.Token);
        _sseResp.EnsureSuccessStatusCode();
        var stream = await _sseResp.Content.ReadAsStreamAsync(_lifeCts.Token);
        _sseTask = Task.Run(() => SseReadLoop(stream));

        // 等待服务器通过 SSE 推送 endpoint 事件，拿到可用的 /messages 地址
        using var to = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var completed = await Task.WhenAny(_endpointTcs.Task, Task.Delay(Timeout.Infinite, to.Token));
        if (completed != _endpointTcs.Task)
            throw new InvalidOperationException("未能从 MCP 服务器获取 SSE endpoint，请检查访问地址是否正确或服务是否已启动。");
        _messagesPath = await _endpointTcs.Task;

        await InitializeAsync();
    }

    private void StartLocalServer()
    {
        // 启动前先杀掉可能仍占用端口的旧服务器进程，避免 "端口已被占用" FATAL
        KillExistingServerProcesses();

        PinTargetTiaVersionEnv();

        _process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _serverExe,
                WorkingDirectory = Path.GetDirectoryName(_serverExe),
                // 用 shell 启动，保证 TIA Portal 由 Openness 作为独立进程正常拉起（可打开项目）。
                // 黑窗由服务器在 Main 中通过 ShowWindow(SW_HIDE) 自行隐藏，不在此处 CreateNoWindow
                // （CreateNoWindow 会令 TIA Portal 子进程启动异常，导致打不开项目）。
                UseShellExecute = true,
                CreateNoWindow = false,
            },
            EnableRaisingEvents = true,
        };
        // 参数经 ArgumentList 数组传入（net10 支持），避免任何命令行拼接注入风险；
        // url 来自受控配置，--token 为本地生成的 GUID，均无外部攻击者输入。
        var args = _process.StartInfo.ArgumentList;
        args.Add("--url");
        args.Add(_baseUri.AbsoluteUri);
        if (_showTiaUi) args.Add("--with-ui");
        if (_authToken != null) { args.Add("--token"); args.Add(_authToken); }

        _process.Start();
        // 订阅子进程退出：运行期间服务器进程崩溃（端口冲突之外的异常、TIA COM 崩溃连累、OOM）时
        // 主动通知，避免 UI 仍显示"运行中"导致用户点击后空等 15 分钟超时。
        _process.Exited += (_, _) =>
        {
            int? code = null;
            try { code = _process.HasExited ? (int?)_process.ExitCode : null; } catch { }
            IsStarted = false;
            // 把所有在途调用置为异常，让等待的 UI 立即得到反馈而非超时。
            FailAllPending("MCP 服务器进程已退出（退出码 " + (code?.ToString() ?? "未知") + "）。请重新启动服务。");
            ServerExited?.Invoke(code);
        };
        // 记录本次启动的子进程 PID 到文件，供下次启动时精准清理（避免按进程名通杀误伤同名无关程序）。
        try
        {
            if (_process != null)
                File.WriteAllText(PidFilePath, _process.Id.ToString());
        }
        catch { /* 写 PID 文件失败不影响启动 */ }
    }

    /// <summary>多版本 TIA Portal 共存时，在启动 MCP 子进程前探测运行中的 TIA Portal 进程版本，
    /// 通过进程级环境变量 TIA_TARGET_VERSION 传给子进程（stdio 的 UseShellExecute=false 继承父环境，
    /// SSE 的 UseShellExecute=true 亦继承父进程环境块）。MCP 侧 Attach/EnsurePortal 会再次校正，
    /// 此处仅提供启动期的早期提示。用户已显式设置该环境变量时不覆盖。</summary>
    private static void PinTargetTiaVersionEnv()
    {
        try
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TIA_TARGET_VERSION")))
                return;

            int bestMajor = 0, bestMinor = 0;
            foreach (var proc in Process.GetProcessesByName("Siemens.Automation.Portal"))
            {
                try
                {
                    var path = proc.MainModule?.FileName;
                    if (string.IsNullOrEmpty(path)) continue;
                    foreach (var seg in path.Split('\\', '/'))
                    {
                        var s = seg.Trim();
                        if (!s.StartsWith("Portal V", StringComparison.OrdinalIgnoreCase)) continue;
                        var verText = s.Substring("Portal V".Length).Replace('_', '.');
                        var parts = verText.Split('.');
                        if (parts.Length == 0 || !int.TryParse(parts[0], out var major) || major <= 0) break;
                        int minor = 0;
                        if (parts.Length > 1) int.TryParse(parts[1], out minor);
                        if (major > bestMajor || (major == bestMajor && minor > bestMinor))
                        {
                            bestMajor = major;
                            bestMinor = minor;
                        }
                        break;
                    }
                }
                catch { /* 无权限读取 MainModule 等，跳过 */ }
                finally { try { proc.Dispose(); } catch { } }
            }
            if (bestMajor > 0)
            {
                var ver = bestMinor > 0 ? bestMajor + "." + bestMinor : bestMajor.ToString();
                Environment.SetEnvironmentVariable("TIA_TARGET_VERSION", ver);
            }
        }
        catch { /* 探测失败不影响启动 */ }
    }

    /// <summary>PID 文件路径（与服务器 exe 同目录）。
    /// 按端口隔离（文件名含端口号），避免两个 WPF 实例（配置了不同端口）同时运行时
    /// 共用同一个 PID 文件互相覆盖、进而误杀对方的服务器进程。</summary>
    private string PidFilePath
    {
        get
        {
            // 端口取自 _baseUri，安全字符（数字），可安全用于文件名。
            var port = _baseUri.IsDefaultPort ? "default" : _baseUri.Port.ToString();
            return Path.Combine(AppContext.BaseDirectory, "Server", "TiaOpennessMcp." + port + ".pid");
        }
    }

    /// <summary>
    /// 启动前清理上次本应用拉起的服务器进程，释放被占用的端口。
    /// 优先按 PID 文件精准清理（避免按进程名通杀误伤同名无关程序）；PID 文件不存在或失效时
    /// 回退到按名匹配并写日志，保证端口被占时仍能恢复。
    /// </summary>
    private void KillExistingServerProcesses()
    {
        try
        {
            var killed = new HashSet<int>();
            // ① 优先按 PID 文件精准清理（本应用上次启动的进程）
            try
            {
                if (File.Exists(PidFilePath))
                {
                    var pidText = File.ReadAllText(PidFilePath).Trim();
                    if (int.TryParse(pidText, out int pid) && pid > 0)
                    {
                        if (TryKillPid(pid))
                            killed.Add(pid);
                    }
                    try { File.Delete(PidFilePath); } catch { /* 删除失败无害 */ }
                }
            }
            catch { /* PID 文件读取失败，回退到按名匹配 */ }

            // ② 回退：按进程名匹配清理（处理 PID 文件缺失/失效、端口仍被占的情况）。
            //    跳过已杀的 pid 与本进程，避免重复操作。
            var myPid = Environment.ProcessId;
            foreach (var proc in Process.GetProcessesByName("TiaOpennessMcp"))
            {
                try
                {
                    if (proc.Id != myPid && !killed.Contains(proc.Id))
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(3000);
                        killed.Add(proc.Id);
                    }
                }
                catch { /* 进程可能已退出 */ }
            }
        }
        catch { /* 静默失败，不影响启动流程 */ }
    }

    /// <summary>尝试杀掉指定 PID 的进程（含子进程树），成功返回 true。</summary>
    private static bool TryKillPid(int pid)
    {
        try
        {
            var proc = Process.GetProcessById(pid);
            proc.Kill(entireProcessTree: true);
            proc.WaitForExit(3000);
            return true;
        }
        catch { /* 进程不存在或无权限 */ return false; }
    }

    private async Task WaitForReadyAsync()
    {
        using var hc = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        for (int i = 0; i < 40; i++)
        {
            // 如果服务器进程已退出，立刻报告不再空等
            if (_process != null && _process.HasExited)
            {
                var logPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TiaOpennessMcp", "TiaOpennessMcp.log");
                var logTip = "";
                try
                {
                    if (File.Exists(logPath))
                    {
                        using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var sr = new StreamReader(fs, Encoding.UTF8);
                        var lines = sr.ReadToEnd().Split('\n');
                        var last = lines.Where(l => l.Contains("FATAL") || l.Contains("Error") || l.Contains("失败")).TakeLast(3);
                        logTip = "\n服务器日志（最后几行）:\n" + string.Join("\n", last);
                    }
                }
                catch { }

                if (_process.ExitCode == 0)
                    throw new InvalidOperationException("MCP 服务器进程已退出（退出码 0）——可能端口被占用。" + logTip);
                else
                    throw new InvalidOperationException(
                        $"MCP 服务器进程意外退出（退出码 {_process.ExitCode}）。\n" +
                        "常见原因：1) 没有管理员权限注册 URL ACL；2) 端口被占用。\n" +
                        "请以管理员身份运行此程序一次，或查看服务器日志。" + logTip);
            }

            try
            {
                using var r = await hc.GetAsync(new Uri(_baseUri, "health"));
                if (r.IsSuccessStatusCode) return;
            }
            catch { }
            await Task.Delay(500);
        }
        throw new InvalidOperationException("本机 MCP 服务器启动超时，请检查访问地址端口是否被占用。");
    }

    private async Task SseReadLoop(Stream stream)
    {
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? line;
            string? evt = null;
            var dataLines = new List<string>();
            while (!_lifeCts.IsCancellationRequested && (line = await reader.ReadLineAsync()) != null)
            {
                if (line == string.Empty) // 一个 SSE 事件帧结束
                {
                    if (dataLines.Count > 0)
                    {
                        var data = string.Join("\n", dataLines);
                        if (evt == "endpoint")
                        {
                            _messagesPath = data.Trim();
                            _endpointTcs.TrySetResult(_messagesPath);
                        }
                        else if (evt == "message" || evt == null)
                        {
                            try
                            {
                                var doc = JsonSerializer.Deserialize<JsonElement>(data);
                                Dispatch(doc);
                            }
                            catch { /* 忽略无法解析的帧 */ }
                        }
                    }
                    evt = null;
                    dataLines.Clear();
                }
                else if (line.StartsWith("event:"))
                    evt = line.Substring(6).Trim();
                else if (line.StartsWith("data:"))
                    dataLines.Add(line.Substring(5).Trim());
                // ':' 开头为注释/keepalive，忽略；其它字段(id:/retry:)忽略
            }
            // 循环正常结束 = SSE 流被服务端关闭（不是本地取消）—— 通知在途调用失败，避免空等 15 分钟超时
            if (!_lifeCts.IsCancellationRequested)
            {
                FailAllPending("SSE 连接已关闭（MCP 服务器退出或网络中断）。请重新启动服务。");
                IsStarted = false;
                ServerExited?.Invoke(null);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // SSE 断流（网络抖动、服务端崩溃重启）原来会被静默吞掉，导致 _pending 中的 TaskCompletionSource
            // 永远不完成，用户表现为"点按钮转圈 15 分钟"。现在主动失败所有在途调用并通知 UI。
            if (!_lifeCts.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine("SseReadLoop 异常: " + ex);
                FailAllPending("SSE 连接异常: " + ex.Message);
                IsStarted = false;
                ServerExited?.Invoke(null);
            }
        }
    }

    // ---------------------------------------------------------------------
    // 公共调用
    // ---------------------------------------------------------------------

    /// <summary>调用一个 MCP 工具，返回 (文本, 是否出错)。
    /// 注意：不会自动启动服务器，需由用户在状态栏手动启动（见 MainViewModel.ToggleMcpCmd）。</summary>
    public async Task<(string text, bool isError)> CallToolAsync(string name, Dictionary<string, object?> arguments)
    {
        if (!IsStarted)
            throw new InvalidOperationException("MCP 服务未启动，请先在右下角状态栏启动服务。");

        var result = await CallInternalAsync("tools/call", new Dictionary<string, object?>
        {
            ["name"] = name,
            ["arguments"] = arguments,
        });

        string? text = null;
        bool isError = false;
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in content.EnumerateArray())
            {
                if (item.TryGetProperty("type", out var t) && t.GetString() == "text"
                    && item.TryGetProperty("text", out var tx))
                {
                    text = tx.GetString();
                }
            }
        }
        if (result.TryGetProperty("isError", out var err))
            isError = err.GetBoolean();

        return (text ?? string.Empty, isError);
    }

    private async Task InitializeAsync()
    {
        await CallInternalAsync("initialize", new Dictionary<string, object?>
        {
            ["protocolVersion"] = "2024-11-05",
            ["capabilities"] = new Dictionary<string, object?>(),
            ["clientInfo"] = new Dictionary<string, object?> { ["name"] = "TiaOpennessWpf", ["version"] = "1.0.0" },
        });
        await SendNotificationAsync("notifications/initialized");
    }

    private async Task<JsonElement> CallInternalAsync(string method, Dictionary<string, object?> parameters)
    {
        int id;
        TaskCompletionSource<JsonElement> tcs;
        lock (_lock)
        {
            id = _idCounter++;
            tcs = new TaskCompletionSource<JsonElement>();
            _pending[id] = tcs;
        }

        var msg = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        };

        await SendRequestAsync(JsonSerializer.Serialize(msg));

        using var reg = _lifeCts.Token.Register(() => tcs.TrySetCanceled());
        // 按调用超时：服务端无响应（如进程崩溃、SSE 断流）时给出明确错误，而非无限等待。
        var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromMinutes(15), _lifeCts.Token));
        if (completed != tcs.Task)
        {
            // 超时后从 pending 移除条目，避免长期运行字典缓慢增长；
            // 迟到的响应到达时 Dispatch 找不到 tcs（无害），客户端已通过异常知晓。
            lock (_lock) _pending.Remove(id);
            throw new TimeoutException("调用 MCP 工具超时（超过 15 分钟未收到响应），请检查 TIA Portal / MCP 服务器状态。");
        }
        return await tcs.Task;
    }

    private async Task SendNotificationAsync(string method)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
        });
        await SendRequestAsync(json);
    }

    private async Task SendRequestAsync(string json)
    {
        if (_transport == McpTransport.Stdio)
        {
            if (_stdin == null) throw new InvalidOperationException("客户端尚未启动。");
            await _stdin.WriteLineAsync(json);
        }
        else
        {
            if (_http == null || _messagesPath == null) throw new InvalidOperationException("尚未连接到 MCP 服务器。");
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(_messagesPath, content, _lifeCts.Token);
            // 202 Accepted：实际响应经 SSE 流回传
        }
    }

    private void Dispatch(JsonElement doc)
    {
        // 服务器会把 id 回显为字符串（idToken.ToString()），故同时兼容数字与字符串 id。
        if (!doc.TryGetProperty("id", out var idToken))
            return; // 通知（无 id），忽略

        int id;
        if (idToken.ValueKind == JsonValueKind.Number)
            id = (int)idToken.GetDouble();
        else if (idToken.ValueKind == JsonValueKind.String && int.TryParse(idToken.GetString(), out var sid))
            id = sid;
        else
            return;
        TaskCompletionSource<JsonElement>? tcs = null;
        lock (_lock)
        {
            if (_pending.TryGetValue(id, out var t))
            {
                tcs = t;
                _pending.Remove(id);
            }
        }
        if (tcs == null) return;

        if (doc.TryGetProperty("error", out var err))
            tcs.TrySetException(new InvalidOperationException(err.GetRawText()));
        else if (doc.TryGetProperty("result", out var res))
            tcs.TrySetResult(res);
        else
            tcs.TrySetResult(default);
    }

    /// <summary>把所有在途调用（_pending）置为异常。用于服务器进程崩溃时让等待的 UI 立即得到反馈。</summary>
    private void FailAllPending(string reason)
    {
        lock (_lock)
        {
            foreach (var kv in _pending)
            {
                try { kv.Value.TrySetException(new InvalidOperationException(reason)); } catch { }
            }
            _pending.Clear();
        }
    }

    /// <summary>
    /// 请求本地托管的 HTTP 服务器优雅退出：先 POST /shutdown（触发服务端 CloseTiaSession →
    /// _portal.Dispose() 关闭它经 Openness 启动的 TIA Portal 实例），再异步等待子进程退出。
    /// 用于版本切换/重连前，避免直接强杀导致 TIA Portal 变孤儿累积（会引发 "Connection to TiaPortal failed"）。
    /// 尽力而为：非本地 HTTP 托管、进程已退出、请求失败或超时均静默返回，由随后的 Dispose 兜底 Kill。
    /// 全程 await，不阻塞 UI 线程。
    /// </summary>
    public async Task ShutdownServerGracefullyAsync(int waitMs = 10000)
    {
        if (_transport != McpTransport.Http || !_launchLocal)
            return;
        var proc = _process;
        if (proc == null)
            return;
        try { if (proc.HasExited) return; } catch { return; }

        // 这是一次预期内的主动关闭：先摘掉退出回调与事件抛发，避免优雅退出被误报为"服务器意外退出"。
        ServerExited = null;
        try { proc.EnableRaisingEvents = false; } catch { }

        try
        {
            using var hc = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
            if (_authToken != null)
                hc.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _authToken);
            try { await hc.PostAsync(new Uri(_baseUri, "shutdown"), new StringContent("")).ConfigureAwait(false); }
            catch { /* 服务器可能已在退出中，忽略 */ }
        }
        catch { /* 尽力而为 */ }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < waitMs)
        {
            try { if (proc.HasExited) return; } catch { return; }
            await Task.Delay(200).ConfigureAwait(false);
        }
    }

    /// <summary>同步向本地 HTTP 服务器发送 /shutdown（用 Task.Run 包装避免 UI 线程与 async HttpClient 死锁），
    /// 短超时、尽力而为。供 Dispose（应用退出等同步路径）调用。</summary>
    private void TryGracefulShutdownServer()
    {
        try
        {
            var baseUri = _baseUri;
            var token = _authToken;
            Task.Run(async () =>
            {
                using var hc = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
                if (token != null)
                    hc.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                try { await hc.PostAsync(new Uri(baseUri, "shutdown"), new StringContent("")); } catch { }
            }).Wait(TimeSpan.FromSeconds(4));
        }
        catch { /* 尽力而为，失败由调用方兜底 Kill */ }
    }

    public void Dispose()
    {
        // 先取消：让读循环尽快退出，避免后续释放 stream 时它们还在读
        _lifeCts.Cancel();
        // 清理事件订阅：必须先于 Kill，否则 _process.Kill 触发的 Exited 回调
        // 会与下面的资源释放并发访问已释放对象（Dispose 竞态，见 Fix #7 + P1-3）。
        ServerExited = null;
        try { _stdin?.Dispose(); } catch { }

        // 进程清理：先关事件订阅避免回调，再 Kill。
        if (_process != null)
        {
            try { _process.EnableRaisingEvents = false; } catch { }
            try
            {
                if (!_process.HasExited)
                {
                    if (_transport == McpTransport.Http && _launchLocal)
                    {
                        // 关键修复：本地托管的 HTTP 服务器被强杀时，它经 Openness 启动的 TIA Portal
                        // 进程不会随之退出（TIA Portal 不是本子进程的子进程），会变孤儿累积，反复版本切换/
                        // 退出后触发 "Connection to TiaPortal failed"。因此先发 /shutdown 让服务器优雅退出
                        // （CloseTiaSession → _portal.Dispose() 关闭 TIA Portal），等待其退出后再兜底 Kill。
                        // 注：版本切换路径已在 ReconfigureAndConnectAsync 里异步优雅关闭过，此处通常瞬间返回。
                        TryGracefulShutdownServer();
                        if (!_process.WaitForExit(3000))
                            _process.Kill();
                    }
                    else
                    {
                        try { _process.StandardInput.Close(); } catch { }
                        if (!_process.WaitForExit(3000))
                            _process.Kill();
                    }
                }
            }
            catch { }
        }
        // 先释放 SSE 长连接响应对象（关闭底层 socket），令阻塞中的 ReadLineAsync 立即返回，
        // 这样下面的 _sseTask.Wait 能瞬间完成，而不是空等满 1 秒阻塞调用线程（常为退出时的 UI 线程）。
        try { _sseResp?.Dispose(); } catch { }
        try { _sseTask?.Wait(1000); } catch { }
        try { _process?.Dispose(); } catch { }
        try { _http?.Dispose(); } catch { }
        // Fix #6: 释放 CancellationTokenSource，避免定时器资源泄漏
        try { _lifeCts.Dispose(); } catch { }
        GC.SuppressFinalize(this);
    }
}
