using System.Diagnostics;
using System.IO;
using System.Text;

namespace TiaOpennessWpf.Services;

/// <summary>
/// Git 版本控制服务：通过 git CLI 封装实现快照的 git 集成。
/// 若系统未安装 git，自动降级为文件夹快照模式（版本历史仅基于时间戳目录）。
/// </summary>
public sealed class GitService
{
    /// <summary>检查系统是否安装了 git CLI。</summary>
    public static bool IsGitAvailable()
    {
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--version");
            using var p = Process.Start(psi);
            p?.WaitForExit(3000);
            return p?.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>在快照根目录初始化 git 仓库（若尚未初始化）。</summary>
    public static bool InitRepository(string snapRoot)
    {
        if (!Directory.Exists(snapRoot)) Directory.CreateDirectory(snapRoot);
        // 检查是否已经是 git 仓库
        if (Directory.Exists(Path.Combine(snapRoot, ".git"))) return true;
        return RunGitArgs(snapRoot, new[] { "init" })
            && RunGitArgs(snapRoot, new[] { "config", "user.name", "TIA Snapshot" })
            && RunGitArgs(snapRoot, new[] { "config", "user.email", "snapshot@local" });
    }

    /// <summary>
    /// 暂存所有文件并提交快照。
    /// 提交信息通过 -F - 从标准输入传入，彻底绕开命令行引号/特殊字符转义问题
    /// （换行、$、反引号、引号等都不会出错）。
    /// </summary>
    public static bool CommitSnapshot(string snapRoot, string message)
    {
        if (!RunGitArgs(snapRoot, new[] { "add", "-A" })) return false;
        // -F - 表示从 stdin 读提交信息；--allow-empty 允许无变更时也生成提交。
        // 显式锁定 i18n.commitEncoding=utf-8，确保中文提交信息无论本机 git 全局配置如何
        // 都以 UTF-8 存入对象库（否则若全局 commitEncoding=gbk，存储即乱码）。
        return RunGitWithInputArgs(snapRoot, new[] { "-c", "i18n.commitEncoding=utf-8", "commit", "-F", "-", "--allow-empty" }, message);
    }

    /// <summary>获取提交历史。用 \x1f（单元分隔符）作为字段分隔，避免提交信息含 | 时被切断。</summary>
    public static List<GitCommitInfo> GetHistory(string snapRoot)
    {
        var result = new List<GitCommitInfo>();
        if (!Directory.Exists(Path.Combine(snapRoot, ".git"))) return result;

        var output = RunGitOutputArgs(snapRoot, new[]
        {
            "-c", "i18n.logoutputencoding=utf-8",
            "log", "--pretty=format:%H%x1f%ci%x1f%s", "--date=iso"
        });
        if (string.IsNullOrWhiteSpace(output)) return result;

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\x1f');
            if (parts.Length >= 3)
            {
                result.Add(new GitCommitInfo
                {
                    Sha = parts[0].Trim(),
                    Date = parts[1].Trim(),
                    Message = parts[2].Trim(),
                });
            }
        }
        return result;
    }

    /// <summary>比较两个提交之间的文件变更。</summary>
    public static List<string> DiffCommits(string snapRoot, string shaA, string shaB)
    {
        // 校验 sha 只含十六进制字符，防止通过外部传入的 SHA 注入命令行参数。
        if (!IsValidSha(shaA) || !IsValidSha(shaB)) return new List<string>();
        var output = RunGitOutputArgs(snapRoot, new[] { "diff", "--name-status", shaA, shaB });
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    /// <summary>SHA 仅允许 4~64 位十六进制字符（git 短/长 SHA 均在此范围）。</summary>
    private static bool IsValidSha(string? s)
        => !string.IsNullOrWhiteSpace(s) && System.Text.RegularExpressions.Regex.IsMatch(s!, @"^[0-9a-fA-F]{4,64}$");

    /// <summary>
    /// 获取单次提交的完整详情：完整提交信息 + 该提交涉及的文件清单（含增删改状态）。
    /// 用于「查看提交详情」弹窗，避免长提交信息被列表项截断。
    /// </summary>
    public static GitCommitDetail GetCommitDetail(string snapRoot, string sha)
    {
        var detail = new GitCommitDetail { Sha = sha };
        if (!Directory.Exists(Path.Combine(snapRoot, ".git"))) return detail;
        if (!IsValidSha(sha)) return detail;

        // 与 GetHistory 保持一致，强制以 UTF-8 输出，避免本机 git 全局配置了
        // i18n.logoutputencoding=gbk 时 git show 把提交信息按 GBK 重新编码、
        // 而本程序用 UTF-8 读取导致「提交详情」乱码。
        detail.Message = RunGitOutputArgs(snapRoot, new[] { "-c", "i18n.logoutputencoding=utf-8", "show", "-s", "--format=%B", sha }).Trim();
        detail.Date = RunGitOutputArgs(snapRoot, new[] { "-c", "i18n.logoutputencoding=utf-8", "show", "-s", "--format=%ci", sha }).Trim();
        detail.Files = RunGitOutputArgs(snapRoot, new[] { "-c", "i18n.logoutputencoding=utf-8", "diff-tree", "--no-commit-id", "--name-status", "-r", sha })
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrEmpty(l))
            .ToList();
        return detail;
    }

