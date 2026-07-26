using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace TiaOpennessMcp
{
    /// <summary>
    /// MCP 服务器版本信息：读 Assembly.GetName().Version，跟随 Directory.Build.props 的 VersionPrefix。
    /// 三条 initialize 路径（stdio / SSE / Streamable HTTP）共用，避免版本号硬编码不同步。
    /// </summary>
    internal static class McpServerInfo
    {
        public static string VersionString { get; } =
            (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)) ?? "1.0.0";
    }

    /// <summary>
    /// 多版本 TIA Portal 共存时的 Openness API 版本选择策略。
    ///
    /// Openness 铁律：进程一旦加载某版本的 Siemens.Engineering.dll 即锁定，决定驱动/接管
    /// 哪个版本的 TIA Portal，整个进程生命周期不可更换。因此必须在“首次加载 Openness
    /// 程序集之前”确定目标版本。
    ///
    /// 选择优先级：
    ///   1) 显式目标版本 Target（由项目文件后缀 .apXX 推断，或环境变量 TIA_TARGET_VERSION 指定）
    ///      —— 精确匹配，避免用高版本 API 打开低版本项目而触发“升级项目”。
    ///   2) 未指定时回退“取最高可用版本”（同一安装内 V14/V15/V15.1 取最高，避免低版本缺类型崩溃）。
    /// </summary>
    internal static class OpennessVersionPreference
    {
        private static (int major, int minor)? _target;
        private static bool _envChecked;

        /// <summary>本进程实际已加载的 Openness 内核(Siemens.Engineering)版本；null 表示尚未加载。
        /// 由 AssemblyResolve 在首次成功加载 Siemens.Engineering 时写入，之后不再变化——
        /// 代表本进程被锁定的真实内核版本，用于跨版本打开的安全网判断。</summary>
        public static (int major, int minor)? LoadedVersion { get; private set; }

        /// <summary>记录本进程锁定的内核版本（仅首次生效）。由 AssemblyResolve 调用。</summary>
        public static void SetLoadedVersion(int major, int minor)
        {
            if (LoadedVersion == null && major > 0)
                LoadedVersion = (major, minor);
        }

        /// <summary>目标 API 版本；null 表示未指定（回退取最高）。首次读取时惰性读环境变量 TIA_TARGET_VERSION。</summary>
        public static (int major, int minor)? Target
        {
            get
            {
                if (!_envChecked)
                {
                    _envChecked = true;
                    if (_target == null)
                    {
                        var v = Parse(Environment.GetEnvironmentVariable("TIA_TARGET_VERSION"));
                        if (v.HasValue) _target = v;
                    }
                }
                return _target;
            }
        }

        /// <summary>由项目文件路径(如 ...\项目1.ap15_1)推断并设置目标版本。
        /// 必须在首次加载 Openness 程序集(new TiaPortal / GetProcesses)之前调用才有效；
        /// 若程序集已加载则无效（版本已锁定）。项目后缀优先级高于环境变量。</summary>
        public static void SetFromProjectPath(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath)) return;
            var ext = Path.GetExtension(projectPath); // ".ap15_1" / ".ap18"
            if (string.IsNullOrEmpty(ext)) return;
            ext = ext.TrimStart('.');
            if (ext.StartsWith("ap", StringComparison.OrdinalIgnoreCase) && ext.Length > 2)
                ext = ext.Substring(2); // "15_1" / "18"
            var v = Parse(ext);
            if (v.HasValue)
            {
                _target = v;
                _envChecked = true; // 锁定，不再被环境变量覆盖
            }
        }

        /// <summary>显式设置目标版本（如由运行中的 TIA Portal 进程推断）。项目后缀/环境变量优先级更高。</summary>
        public static void SetTarget(int major, int minor)
        {
            if (major <= 0) return;
            _target = (major, minor);
            _envChecked = true;
        }

        /// <summary>解析 "15.1" / "15_1" / "V15.1" / "18" / "18.0.0.0" → (major, minor)。无法解析返回 null。</summary>
        public static (int major, int minor)? Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var s = text.Trim().TrimStart('V', 'v').Replace('_', '.');
            var parts = s.Split('.');
            if (parts.Length == 0 || !int.TryParse(parts[0], out var major) || major <= 0)
                return null;
            int minor = 0;
            if (parts.Length > 1) int.TryParse(parts[1], out minor);
            return (major, minor);
        }

        /// <summary>true 表示 (major,minor) 恰好等于目标版本。</summary>
        public static bool IsExactMatch(int major, int minor)
        {
            var t = Target;
            return t.HasValue && t.Value.major == major && t.Value.minor == minor;
        }

        /// <summary>SimaticML 文档应声明的 Engineering version 字符串（如 "V16" / "V15.1"）。
        /// 优先级：已加载内核版本(LoadedVersion，导入就是它执行的) &gt; 目标版本(Target) &gt; 历史默认 V18。
        /// 背景：XML 声明版本高于目标 Portal 会被 Import 拒收（老进新可以、新进老不行），
        /// 硬编码 V18 会导致 V16/V17 环境导入 LAD/DB 块失败，故改为跟随实际内核。
        /// 实际导入时 Siemens.Engineering 必已加载，LoadedVersion 几乎总是命中；
        /// 兜底 V18 仅为保持无法探测时的历史行为不变。</summary>
        public static string EngineeringVersionString
        {
            get
            {
                var v = LoadedVersion ?? Target;
                if (v.HasValue)
                    return "V" + v.Value.major + (v.Value.minor > 0 ? "." + v.Value.minor : "");
                return "V18";
            }
        }

        /// <summary>候选版本排序比较器：优先精确匹配目标版本，否则版本号高者优先。供 List.Sort 使用。</summary>
        public static int Compare((int major, int minor) a, (int major, int minor) b)
        {
            bool am = IsExactMatch(a.major, a.minor);
            bool bm = IsExactMatch(b.major, b.minor);
            if (am != bm) return am ? -1 : 1;
            if (a.major != b.major) return b.major.CompareTo(a.major);
            return b.minor.CompareTo(a.minor);
        }
    }

    /// <summary>
    /// Siemens.Engineering.dll 的运行时解析器。
    ///
    /// 背景：本程序编译时引用 Siemens.Engineering.dll（来自 TIA Portal Openness SDK），
    /// 但 Siemens 的 Openness 程序集不允许随开源项目再分发（LICENSE 已声明）。
    /// 因此 csproj 设 Private=false，不把 Siemens DLL 复制到 bin；运行时通过
    /// 本类从用户本机已安装的 TIA Portal（V15~V20）的 PublicAPI 目录动态加载。
    ///
    /// 用户机器必须已合法安装 TIA Portal（含 Openness 组件），与 LICENSE 第 25-27 行声明一致。
    /// </summary>
    internal static class OpennessAssemblyResolver
    {
        private static readonly string[] CandidatePaths = new[]
        {
            @"C:\Program Files\Siemens\Automation\Portal V20\PublicAPI\V20",
            @"C:\Program Files\Siemens\Automation\Portal V19\PublicAPI\V19",
            @"C:\Program Files\Siemens\Automation\Portal V18\PublicAPI\V18",
            @"C:\Program Files\Siemens\Automation\Portal V17\PublicAPI\V17",
            @"C:\Program Files\Siemens\Automation\Portal V16\PublicAPI\V16",
            @"C:\Program Files\Siemens\Automation\Portal V15.1\PublicAPI\V15.1",
            @"C:\Program Files\Siemens\Automation\Portal V15\PublicAPI\V15",
        };

        /// <summary>注册 AssemblyResolve 回调。必须在 Main 最早期调用，确保任何 Siemens.Engineering
        /// 类型首次被 JIT 之前 hook 已就位（否则会 FileNotFoundException）。</summary>
        public static void Register()
        {
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        private static System.Reflection.Assembly? OnAssemblyResolve(object? sender, ResolveEventArgs args)
        {
            // 仅处理 Siemens.* 程序集（Siemens.Engineering / Siemens.Engineering.Hmi 等）
            var name = new System.Reflection.AssemblyName(args.Name).Name;
            if (name == null || !name.StartsWith("Siemens.", StringComparison.OrdinalIgnoreCase))
                return null;

            // 收集所有存在的候选，按“优先精确匹配目标版本(项目后缀/环境变量)，否则取最高”排序。
            // 多版本共存时避免用高版本 API 打开低版本项目（会触发项目升级）。
            var found = new List<(int major, int minor, string path)>();
            foreach (var dir in CandidatePaths)
            {
                var path = Path.Combine(dir, name + ".dll");
                if (!File.Exists(path)) continue;
                var pv = OpennessVersionPreference.Parse(Path.GetFileName(dir)); // dir 末段如 V18 / V15.1
                found.Add((pv?.major ?? 0, pv?.minor ?? 0, path));
            }
            found.Sort((a, b) => OpennessVersionPreference.Compare((a.major, a.minor), (b.major, b.minor)));

            foreach (var entry in found)
            {
                var path = entry.path;
                try
                {
                    // 关键修复（多版本共存 0xC0000142）：在 LoadFrom 之前把目标版本目录钉到原生 DLL
                    // 搜索路径。Siemens.Engineering.dll 的原生依赖由 Windows 加载器按
                    // “应用基目录→System32→PATH” 查找；多版本共存时 PATH/系统目录会先命中“另一个版本”
                    // 的同名 native DLL，版本不匹配致其 DllMain 返回 FALSE → 进程 0xC0000142 硬崩溃
                    // （无法 try/catch 捕获）。钉到同版本目录后原生依赖精确命中，切换博图版本不再崩溃。
                    NativeDllSearch.PinDirectory(Path.GetDirectoryName(path));
                    Log.Write("OpennessAssemblyResolver: 从本机 TIA Portal 加载 " + name + " -> " + path);
                    var asm = System.Reflection.Assembly.LoadFrom(path);
                    // 内核程序集(Siemens.Engineering)首次成功加载即锁定本进程版本，记录其真实版本用于安全网判断。
                    if (string.Equals(name, "Siemens.Engineering", StringComparison.OrdinalIgnoreCase))
                        OpennessVersionPreference.SetLoadedVersion(entry.major, entry.minor);
                    return asm;
                }
                catch (Exception ex)
                {
                    Log.Write("OpennessAssemblyResolver: 加载 " + path + " 失败: " + ex.Message);
                }
            }
            Log.Write("OpennessAssemblyResolver: 未能在本机 TIA Portal 找到 " + name
                      + "。请确认已安装 TIA Portal（V15~V20，含 Openness 组件）。");
            return null;
        }
    }

    /// <summary>
    /// 把目标版本 TIA Portal Openness 的 PublicAPI 目录钉到原生 DLL 搜索路径。
    ///
    /// 背景：Siemens.Engineering.dll 经 Assembly.LoadFrom 加载后，其原生依赖（同目录下的 native
    /// 辅助 DLL）由 Windows 加载器按“应用基目录 → System32 → PATH”的默认顺序解析。当一台机器
    /// 安装了多个版本的博图（如 V17 + V18），系统 PATH / 系统目录中可能先命中“另一个版本”的同名
    /// native DLL，版本不匹配会使其 DllMain 返回 FALSE，进程随即以 0xC0000142
    /// (STATUS_DLL_INIT_FAILED) 硬崩溃——该错误无法用 try/catch 捕获，表现为“切换博图后 MCP 起不来”。
    ///
    /// 修复：在每次 Assembly.LoadFrom(dllPath) 之前调用 PinDirectory，把 dllPath 所在目录（及其上级
    /// Portal Vxx 目录）置入搜索路径最前：① SetDllDirectory 钉定主搜索目录；② 把这些目录前置进进程
    /// PATH，覆盖系统 PATH 里其它版本的同名 DLL，使原生依赖精确命中“同版本”目录。
    /// </summary>
    internal static class NativeDllSearch
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetDllDirectory(string lpPathName);

        private static readonly object _lock = new object();
        // 已前置进 PATH 的目录集合（避免重复拼接导致 PATH 无限增长）。
        private static readonly HashSet<string> _pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>把指定目录钉到原生 DLL 搜索路径（必须在 Assembly.LoadFrom 之前调用）。</summary>
        public static void PinDirectory(string dllDir)
        {
            if (string.IsNullOrEmpty(dllDir))
                return;
            try
            {
                if (!Directory.Exists(dllDir))
                    return;
            }
            catch { return; }

            lock (_lock)
            {
                // ① SetDllDirectory：将该目录插入原生 DLL 搜索路径（仅保留一个，调用即替换）。
                try { SetDllDirectory(dllDir); }
                catch { /* 极旧系统可能无此 API，忽略，仍依赖下面的 PATH 前置兜底 */ }

                // ② 前置进进程 PATH：覆盖系统 PATH 中其它版本的同名 native DLL，
                //    同时纳入上级 Portal Vxx 目录（部分版本的原生依赖放在该层而非 PublicAPI 下）。
                try { PrependToPath(dllDir); }
                catch { /* PATH 修改失败不阻断加载 */ }
            }
        }

        private static void PrependToPath(string dllDir)
        {
            // dllDir 形如 ...\Portal V18\PublicAPI\V18，上级 Portal V18 目录可能也含 native 依赖。
            var dirs = new List<string> { dllDir };
            try
            {
                var publicApiDir = Path.GetDirectoryName(dllDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var portalDir = string.IsNullOrEmpty(publicApiDir) ? null : Path.GetDirectoryName(publicApiDir);
                if (!string.IsNullOrEmpty(portalDir) && Directory.Exists(portalDir))
                    dirs.Add(portalDir);
            }
            catch { /* 路径解析失败仅放弃上级目录，主目录已钉定 */ }

            bool changed = false;
            foreach (var d in dirs)
            {
                if (!_pinned.Contains(d))
                {
                    _pinned.Add(d);
                    changed = true;
                }
            }
            if (!changed) return; // 已全部前置过，无需重拼 PATH

            var existing = Environment.GetEnvironmentVariable("PATH") ?? "";
            var segments = new List<string>();
            foreach (var s in existing.Split(';'))
            {
                var seg = s?.Trim();
                if (!string.IsNullOrEmpty(seg) && !dirs.Contains(seg, StringComparer.OrdinalIgnoreCase))
                    segments.Add(seg);
            }
            // 目标版本目录置最前，确保其 native 依赖优先于系统 PATH 中其它版本命中。
            var newPath = string.Join(";", dirs.Concat(segments));
            Environment.SetEnvironmentVariable("PATH", newPath);
        }
    }

    /// <summary>
    /// Entry point. Implements the MCP (Model Context Protocol) stdio transport:
    /// newline-delimited JSON-RPC 2.0 messages on stdin/stdout.
    /// </summary>
    public static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("kernel32.dll")]
        private static extern bool SetConsoleCtrlHandler(ConsoleCtrlDelegate handlerRoutine, bool add);

        private delegate bool ConsoleCtrlDelegate(int dwCtrlType);

        private const int SW_HIDE = 0;
        private const int CTRL_C_EVENT = 0;
        private const int CTRL_BREAK_EVENT = 1;
        private const int CTRL_CLOSE_EVENT = 2;

        private static readonly ManualResetEventSlim _shutdownSignal = new(initialState: false);

        // 关键：必须用静态字段持有 SetConsoleCtrlHandler 的委托，否则 P/Invoke 生成的临时
        // 委托对象会被 GC 回收，非托管回调在委托被回收后触发会导致 AccessViolation。
        private static readonly ConsoleCtrlDelegate _ctrlHandler = ConsoleCtrlHandler;

        /// <summary>隐藏当前进程的控制台窗口（仅隐藏窗口，不结束进程；stdout 仍可写入日志文件）。</summary>
        private static void HideConsoleWindow()
        {
            try
            {
                var hwnd = GetConsoleWindow();
                if (hwnd != IntPtr.Zero)
                    ShowWindow(hwnd, SW_HIDE);
            }
            catch { /* 某些环境下无控制台，忽略 */ }
        }

        private static bool ConsoleCtrlHandler(int dwCtrlType)
        {
            if (dwCtrlType == CTRL_C_EVENT || dwCtrlType == CTRL_BREAK_EVENT || dwCtrlType == CTRL_CLOSE_EVENT)
            {
                _shutdownSignal.Set();
                return true; // 已处理，阻止默认处理器立即终止进程
            }
            return false;
        }

        /// <summary>请求优雅退出：唤醒 Main 线程，使其执行 MiniHttpServer.Shutdown 与
        /// CloseTiaSession（释放 TIA Portal），从而在进程结束前关闭由 Openness 启动的 TIA Portal 实例。
        /// 供 HTTP /shutdown 端点调用 —— WPF 在版本切换/退出前先发此指令，避免强杀导致 TIA Portal 变孤儿累积
        /// （孤儿累积会引发 "Connection to TiaPortal failed"）。</summary>
        public static void RequestShutdown() => _shutdownSignal.Set();

        public static void Main(string[] args)
        {
            // 被 WPF 以 HTTP/SSE 模式拉起时不应弹出控制台黑窗。
            // 注意：TIA Portal 由 Openness 作为独立进程启动，隐藏本进程控制台不影响它打开项目。
            HideConsoleWindow();

            // 在任何 Siemens.Engineering 类型被 JIT 之前注册解析器。
            // 这样 csproj 可以 Private=false 不复制 Siemens DLL，避免违反 Openness 授权（再分发限制）。
            // 运行时从用户本机已安装的 TIA Portal 公共 API 目录加载。
            OpennessAssemblyResolver.Register();

            // Route all diagnostics to a log file. NEVER write to stdout (used by the MCP protocol).
            // 日志写到 %LOCALAPPDATA%\TiaOpennessMcp\，避免应用部署到 Program Files 时普通用户无写权限。
            var logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TiaOpennessMcp");
            try { System.IO.Directory.CreateDirectory(logDir); } catch { }
            Log.Init(Path.Combine(logDir, "TiaOpennessMcp.log"));

            try
            {
                // 解析参数：--url <地址> 启动 HTTP/SSE 传输（例如 http://localhost:5180）；
                // 不传则保持旧的 stdio 传输。HTTP 模式让 WPF 与外部 AI 客户端可通过"访问地址"连接本服务器。
                // --token <token>：可选的访问令牌。传了则所有非健康检查 HTTP 请求必须带
                //   Authorization: Bearer <token>，防止本机其他进程无鉴权驱动 TIA（下载/删除/保护等危险操作）。
                //   不传则不校验（向后兼容外部 AI 客户端直接拉起的场景）。WPF 本地托管时会传入。
                string url = null;
                bool withUi = false;
                string authToken = null;
                for (int i = 0; i < args.Length; i++)
                {
                    if ((args[i] == "--url" || args[i] == "-u") && i + 1 < args.Length)
                        url = args[++i];
                    else if (args[i] == "--with-ui")
                        withUi = true;
                    else if (args[i] == "--token" && i + 1 < args.Length)
                        authToken = args[++i];
                }
                TiaService.EnableUserInterface = withUi;
                MiniHttpServer.AuthToken = authToken;

                if (!string.IsNullOrWhiteSpace(url))
                {
                    Log.Write("TIA Openness MCP server (HTTP/SSE) starting on " + url
                              + (string.IsNullOrEmpty(authToken) ? " (无鉴权 - 兼容外部 AI 客户端)" : " (Bearer token 鉴权已启用)"));
                    // 端口绑定失败（端口被占/权限不足）时 Run 返回 false，必须立即退出进程，
                    // 否则 WPF 会误以为服务器已启动但实际无法接受连接，形成僵尸进程。
                    if (!MiniHttpServer.Run(url))
                    {
                        Log.Write("FATAL: HTTP 服务器启动失败（端口绑定失败），进程退出。");
                        return;
                    }
                    // 注册 Ctrl+C / Ctrl+Break / 控制台关闭 信号，让进程能优雅退出。
                    // 阻止信号立即终止进程，由 _shutdownSignal 统一控制退出时机。
                    SetConsoleCtrlHandler(_ctrlHandler, add: true);
                    Log.Write("HTTP 服务器已就绪，等待退出信号（Ctrl+C / WPF 退出指令）。");
                    _shutdownSignal.Wait();
                    Log.Write("收到退出信号，正在关闭 HTTP 服务器…");
                    MiniHttpServer.Shutdown();
                }
                else
                {
                    Log.Write("TIA Openness MCP server (stdio) starting.");
                    McpServer.Run();
                }
            }
            catch (Exception ex)
            {
                Log.Write("Fatal error: " + ex);
            }
            finally
            {
                // 进程退出前释放 TIA Portal Openness 会话，避免子进程僵尸 / 工程锁残留
                CloseTiaSession();
            }
        }

        /// <summary>安全释放 Openness 会话（Portal/Project/库）。TiaService.Close 内部已做空值/异常保护。</summary>
        private static void CloseTiaSession()
        {
            try { TiaService.Close(); }
            catch (Exception ex) { Log.Write("关闭 TIA 会话时异常（已忽略）: " + ex.Message); }
        }
    }

    /// <summary>
    /// Minimal MCP server implementation (stdio, JSON-RPC 2.0). No external MCP SDK required.
    /// </summary>
    public static class McpServer
    {
        // Current MCP protocol version understood by this server.
        private const string ProtocolVersion = "2024-11-05";

        public static void Run()
        {
            using (var reader = new StreamReader(Console.OpenStandardInput()))
            using (var writer = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true })
            {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        // Tolerate a UTF-8 BOM that some clients/prepend to the first message.
                        if (line.Length > 0 && line[0] == '\uFEFF')
                            line = line.Substring(1);
                        if (string.IsNullOrWhiteSpace(line))
                            continue;

                    JObject msg;
                    try
                    {
                        msg = JObject.Parse(line);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Failed to parse message: " + ex.Message);
                        continue;
                    }

                    string method = msg.Value<string>("method");
                    JToken idToken = msg["id"];
                    string id = idToken == null ? null : idToken.ToString();
                    JObject reqParams = msg["params"] as JObject ?? new JObject();

                    Log.Write("<- " + method);

                    try
                    {
                        switch (method)
                        {
                            case "initialize":
                                Send(writer, new JObject
                                {
                                    ["jsonrpc"] = "2.0",
                                    ["id"] = id,
                                    ["result"] = new JObject
                                    {
                                        // 回显客户端请求的协议版本（若客户端未传则用服务器默认），与 Streamable HTTP 路径行为一致
                                        ["protocolVersion"] = reqParams.Value<string>("protocolVersion") ?? ProtocolVersion,
                                        ["capabilities"] = new JObject
                                        {
                                            ["tools"] = new JObject()
                                        },
                                        ["serverInfo"] = new JObject
                                        {
                                            ["name"] = "tia-openness-mcp",
                                            // 版本号读 Assembly，跟随 Directory.Build.props 的 VersionPrefix
                                            ["version"] = McpServerInfo.VersionString
                                        }
                                    }
                                });
                                break;

                            case "notifications/initialized":
                            case "initialized":
                                // Client ack; nothing to reply.
                                break;

                            case "ping":
                                // MCP 协议保活探测：回空 result 即可（与 Streamable HTTP 路径一致）
                                Send(writer, new JObject
                                {
                                    ["jsonrpc"] = "2.0",
                                    ["id"] = id,
                                    ["result"] = new JObject()
                                });
                                break;

                            case "tools/list":
                                Send(writer, new JObject
                                {
                                    ["jsonrpc"] = "2.0",
                                    ["id"] = id,
                                    ["result"] = new JObject
                                    {
                                        ["tools"] = Tools.List()
                                    }
                                });
                                break;

                            case "tools/call":
                                string toolName = reqParams.Value<string>("name");
                                JObject args = reqParams["arguments"] as JObject ?? new JObject();
                                var (text, isError) = Tools.Call(toolName, args);
                                Send(writer, new JObject
                                {
                                    ["jsonrpc"] = "2.0",
                                    ["id"] = id,
                                    ["result"] = new JObject
                                    {
                                        ["content"] = new JArray(new JObject
                                        {
                                            ["type"] = "text",
                                            ["text"] = text
                                        }),
                                        ["isError"] = isError
                                    }
                                });
                                break;

                            default:
                                if (id != null)
                                {
                                    Send(writer, new JObject
                                    {
                                        ["jsonrpc"] = "2.0",
                                        ["id"] = id,
                                        ["error"] = new JObject
                                        {
                                            ["code"] = -32601,
                                            ["message"] = "Method not found: " + method
                                        }
                                    });
                                }
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                            Log.Write("Error handling " + method + ": " + ex);
                        if (id != null)
                        {
                            Send(writer, new JObject
                            {
                                ["jsonrpc"] = "2.0",
                                ["id"] = id,
                                ["error"] = new JObject
                                {
                                    ["code"] = -32603,
                                    ["message"] = "Internal server error"
                                }
                            });
                        }
                    }
                }
            }
        }

        private static void Send(StreamWriter writer, JObject message)
        {
            string json = message.ToString(Newtonsoft.Json.Formatting.None);
            Log.Write("-> " + json);
            writer.WriteLine(json);
        }
    }

    /// <summary>
    /// 极简 HTTP/SSE MCP 传输服务器。基于 .NET TcpListener（纯 Socket），不需要
    /// http.sys 内核驱动或管理员权限。客户端通过 GET /sse 建立 SSE 事件流，
    /// 再 POST /messages?sessionId=... 发送 MCP 请求，响应经 SSE 流回传。
    /// </summary>
    public static class MiniHttpServer
    {
        private const string ProtocolVersion = "2024-11-05";

        /// <summary>
        /// 可选的 Bearer 访问令牌。null 表示不校验（向后兼容外部 AI 客户端直接拉起）；
        /// 非 null 时所有非健康检查请求必须带 Authorization: Bearer &lt;token&gt;。
        /// 由 Main 解析 --token 参数后赋值。WPF 本地托管时传入，防止本机其他进程无鉴权驱动 TIA。
        /// </summary>
        public static volatile string AuthToken;

        // sessionId -> SSE 会话（持有输出网络流）
        private static readonly ConcurrentDictionary<string, Session> Sessions = new();

        // 序列化工具调用，避免后台并发访问静态 TIA 会话状态（_portal/_project）。
        private static readonly object _toolLock = new();

        // 用于优雅关闭
        private static TcpListener? _listener;
        private static readonly CancellationTokenSource _cts = new();

        public static bool Run(string baseUrl)
        {
            var uri = new Uri(baseUrl);
            var endpoint = new IPEndPoint(IPAddress.Loopback, uri.Port);
            _listener = new TcpListener(endpoint);
            // Windows 上允许端口重用（旧 Server 异常退出后僵尸 socket 仍占用端口时仍可绑定）
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Server.ExclusiveAddressUse = false;
            try
            {
                _listener.Start();
            }
            catch (Exception ex)
            {
                Log.Write("FATAL: 无法绑定端口 " + uri.Port + " — " + ex.Message);
                return false;
            }

            Log.Write("MCP HTTP/SSE server listening on " + baseUrl);

            // 后台接受连接，不限 http.sys，不需要管理员权限。
            var token = _cts.Token;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        var client = _listener.AcceptTcpClient();
                        ThreadPool.QueueUserWorkItem(__ => HandleClient(client));
                    }
                    catch (OperationCanceledException) { break; }
                    catch (ObjectDisposedException)
                    {
                        // listener 已被 Shutdown 关闭 —— 正常退出路径
                        if (!token.IsCancellationRequested)
                            Log.Write("TcpListener disposed, accept loop exiting.");
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (token.IsCancellationRequested) break;
                        // 瞬时异常（ThreadPool 饱和、socket 错误）不应让 accept 循环永久退出，
                        // 否则服务器会"假死"：进程不退出、旧连接不接收新请求、主线程仍卡在 Wait。
                        // 记日志后短暂等待再重试。
                        Log.Write("TcpListener accept error (will retry): " + ex.Message);
                        try { Thread.Sleep(500); } catch { }
                    }
                }
            });
            return true;
        }

        /// <summary>优雅关闭 HTTP 服务器，停止接受新连接并关闭会话。</summary>
        public static void Shutdown()
        {
            _cts.Cancel();
            try { _listener?.Stop(); } catch { }
            // 关闭所有活跃 SSE 会话
            foreach (var kvp in Sessions)
            {
                try { kvp.Value.Stream?.Dispose(); } catch { }
            }
            Sessions.Clear();
            Log.Write("HTTP 服务器已关闭。");
        }

        private static void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                {
                    // 设读写超时，防止恶意/卡死客户端连上后不发包，导致处理线程永久阻塞在
                    // ReadLine，进而耗尽 ThreadPool（每个悬挂连接占一个线程）。30s 足够正常握手。
                    client.ReceiveTimeout = 30000;
                    client.SendTimeout = 30000;
                    var stream = client.GetStream();
                    var req = ParseRequest(stream);
                    if (req == null) return; // 无法解析请求

                    // 详细记录每个 HTTP 请求（method/path/query/所有头/body），用于诊断 Qoder 等客户端的握手行为。
                    var debugLine = "<- HTTP " + req.Method + " " + req.Path;
                    if (!string.IsNullOrEmpty(req.Query)) debugLine += "?" + req.Query;
                    Log.Write(debugLine);
                    foreach (var h in req.Headers)
                        Log.Write("   H| " + h.Key + ": " + h.Value);
                    if (req.Body.Length > 0)
                    {
                        var bodyPreview = Encoding.UTF8.GetString(req.Body);
                        if (bodyPreview.Length > 500) bodyPreview = bodyPreview.Substring(0, 500) + "...(truncated)";
                        Log.Write("   B| " + bodyPreview);
                    }

                    // 从请求中提取 Origin，用于 CORS 响应头回显。
                    // withCredentials:true 时不能用 *，必须回显精确 Origin。
                    var origin = req.Headers.TryGetValue("Origin", out var o) ? o : null;

                    // CORS 预检请求：部分客户端（如 Qoder）配置 withCredentials:true 时
                    // 会在 SSE/POST 之前发 OPTIONS 预检，不处理会导致连接失败。
                    if (req.Method == "OPTIONS")
                    {
                        WriteCorsPreflight(stream, origin);
                        return;
                    }
                    if (req.Path == "/health" || req.Path == "/")
                    {
                        WriteResponse(stream, 200, "text/plain; charset=utf-8", "ok", origin);
                        return;
                    }

                    // Bearer token 鉴权：若启用 AuthToken，所有非健康检查请求必须带匹配的 Authorization 头。
                    // 防止本机其他进程无鉴权调用 tia_download/tia_delete_device/tia_protect_block 等危险工具。
                    // OPTIONS 预检已在上文放行（CORS 需要）。
                    if (!string.IsNullOrEmpty(AuthToken))
                    {
                        var authHeader = req.Headers.TryGetValue("Authorization", out var ah) ? ah : null;
                        var provided = authHeader != null && authHeader.StartsWith("Bearer ", StringComparison.Ordinal)
                            ? authHeader.Substring("Bearer ".Length).Trim()
                            : null;
                        if (!ConstantTimeEquals(provided, AuthToken))
                        {
                            Log.Write("REJECTED: 鉴权失败（Authorization 不匹配或缺失）, path=" + req.Path);
                            WriteResponse(stream, 401, "application/json", "{\"error\":\"unauthorized\"}", origin);
                            return;
                        }
                    }

                    if (req.Path == "/sse" && req.Method == "GET")
                    {
                        OpenSse(stream, origin);
                        return;
                    }
                    // 优雅关闭端点：WPF 在版本切换/退出前先发此指令，触发 Program.RequestShutdown()
                    // → CloseTiaSession → _portal.Dispose()，让本进程启动的 TIA Portal 实例干净关闭，
                    // 再由 WPF 兜底 Kill。避免强杀 MCP 时 TIA Portal 变孤儿累积导致 "Connection to TiaPortal failed"。
                    if (req.Path == "/shutdown" && (req.Method == "POST" || req.Method == "GET"))
                    {
                        WriteResponse(stream, 200, "application/json", "{\"ok\":true}", origin);
                        Log.Write("收到 /shutdown 优雅关闭指令，正在触发进程退出（将关闭已启动的 TIA Portal）…");
                        Program.RequestShutdown();
                        return;
                    }
                    if (req.Path == "/messages" && req.Method == "POST")
                    {
                        HandlePost(req, stream, origin);
                        return;
                    }
                    // Streamable HTTP 传输（MCP 2025-03-26）：客户端直接 POST JSON-RPC 到 /mcp，
                    // 服务器以 JSON 响应。无需 SSE 长连接，彻底规避 Qoder 等 Go/Node 客户端的 SSE 解析兼容性问题。
                    if (req.Path == "/mcp" && req.Method == "POST")
                    {
                        HandleStreamableHttp(req, stream, origin);
                        return;
                    }
                    if (req.Path == "/mcp" && req.Method == "DELETE")
                    {
                        WriteResponse(stream, 200, "application/json", "{}", origin);
                        return;
                    }
                    WriteResponse(stream, 404, "text/plain", "not found", origin);
                }
            }
            catch (Exception ex)
            {
                Log.Write("MiniHttp error: " + ex.Message);
            }
        }

        // --------------------------- HTTP 解析 ---------------------------

        private sealed class HttpReq
        {
            public string Method = string.Empty;
            public string Path = string.Empty;
            public string Query = string.Empty;
            public readonly Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
            public byte[] Body = Array.Empty<byte>();
        }

        /// <summary>从 NetworkStream 解析 HTTP/1.x 请求（行+头+体）。不完整或非法时返回 null。</summary>
        private static HttpReq ParseRequest(NetworkStream stream)
        {
            var req = new HttpReq();
            // 读请求行
            var line = ReadLine(stream);
            if (string.IsNullOrEmpty(line)) return null;
            var parts = line.Split(' ');
            if (parts.Length < 2) return null;
            req.Method = parts[0].ToUpperInvariant();
            var pathAndQuery = parts[1];
            var qIdx = pathAndQuery.IndexOf('?');
            req.Path = qIdx >= 0 ? pathAndQuery.Substring(0, qIdx) : pathAndQuery;
            req.Query = qIdx >= 0 ? pathAndQuery.Substring(qIdx + 1) : string.Empty;

            // 读头部
            while (true)
            {
                line = ReadLine(stream);
                if (string.IsNullOrEmpty(line)) break; // 空行结束头部
                var col = line.IndexOf(':');
                if (col > 0)
                    req.Headers[line.Substring(0, col).Trim()] = line.Substring(col + 1).Trim();
            }

            // 读 body
            if (req.Headers.TryGetValue("Content-Length", out var clStr) && int.TryParse(clStr, out var cl) && cl > 0)
            {
                req.Body = new byte[cl];
                ReadFully(stream, req.Body, 0, cl);
            }

            return req;
        }

        private static string ReadLine(NetworkStream stream)
        {
            var sb = new StringBuilder(256);
            int b;
            while ((b = stream.ReadByte()) >= 0)
            {
                if (b == '\n') break;
                if (b != '\r') sb.Append((char)b);
            }
            return b < 0 && sb.Length == 0 ? null : sb.ToString();
        }

        private static void ReadFully(NetworkStream stream, byte[] buf, int off, int len)
        {
            int read = 0;
            while (read < len)
            {
                int n = stream.Read(buf, off + read, len - read);
                if (n <= 0) break;
                read += n;
            }
        }

        // --------------------------- SSE ---------------------------

        private static void OpenSse(NetworkStream stream, string origin = null)
        {
            // 发送 SSE 响应头。
            // 必须使用 Transfer-Encoding: chunked —— HTTP/1.1 规范下，没有 Content-Length
            // 且非 chunked 的 keep-alive 响应，body 长度无法界定。Node.js(undici)/Go 等
            // 严格遵循规范的 HTTP 客户端会认为 body 为空，导致 SSE 事件永远收不到。
            // curl 和浏览器对 text/event-stream 有特殊兼容处理，但 MCP 客户端不一定有。
            var headers = "HTTP/1.1 200 OK\r\n" +
                          "Content-Type: text/event-stream\r\n" +
                          "Cache-Control: no-cache\r\n" +
                          "Connection: keep-alive\r\n" +
                          "Transfer-Encoding: chunked\r\n" +
                          "mcp-protocol-version: " + ProtocolVersion + "\r\n" +
                          CorsHeaders(origin) + "\r\n";
            var hdrBytes = Encoding.ASCII.GetBytes(headers);
            stream.Write(hdrBytes, 0, hdrBytes.Length);
            stream.Flush();

            var sessionId = Guid.NewGuid().ToString("N");
            var session = new Session { Id = sessionId, Stream = stream };
            Sessions[sessionId] = session;

            SendEvent(session, "endpoint", "/messages?sessionId=" + sessionId);

            try
            {
                while (true)
                {
                    Thread.Sleep(15000);
                    // SSE 注释式 keepalive，通过 chunked 编码写入。
                    // 已关闭则退出（message 线程触发 IOException 后会标记 Closed）
                    if (session.Closed) break;
                    WriteChunk(session, ": keepalive\r\n\r\n");
                }
            }
            catch { /* 客户端断开 */ }
            finally
            {
                // 关键：先标记 Closed 再关 Stream，避免 message 线程在 lock 内撞上 ObjectDisposed
                session.Closed = true;
                Sessions.TryRemove(sessionId, out _);
                try { stream.Close(); } catch { }
            }
        }

        private static void HandlePost(HttpReq req, NetworkStream stream, string origin = null)
        {
            string sessionId = null;
            if (!string.IsNullOrEmpty(req.Query))
            {
                foreach (var kv in req.Query.Split('&'))
                {
                    var p = kv.Split('=');
                    if (p.Length == 2 && p[0] == "sessionId")
                        sessionId = Uri.UnescapeDataString(p[1]);
                }
            }

            if (sessionId == null || !Sessions.TryGetValue(sessionId, out var session))
            {
                WriteResponse(stream, 404, "text/plain", "unknown session", origin);
                return;
            }

            var body = Encoding.UTF8.GetString(req.Body);
            JObject msg;
            try { msg = JObject.Parse(body); }
            catch
            {
                // JSON-RPC 规范：解析失败必须回 -32700 Parse error（JSON 对象，而非纯文本），
                // 否则严格遵循规范的客户端永远收不到结构化错误，只能靠超时。
                WriteResponse(stream, 400, "application/json",
                    "{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32700,\"message\":\"Parse error\"}}",
                    origin);
                return;
            }

            string method = msg.Value<string>("method") ?? "";
            JToken idToken = msg["id"];
            string id = idToken == null ? null : idToken.ToString();
            JObject reqParams = msg["params"] as JObject ?? new JObject();

            Log.Write("<- " + method);

            try
            {
                switch (method)
                {
                    case "initialize":
                        Enqueue(session, Response(id, new JObject
                        {
                            // 回显客户端请求的协议版本（若客户端未传则用服务器默认）
                            ["protocolVersion"] = reqParams.Value<string>("protocolVersion") ?? ProtocolVersion,
                            ["capabilities"] = new JObject { ["tools"] = new JObject() },
                            ["serverInfo"] = new JObject { ["name"] = "tia-openness-mcp", ["version"] = McpServerInfo.VersionString }
                        }));
                        break;
                    case "notifications/initialized":
                    case "initialized":
                        break;
                    case "ping":
                        // MCP 协议保活探测：回空 result 即可
                        Enqueue(session, Response(id, new JObject()));
                        break;
                    case "tools/list":
                        Enqueue(session, Response(id, new JObject { ["tools"] = Tools.List() }));
                        break;
                    case "tools/call":
                        string toolName = reqParams.Value<string>("name") ?? "";
                        JObject args = reqParams["arguments"] as JObject ?? new JObject();
                        // 关键修复：立即返回 202，工具在后台线程执行，结果经 SSE 回传。
                        // 否则首个慢调用（连接/接管 TIA Portal、首次编译/下载）会阻塞 POST 直到工具跑完，
                        // 客户端 HttpClient 默认 30s 超时会在服务端完成前中断请求，造成
                        // “第一次失败、第二次才成功”的现象（服务端其实已缓存会话，第二次很快）。
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try
                            {
                                string rId = id;
                                string resultText;
                                bool resultIsError;
                                lock (_toolLock)
                                {
                                    (resultText, resultIsError) = Tools.Call(toolName, args);
                                }
                                Log.Write("-> tools/call " + toolName + " isError=" + resultIsError);
                                Enqueue(session, Response(rId, new JObject
                                {
                                    ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = resultText }),
                                    ["isError"] = resultIsError
                                }));
                            }
                            catch (Exception ex)
                            {
                                Log.Write("Error in tools/call " + toolName + ": " + ex);
                                Enqueue(session, new JObject
                                {
                                    ["jsonrpc"] = "2.0",
                                    ["id"] = id,
                                    ["error"] = new JObject { ["code"] = -32603, ["message"] = "Internal server error" }
                                });
                            }
                        });
                        break;
                    default:
                        if (id != null)
                            Enqueue(session, new JObject
                            {
                                ["jsonrpc"] = "2.0",
                                ["id"] = id,
                                ["error"] = new JObject { ["code"] = -32601, ["message"] = "Method not found: " + method }
                            });
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Error handling " + method + ": " + ex);
                if (id != null)
                    Enqueue(session, new JObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = id,
                        ["error"] = new JObject { ["code"] = -32603, ["message"] = "Internal server error" }
                    });
            }

            // POST 返回 202，真正响应经 SSE 流回传
            WriteResponse(stream, 202, "text/plain", string.Empty, origin);
        }

        // --------------------------- 工具方法 ---------------------------

        private static JObject Response(string id, JObject result)
            => new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

        private static void Enqueue(Session session, JObject message)
        {
            try { SendEvent(session, "message", message.ToString(Newtonsoft.Json.Formatting.None)); }
            catch (Exception ex) { Log.Write("Enqueue failed: " + ex); }
        }

        private static void SendEvent(Session session, string name, string data)
            => WriteChunk(session, "event: " + name + "\r\ndata: " + data + "\r\n\r\n");

        /// <summary>
        /// 以 HTTP chunked transfer encoding 格式写入一块数据。
        /// 格式: {hex-size}\r\n{data}\r\n
        /// 这是让 Node.js(undici/fetch)、Go 等严格 HTTP/1.1 客户端正确读取
        /// 流式 SSE 响应的关键 —— 它们依赖 Transfer-Encoding 或 Content-Length
        /// 来界定 body，两者都没有时会认为 body 为空。
        /// </summary>
        /// <param name="session">SSE 会话。Closed 标志避免在已关闭 Stream 上写触发 ObjectDisposed。</param>
        private static void WriteChunk(Session session, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (session.Closed) return;
            var bytes = Encoding.UTF8.GetBytes(text);
            var chunkHeader = bytes.Length.ToString("X") + "\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(chunkHeader);
            var footerBytes = Encoding.ASCII.GetBytes("\r\n");
            var stream = session.Stream;
            lock (stream)
            {
                if (session.Closed) return; // 双检：lock 内再确认一次
                try
                {
                    stream.Write(headerBytes, 0, headerBytes.Length);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Write(footerBytes, 0, footerBytes.Length);
                    stream.Flush();
                }
                catch (IOException)
                {
                    // 客户端已断开：标记会话已关闭，让 keepalive 循环也尽快退出
                    session.Closed = true;
                }
                catch (ObjectDisposedException)
                {
                    session.Closed = true;
                }
            }
        }

        /// <summary>
        /// 处理 Streamable HTTP 传输的 POST /mcp 请求。
        /// 客户端直接 POST JSON-RPC 消息，服务器以 JSON 响应。
        /// 这是 MCP 2025-03-26 引入的新传输方式，比 SSE 更简单可靠。
        /// </summary>
        private static void HandleStreamableHttp(HttpReq req, NetworkStream stream, string origin = null)
        {
            var body = Encoding.UTF8.GetString(req.Body);
            JObject msg;
            try { msg = JObject.Parse(body); }
            catch
            {
                WriteResponse(stream, 400, "application/json",
                    "{\"jsonrpc\":\"2.0\",\"error\":{\"code\":-32700,\"message\":\"Parse error\"}}", origin);
                return;
            }

            string method = msg.Value<string>("method") ?? "";
            JToken idToken = msg["id"];
            JObject reqParams = msg["params"] as JObject ?? new JObject();

            Log.Write("<- [streamable] " + method + " (id=" + (idToken ?? "null") + ")");

            // 通知类消息（无 id）直接返回 202 Accepted
            if (idToken == null)
            {
                WriteResponse(stream, 202, "application/json", "", origin);
                return;
            }

            JObject response;
            string extraHeaders = null;

            try
            {
                switch (method)
                {
                    case "initialize":
                        // 协商协议版本：优先回显客户端请求的版本
                        var clientVersion = reqParams.Value<string>("protocolVersion") ?? ProtocolVersion;
                        response = new JObject
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = idToken,
                            ["result"] = new JObject
                            {
                                ["protocolVersion"] = clientVersion,
                                ["capabilities"] = new JObject
                                {
                                    ["tools"] = new JObject(),
                                    ["logging"] = new JObject()
                                },
                                ["serverInfo"] = new JObject { ["name"] = "tia-openness-mcp", ["version"] = McpServerInfo.VersionString }
                            }
                        };
                        // Streamable HTTP 规范要求 initialize 响应包含 Mcp-Session-Id
                        extraHeaders = "Mcp-Session-Id: " + Guid.NewGuid().ToString("N") + "\r\n";
                        break;

                    case "tools/list":
                        response = new JObject
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = idToken,
                            ["result"] = new JObject { ["tools"] = Tools.List() }
                        };
                        break;

                    case "tools/call":
                        string toolName = reqParams.Value<string>("name") ?? "";
                        JObject toolArgs = reqParams["arguments"] as JObject ?? new JObject();
                        Log.Write("   calling tool: " + toolName);
                        // 与 SSE/POST 路径一致：序列化工具调用，避免并发访问 TIA 静态会话状态
                        // （_portal/_project/_software）产生竞态。Streamable HTTP 路径此前漏加锁。
                        string resultText; bool resultIsError;
                        lock (_toolLock)
                        {
                            (resultText, resultIsError) = Tools.Call(toolName, toolArgs);
                        }
                        response = new JObject
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = idToken,
                            ["result"] = new JObject
                            {
                                ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = resultText }),
                                ["isError"] = resultIsError
                            }
                        };
                        break;

                    case "ping":
                        response = new JObject
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = idToken,
                            ["result"] = new JObject()
                        };
                        break;

                    default:
                        response = new JObject
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = idToken,
                            ["error"] = new JObject { ["code"] = -32601, ["message"] = "Method not found: " + method }
                        };
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Error handling [streamable] " + method + ": " + ex);
                response = new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = idToken,
                    ["error"] = new JObject { ["code"] = -32603, ["message"] = "Internal server error" }
                };
            }

            var responseJson = response.ToString(Newtonsoft.Json.Formatting.None);
            Log.Write("-> [streamable] " + responseJson);
            WriteResponse(stream, 200, "application/json", responseJson, origin, extraHeaders);
        }

        private static void WriteResponse(NetworkStream stream, int statusCode, string contentType, string body, string origin = null, string extraHeaders = null)
        {
            var bodyBytes = Encoding.UTF8.GetBytes(body);
            var statusText = statusCode switch { 200 => "OK", 202 => "Accepted", 400 => "Bad Request", 404 => "Not Found", _ => "Unknown" };
            var header = $"HTTP/1.1 {statusCode} {statusText}\r\n" +
                         $"Content-Type: {contentType}\r\n" +
                         $"Content-Length: {bodyBytes.Length}\r\n" +
                         "Connection: close\r\n" +
                         "mcp-protocol-version: " + ProtocolVersion + "\r\n" +
                         (extraHeaders ?? "") +
                         CorsHeaders(origin) + "\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (bodyBytes.Length > 0)
                stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }

        /// <summary>
        /// 返回 CORS 响应头。当启用 AuthToken 时，仅允许受信任的本地回环来源，防止外部页面跨域攻击。
        /// </summary>
        private static string CorsHeaders(string origin = null)
        {
            var allowOrigin = GetCorsOrigin(origin);
            return "Access-Control-Allow-Origin: " + allowOrigin + "\r\n" +
                   "Access-Control-Allow-Credentials: true\r\n" +
                   "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                   "Access-Control-Allow-Headers: Content-Type, Accept, Last-Event-ID\r\n";
        }

        /// <summary>处理 CORS 预检请求（OPTIONS），直接返回 204 + CORS 头。</summary>
        private static void WriteCorsPreflight(NetworkStream stream, string origin = null)
        {
            var allowOrigin = GetCorsOrigin(origin);
            var header = "HTTP/1.1 204 No Content\r\n" +
                         "Access-Control-Allow-Origin: " + allowOrigin + "\r\n" +
                         "Access-Control-Allow-Credentials: true\r\n" +
                         "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                         "Access-Control-Allow-Headers: Content-Type, Accept, Last-Event-ID\r\n" +
                         "Access-Control-Max-Age: 86400\r\n" +
                         "Content-Length: 0\r\n" +
                         "Connection: close\r\n\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Flush();
        }

        /// <summary>
        /// 决定 CORS 允许的来源。启用 AuthToken 时仅接受本地回环地址，
        /// 防止本机浏览器中被注入的外部页面通过 Cookie 携带凭据发起跨域请求。
        /// </summary>
        private static string GetCorsOrigin(string origin)
        {
            if (string.IsNullOrEmpty(origin))
                return "*";
            // 启用 Token 鉴权时，仅允许本地回环来源（127.0.0.1 / localhost）
            if (!string.IsNullOrEmpty(AuthToken))
            {
                if (origin.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                    origin.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
                    return origin;
                return "null";
            }
            return origin;
        }

        /// <summary>
        /// 常量时间字符串比较，防止 Bearer token 时序攻击。
        /// </summary>
        private static bool ConstantTimeEquals(string a, string b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            int result = 0;
            for (int i = 0; i < a.Length; i++)
                result |= a[i] ^ b[i];
            return result == 0;
        }

        private sealed class Session
        {
            public string Id = string.Empty;
            public Stream Stream = null!;
            // 关闭标志：keepalive 线程和 message 线程都写同一 Stream，TCP 半关闭时
            // 一方抛 IOException 触发 finally 关 Stream，另一方此时正持锁写 → ObjectDisposedException。
            // 用此标志让所有写前先检查，避免在已关闭 Stream 上写。
            public volatile bool Closed;
        }
    }

    public static class Log
    {
        private static string _path;
        private static StreamWriter _writer;
        private static readonly object _lock = new object();
        public static void Init(string path)
        {
            _path = path;
            try
            {
                // 用 StreamWriter + AutoFlush 替代每次 File.AppendAllText，
                // 避免每条日志重复打开/关闭文件句柄，减少高吞吐时的 I/O 争用。
                _writer = new StreamWriter(path, append: true, new System.Text.UTF8Encoding(false))
                {
                    AutoFlush = true
                };
            }
            catch { /* 无法创建时回退为 null， Write 会静默忽略 */ }
        }
        public static void Write(string message)
        {
            try
            {
                var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message;
                lock (_lock)
                {
                    if (_writer != null)
                        _writer.WriteLine(line);
                    else if (_path != null)
                        File.AppendAllText(_path, line + Environment.NewLine);
                }
            }
            catch { /* ignore logging failures */ }
        }
    }
}
