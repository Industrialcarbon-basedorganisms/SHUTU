using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TiaOpennessWpf.Services;

/// <summary>
/// 单条环境检查结果。
/// </summary>
public sealed class EnvItem
{
    public string Name { get; set; } = "";
    public bool Ok { get; set; }
    public string Detail { get; set; } = "";
    /// <summary>是否可由本程序“一键修复”（例如把用户加入本地组）。</summary>
    public bool CanRepair { get; set; }
}

/// <summary>
/// 检测 TIA Portal Openness 运行环境，并在不满足时尽量自动修复。
/// 检测项：
///   1) Openness API（Siemens.Engineering.dll）是否已随 TIA Portal 安装；
///   2) 当前 Windows 用户是否属于 Openness 所需的本地组（Siemens TIA Openness 等）。
/// 用户组权限不足时，可“一键修复”——以管理员身份把当前用户加入（必要时创建）该本地组。
/// </summary>
public static class EnvironmentService
{
    // 常见 TIA Portal 版本对应的 PublicAPI 程序集路径。
    private static readonly (string Version, string DllPath)[] ApiCandidates =
    {
        ("V20",   @"C:\Program Files\Siemens\Automation\Portal V20\PublicAPI\V20\Siemens.Engineering.dll"),
        ("V19",   @"C:\Program Files\Siemens\Automation\Portal V19\PublicAPI\V19\Siemens.Engineering.dll"),
        ("V18",   @"C:\Program Files\Siemens\Automation\Portal V18\PublicAPI\V18\Siemens.Engineering.dll"),
        ("V17",   @"C:\Program Files\Siemens\Automation\Portal V17\PublicAPI\V17\Siemens.Engineering.dll"),
        ("V16",   @"C:\Program Files\Siemens\Automation\Portal V16\PublicAPI\V16\Siemens.Engineering.dll"),
        ("V15.1", @"C:\Program Files\Siemens\Automation\Portal V15.1\PublicAPI\V15.1\Siemens.Engineering.dll"),
        ("V15",   @"C:\Program Files\Siemens\Automation\Portal V15\PublicAPI\V15\Siemens.Engineering.dll"),
    };

    private static readonly string[] GroupCandidates =
    {
        "Siemens TIA Openness",
        "TIA Openness",
        "SIMATIC TIA Openness",
    };

    public static IReadOnlyList<EnvItem> Check()
    {
        var items = new List<EnvItem>
        {
            CheckOS(),
            CheckOpennessApi(),
            CheckUserGroup(),
        };
        return items;
    }