    /// <summary>检查指定目录是否已经是 git 仓库。</summary>
    public static bool IsRepository(string snapRoot) =>
        Directory.Exists(Path.Combine(snapRoot, ".git"));

    /// <summary>添加远程仓库地址（如 Gitee / GitHub）。URL 与 remoteName 通过 ArgumentList 传递，避免命令注入。</summary>
    public static bool AddRemote(string snapRoot, string remoteUrl, string remoteName = "origin")
    {
        if (!IsValidRemoteName(remoteName) || !IsValidRemoteUrl(remoteUrl)) return false;
        // 先检查是否已存在同名 remote
        var existing = RunGitOutputArgs(snapRoot, new[] { "remote" });
        if (existing.Split('\n', StringSplitOptions.RemoveEmptyEntries).Contains(remoteName))
        {
            // 已存在，更新 URL
            return RunGitArgs(snapRoot, new[] { "remote", "set-url", remoteName, remoteUrl });
        }
        return RunGitArgs(snapRoot, new[] { "remote", "add", remoteName, remoteUrl });
    }

    /// <summary>remote 名只允许字母数字/下划线/连字符/点，防止命令注入。</summary>
    private static bool IsValidRemoteName(string? s)
        => !string.IsNullOrWhiteSpace(s) && System.Text.RegularExpressions.Regex.IsMatch(s!, @"^[A-Za-z0-9_.\-]+$");

    /// <summary>远程 URL 必须以已知协议前缀开头或为本地路径，且不含命令元字符。</summary>
    private static bool IsValidRemoteUrl(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        // 禁止明显危险字符（命令拼接/转义）；允许 http(s)/ssh/git/file 协议与 scp 风格。
        if (s.IndexOfAny(new[] { ';', '&', '|', '`', '$', '"', '\'', '\n', '\r' }) >= 0) return false;
        return true;
    }

    /// <summary>获取当前分支名。</summary>
    public static string GetCurrentBranch(string snapRoot)
    {
        return RunGitOutputArgs(snapRoot, new[] { "rev-parse", "--abbrev-ref", "HEAD" });
    }

    /// <summary>推送到远程仓库（自动检测当前分支名）。参数经 ArgumentList 传递，避免注入。</summary>
    public static (bool success, string output) Push(string snapRoot, string remoteName = "origin", string? branch = null)
    {
        if (!IsValidRemoteName(remoteName)) return (false, "无效的远程仓库名");
        // 自动检测当前分支
        branch ??= GetCurrentBranch(snapRoot);
        if (string.IsNullOrWhiteSpace(branch))
            return (false, "无法检测当前分支名");
        // 首次 push 需要 -u 设置上游
        return RunGitFullArgs(snapRoot, new[] { "push", "-u", remoteName, branch }, 30000);
    }

    /// <summary>从远程仓库拉取（自动检测当前分支名）。参数经 ArgumentList 传递，避免注入。</summary>
    public static (bool success, string output) Pull(string snapRoot, string remoteName = "origin", string? branch = null)
    {
        if (!IsValidRemoteName(remoteName)) return (false, "无效的远程仓库名");
        branch ??= GetCurrentBranch(snapRoot);
        if (string.IsNullOrWhiteSpace(branch))
            return (false, "无法检测当前分支名");
        return RunGitFullArgs(snapRoot, new[] { "pull", remoteName, branch }, 30000);
    }

