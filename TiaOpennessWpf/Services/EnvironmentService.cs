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
        var found = ApiCandidates.Where(c => File.Exists(c.DllPath)).ToList();
        if (found.Count > 0)
        {
            var vers = string.Join(", ", found.Select(f => f.Version));
            return new EnvItem
            {
                Name = "TIA Portal Openness API",
                Ok = true,
                Detail = "已检测到版本: " + vers,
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