    /// <summary>
    /// 操作系统检测：Openness 仅支持 Windows（x64）专业版/企业版/教育版及以上。
    /// Windows 家庭版缺少本地用户/组管理能力，无法满足 Openness 的授权要求。
    /// </summary>
    private static EnvItem CheckOS()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return new EnvItem
            {
                Name = "操作系统",
                Ok = false,
                CanRepair = false,
                Detail = "TIA Portal Openness 仅支持 Windows。当前系统：" + RuntimeInformation.OSDescription,
            };
        }

        var edition = (Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID", "") as string) ?? "";
        var productName = (Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName", "") as string) ?? "";
        var displayVersion = (Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion", "") as string) ?? "";

        var procArch = RuntimeInformation.ProcessArchitecture;
        bool archOk = procArch == Architecture.X64;
        bool isHome = edition.Equals("Home", StringComparison.OrdinalIgnoreCase)
                      || productName.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0;

        var detail = productName;
        if (!string.IsNullOrEmpty(edition)) detail += " (" + edition + ")";
        detail += ", " + procArch;
        if (!string.IsNullOrEmpty(displayVersion)) detail += ", 版本 " + displayVersion;

        if (isHome)
        {
            return new EnvItem
            {
                Name = "操作系统",
                Ok = false,
                CanRepair = false,
                Detail = detail + "。Windows 家庭版不支持 TIA Portal Openness（缺少本地用户/组等所需能力），请使用专业版/企业版/教育版。",
            };
        }
        if (!archOk)
        {
            return new EnvItem
            {
                Name = "操作系统",
                Ok = false,
                CanRepair = false,
                Detail = detail + "。Openness 需要 64 位（x64）进程环境。",
            };
        }
        return new EnvItem
        {
            Name = "操作系统",
            Ok = true,
            Detail = detail,
        };
    }

    private static EnvItem CheckOpennessApi()
    {
        // 检测顺序（任意盘符/目录结构都能覆盖）：
        //   1) 注册表——权威来源，安装到 D 盘或非常规目录也能拿到精确 DLL 路径；
        //   2) 硬编码常见 C 盘路径——快速路径；
        //   3) 全盘扫描兜底——覆盖 X:\Siemens\Automation 等根，并枚举 PublicAPI 子目录，
        //      兼容 Portal V15_1 文件夹名与 PublicAPI\V15.1 命名不一致的情况。
        var found = FindFromRegistry();
        if (found.Count == 0)
            found = ApiCandidates.Where(c => File.Exists(c.DllPath))
                                 .Select(c => (Version: c.Version, DllPath: c.DllPath))
                                 .ToList();
        if (found.Count == 0)
            found = FindFromDiskScan();

        if (found.Count > 0)
        {
            var vers = string.Join(", ", found.Select(f => f.Version).Distinct());
            return new EnvItem
            {
                Name = "TIA Portal Openness API",
                Ok = true,
                Detail = "已检测到版本: " + vers + "（" + found[0].DllPath + "）",
            };
        }
        return new EnvItem
        {
            Name = "TIA Portal Openness API",
            Ok = false,
            CanRepair = false,
            Detail = "未找到 Siemens.Engineering.dll。请安装 TIA Portal（安装时勾选 Openness 组件）。" +
                     "默认搜索路径形如：C:\\Program Files\\Siemens\\Automation\\Portal Vxx\\PublicAPI\\Vxx\\",
        };
    }

    // ---------------------------------------------------------------------
    // 版本枚举（供“新建项目选版本”“attach 多实例选版本”使用；纯 Win32/注册表，绝不加载 Openness）
    // ---------------------------------------------------------------------

    /// <summary>返回本机真正安装了 TIA Portal 主程序的版本（规范化为 "V20"/"V15.1"），最高版本在前。
    /// 检测标准：Portal Vxx\bin\Siemens.Automation.Portal.exe 存在（只有完整安装才会有此文件）。
    /// 不再依赖 Openness DLL/注册表（卸载后可能残留），彻底避免列出未安装的版本。</summary>
    public static List<string> ListInstalledVersions()
    {
        var result = new List<string>();
        try
        {
            // 扫描所有固定磁盘的 Siemens\Automation 目录，找 Portal Vxx 文件夹。
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed) continue;
                var roots = new[]
                {
                    Path.Combine(drive.RootDirectory.FullName, @"Program Files\Siemens\Automation"),
                    Path.Combine(drive.RootDirectory.FullName, @"Siemens\Automation"),
                    Path.Combine(drive.RootDirectory.FullName, "Siemens"),
                };
                foreach (var root in roots)
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var portalDir in SafeGetDirs(root, "*Portal V*"))
                    {
                        // 只有 bin\Siemens.Automation.Portal.exe 存在才算真正安装。
                        var portalExe = Path.Combine(portalDir, "bin", "Siemens.Automation.Portal.exe");
                        if (!File.Exists(portalExe)) continue;
                        // 从目录名提取版本号："Portal V18" → "V18"，"Portal V15_1" → "V15.1"
                        var dirName = Path.GetFileName(portalDir);
                        var versionPart = dirName.StartsWith("Portal ", StringComparison.OrdinalIgnoreCase)
                            ? dirName.Substring("Portal ".Length)
                            : dirName;
                        var label = NormalizeVersionLabel(versionPart);
                        if (label != null) result.Add(label);
                    }
                }
            }
        }
        catch { /* 扫描失败忽略 */ }
        return result.Distinct()
                     .OrderByDescending(VersionSortKey)
                     .ToList();
    }

    /// <summary>枚举当前运行中的 TIA Portal 实例版本（规范化为 "V20"/"V15.1"），最高在前。
    /// 用于 attach 时在多实例并存下让用户选择要连接的版本。</summary>
    public static List<string> ListRunningPortalVersions()
    {
        var result = new List<string>();
        try
        {
            foreach (var proc in Process.GetProcessesByName("Siemens.Automation.Portal"))
            {
                try
                {
                    var path = proc.MainModule != null ? proc.MainModule.FileName : null;
                    var v = ExtractPortalVersionLabel(path);
                    if (v != null) result.Add(v);
                }
                catch { /* 跨位数/权限不足读不到 MainModule，忽略该进程 */ }
                finally { try { proc.Dispose(); } catch { } }
            }
        }
        catch { /* 进程枚举失败忽略 */ }
        return result.Distinct().OrderByDescending(VersionSortKey).ToList();
    }

    /// <summary>从 exe 完整路径提取 "Portal Vxx" 段并规范化为 "Vxx"，如 ...\Portal V15_1\bin\... → "V15.1"。</summary>
    private static string? ExtractPortalVersionLabel(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        foreach (var seg in exePath!.Split('\\', '/'))
        {
            var s = seg.Trim();
            if (s.StartsWith("Portal V", System.StringComparison.OrdinalIgnoreCase))
                return NormalizeVersionLabel(s.Substring("Portal ".Length)); // "V15_1"
        }
        return null;
    }

    /// <summary>把 "V18"/"18.0.0.0"/"V15_1"/"15.1" 规范化为 "V18"/"V15.1"；无法解析返回 null。</summary>
    private static string? NormalizeVersionLabel(string? text)
    {
        var v = ParseVer(text);
        if (v == null) return null;
        return v.Value.minor > 0 ? "V" + v.Value.major + "." + v.Value.minor : "V" + v.Value.major;
    }

    /// <summary>解析 "V18"/"18.0.0.0"/"15_1"/"15.1" → (major, minor)。无法解析返回 null。</summary>
    private static (int major, int minor)? ParseVer(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text!.Trim().TrimStart('V', 'v').Replace('_', '.');
        var parts = s.Split('.');
        if (parts.Length == 0 || !int.TryParse(parts[0], out var major) || major <= 0) return null;
        int minor = 0;
        if (parts.Length > 1) int.TryParse(parts[1], out minor);
        return (major, minor);
    }

    /// <summary>版本排序键（major*1000+minor），供“最高版本在前”排序。</summary>
    private static int VersionSortKey(string label)
    {
        var v = ParseVer(label);
        return v == null ? 0 : v.Value.major * 1000 + v.Value.minor;
    }

    /// <summary>
    /// 从注册表读取已注册的 Openness API DLL 路径（权威来源，不受安装盘符/目录结构影响）。
    /// 结构：HKLM\SOFTWARE\Siemens\Automation\Openness\{ver}\PublicAPI\{asmVer}，
    /// 值名 Siemens.Engineering = DLL 完整路径。
    /// </summary>
    private static List<(string Version, string DllPath)> FindFromRegistry()
    {
        var result = new List<(string Version, string DllPath)>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Siemens\Automation\Openness");
            if (root == null) return result;
            foreach (var ver in root.GetSubKeyNames())
            {
                using var apiRoot = root.OpenSubKey(ver + @"\PublicAPI");
                if (apiRoot == null) continue;
                foreach (var asmVer in apiRoot.GetSubKeyNames())
                {
                    using var asmKey = apiRoot.OpenSubKey(asmVer);
                    if (asmKey?.GetValue("Siemens.Engineering") is string dll
                        && !string.IsNullOrEmpty(dll) && File.Exists(dll))
                    {
                        result.Add((asmVer, dll));
                    }
                }
            }
        }
        catch { /* 注册表不可读时忽略，交给后续扫描 */ }
        return result;
    }

    /// <summary>
    /// 全盘扫描兜底：遍历所有固定磁盘的 Siemens 安装根，枚举 Portal Vxx\PublicAPI 下的所有
    /// 版本子目录，找到含 Siemens.Engineering.dll 的目录。兼容 D 盘、Siemens\Automation 中间层，
    /// 以及 Portal V15_1 / PublicAPI\V15.1 命名不一致的情况。
    /// </summary>
    private static List<(string Version, string DllPath)> FindFromDiskScan()
    {
        var result = new List<(string Version, string DllPath)>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed) continue;
                var roots = new[]
                {
                    Path.Combine(drive.RootDirectory.FullName, @"Program Files\Siemens\Automation"),
                    Path.Combine(drive.RootDirectory.FullName, @"Siemens\Automation"),
                    Path.Combine(drive.RootDirectory.FullName, "Siemens"),
                };
                foreach (var root in roots)
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var portalDir in SafeGetDirs(root, "*Portal V*"))
                    {
                        foreach (var apiDir in EnumPublicApiDirs(portalDir))
                        {
                            var dll = Path.Combine(apiDir, "Siemens.Engineering.dll");
                            if (File.Exists(dll))
                                result.Add((Path.GetFileName(apiDir), dll));
                        }
                    }
                }
            }
        }
        catch { /* 扫描失败忽略 */ }
        return result;
    }

    /// <summary>枚举一个 Portal Vxx 目录下所有 PublicAPI\Vxx 子目录（含嵌套 Portal Vxx\Portal Vxx 结构）。</summary>
    private static IEnumerable<string> EnumPublicApiDirs(string portalDir)
    {
        var dirs = new List<string>();
        var publicApi = Path.Combine(portalDir, "PublicAPI");
        if (Directory.Exists(publicApi))
            dirs.AddRange(SafeGetDirs(publicApi, "V*"));
        foreach (var nested in SafeGetDirs(portalDir, "*Portal V*"))
        {
            var nestedApi = Path.Combine(nested, "PublicAPI");
            if (Directory.Exists(nestedApi))
                dirs.AddRange(SafeGetDirs(nestedApi, "V*"));
        }
        return dirs;
    }

    private static IEnumerable<string> SafeGetDirs(string path, string pattern)
    {
        try { return Directory.GetDirectories(path, pattern, SearchOption.TopDirectoryOnly); }
        catch { return System.Array.Empty<string>(); }
    }

    private static EnvItem CheckUserGroup()
    {
        var group = FindOpennessGroup();
        if (group == null)
        {
            return new EnvItem
            {
                Name = "本地用户组权限",
                Ok = false,
                CanRepair = true,
                Detail = "未找到 Openness 本地组。点击“修复用户组”将以管理员身份创建并加入该组。",
            };
        }
        if (IsUserInGroup(group))
        {
            return new EnvItem
            {
                Name = "本地用户组权限",
                Ok = true,
                Detail = "当前用户已在组 '" + group + "' 中。",
            };
        }
        return new EnvItem
        {
            Name = "本地用户组权限",
            Ok = false,
            CanRepair = true,
            Detail = "当前用户不在组 '" + group + "' 中。点击“修复用户组”将以管理员身份将其加入。",
        };
    }

    private static string? FindOpennessGroup()
    {
        foreach (var name in GroupCandidates)
        {
            try
            {
                if (RunNet("net", "localgroup \"" + name + "\"").ExitCode == 0)
                    return name;
            }
            catch { /* 忽略 */ }
        }
        return null;
    }

    private static bool IsUserInGroup(string group)
    {
        try
        {
            var (exitCode, output) = RunNet("net", "localgroup \"" + group + "\"");
            if (exitCode != 0) return false;
            return output.IndexOf(Environment.UserName, System.StringComparison.OrdinalIgnoreCase) >= 0;
        }
        catch { return false; }
    }

    private static (int ExitCode, string Output) RunNet(string fileName, string arguments)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        // 先异步读走 stderr，同步读 stdout，避免输出填满管道缓冲导致死锁
        var errTask = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output);
    }

    /// <summary>
    /// 以管理员身份把当前用户加入（必要时创建）Openness 本地组。返回面向用户的说明文本。
    /// </summary>
    public static string RepairUserGroup()
    {
        string user = Environment.UserDomainName + "\\" + Environment.UserName;
        string group = FindOpennessGroup() ?? "Siemens TIA Openness";

        if (FindOpennessGroup() == null)
        {
            RunElevated("net", "localgroup \"" + group + "\" /add");
        }

        int code = RunElevated("net", "localgroup \"" + group + "\" \"" + user + "\" /add");
        if (code == 0)
            return "已请求将 " + user + " 加入组 '" + group + "'。请注销并重新登录后生效" +
                   "（Openness 在进程启动时才读取当前用户的组成员身份）。";
        if (code == -1)
            return "已取消提权。请手动以管理员身份运行：net localgroup \"" + group + "\" \"" + user + "\" /add";
        return "修复未完成（退出码 " + code + "）。请手动以管理员身份运行：net localgroup \"" + group + "\" \"" + user + "\" /add";
    }

    private static int RunElevated(string fileName, string arguments)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            Verb = "runas",
            UseShellExecute = true,
            CreateNoWindow = true,
        };
        try
        {
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return -1; // 用户取消了 UAC 提权
        }
    }
}