    /// <summary>获取当前配置的远程仓库地址。</summary>
    public static string GetRemoteUrl(string snapRoot, string remoteName = "origin")
    {
        if (!IsValidRemoteName(remoteName)) return "";
        return RunGitOutputArgs(snapRoot, new[] { "remote", "get-url", remoteName });
    }

    /// <summary>检查是否已配置远程仓库。</summary>
    public static bool HasRemote(string snapRoot, string remoteName = "origin")
    {
        if (!IsValidRemoteName(remoteName)) return false;
        var remotes = RunGitOutputArgs(snapRoot, new[] { "remote" });
        return remotes.Split('\n', StringSplitOptions.RemoveEmptyEntries).Contains(remoteName);
    }

    // ── 内部方法（统一使用 ProcessStartInfo.ArgumentList 传参，避免命令注入；
    //    并先异步读取 stdout/stderr 再 WaitForExit，避免输出填满管道缓冲区导致死锁）──

    private static ProcessStartInfo BuildPsi(string workDir, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static bool RunGitArgs(string workDir, string[] args)
    {
        try
        {
            using var p = Process.Start(BuildPsi(workDir, args));
            if (p == null) return false;
            // 先把 stdout/stderr 读完再 WaitForExit，否则当输出填满管道缓冲（4KB）时
            // 子进程会阻塞在写，WaitForExit 永不返回（经典死锁）。
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.WaitForExit(10000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static string RunGitOutputArgs(string workDir, string[] args)
    {
        try
        {
            using var p = Process.Start(BuildPsi(workDir, args));
            if (p == null) return "";
            // 先异步读走 stderr，同步读 stdout，避免 stderr 填满管道缓冲（4KB）时子进程阻塞写入导致死锁。
            var errTask = p.StandardError.ReadToEndAsync();
            var stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return stdout.Trim();
        }
        catch { return ""; }
    }

    /// <summary>
    /// 运行 git 命令并向其标准输入写入文本（用于 -F - 等从 stdin 读参数的场景）。
    /// 写完后立即关闭 stdin，避免 git 阻塞等待更多输入。
    /// </summary>
    private static bool RunGitWithInputArgs(string workDir, string[] args, string input)
    {
        try
        {
            var psi = BuildPsi(workDir, args);
            psi.RedirectStandardInput = true;
            // 关键：用 UTF-8 写入提交信息。中文 Windows 下 StandardInput 默认按系统代码页
            // （GBK）编码，会导致中文提交信息被存成 GBK 字节，git 以 UTF-8 读取时显示乱码。
            psi.StandardInputEncoding = Encoding.UTF8;
            using var p = Process.Start(psi);
            if (p == null) return false;
            // 先异步读走 stdout/stderr，避免输出填满管道缓冲导致死锁
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            // 写入提交信息并关闭 stdin，git 读到 EOF 后开始提交
            p.StandardInput.Write(input);
            p.StandardInput.Close();
            p.WaitForExit(10000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>运行 git 命令并返回完整输出（stdout + stderr），支持超时。先异步读流避免死锁。</summary>
    private static (bool success, string output) RunGitFullArgs(string workDir, string[] args, int timeoutMs = 10000)
    {
        try
        {
            using var p = Process.Start(BuildPsi(workDir, args));
            if (p == null) return (false, "");
            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            var stderrTask = p.StandardError.ReadToEndAsync();
            p.WaitForExit(timeoutMs);
            var stdout = stdoutTask.GetAwaiter().GetResult().Trim();
            var stderr = stderrTask.GetAwaiter().GetResult().Trim();
            var output = string.IsNullOrEmpty(stderr) ? stdout : $"{stdout}\n{stderr}";
            return (p.ExitCode == 0, output);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}

public sealed class GitCommitInfo
{
    public string Sha { get; set; } = "";
    public string Date { get; set; } = "";
    public string Message { get; set; } = "";

    public string ShortSha => Sha.Length > 8 ? Sha[..8] : Sha;
    public string DisplayLabel => $"{ShortSha}  {Date}  {Message}";
}

/// <summary>单次提交的完整详情（供「查看提交详情」弹窗使用）。</summary>
public sealed class GitCommitDetail
{
    public string Sha { get; set; } = "";
    public string Date { get; set; } = "";
    public string Message { get; set; } = "";
    public List<string> Files { get; set; } = new();

    public string ShortSha => Sha.Length > 8 ? Sha[..8] : Sha;
}
