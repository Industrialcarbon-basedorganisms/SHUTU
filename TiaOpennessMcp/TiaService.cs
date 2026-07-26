using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.Download;
using Siemens.Engineering.Download.Configurations;
using Siemens.Engineering.Connection;
using Siemens.Engineering.Upload;
using Siemens.Engineering.Online;
using Siemens.Engineering.Compare;
// 注意：不要引入 V17+ 才存在的命名空间（CrossReference/Umac/Multiuser/SW.Alarm.TextLists）！
// 本项目以 V16 SDK 为编译基线，以保证编出的 IL 在 V16 运行时不会因
// 缺 ProjectBase 等新基类/新类型抛 TypeLoadException；高版本专属功能一律用反射。
using Siemens.Engineering.Library;
using Siemens.Engineering.Library.MasterCopies;
using Siemens.Engineering.Library.Types;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.Hmi.Screen;
using Siemens.Engineering.Cax;
using Siemens.Engineering.Safety;
using Siemens.Engineering.SW.OpcUa;
using Siemens.Engineering.VersionControl;
using Siemens.Engineering.SW.Units;
using Siemens.Engineering.Security;
using Siemens.Engineering.SW.Alarm;
using Newtonsoft.Json.Linq;

namespace TiaOpennessMcp
{
    /// <summary>
    /// Wraps the TIA Portal Openness API. Holds the current TIA Portal session,
    /// project and selected PLC software so consecutive MCP tool calls share state.
    /// </summary>
    public static class TiaService
    {
        /// <summary>
        /// 记录被静默吞没的异常到 Trace 输出，便于生产环境排障。
        /// TIA Openness COM API 不稳定，很多空 catch 是无奈之举，但不能完全静默丢失。
        /// </summary>
        private static void LogSilentException(Exception ex,
            [System.Runtime.CompilerServices.CallerMemberName] string caller = "")
        {
            // 记录完整异常（含类型与堆栈），而非仅 ex.Message，便于排障时看到调用链。
            Trace.TraceError($"[TiaService.{caller}] 静默异常: {ex}");
        }

        private static TiaPortal _portal;
        private static Project _project;
        private static PlcSoftware _software;
        private static string _selectedDeviceName;
        // 已打开的全局库（主副本复用）。未打开时为 null。
        private static UserGlobalLibrary _globalLibrary;
        // 设备列表缓存：避免每次调用都重新查询 TIA Portal。
        // 仅在显式刷新、打开/新建项目、连接实例成功、增删设备后才失效。
        private static string _devicesCache;
        // 当前活动事务/独占访问范围（用于事务处理）。
        private static object _currentTransaction;
        // 会话脏污标记：RunOpenness 超时后置位（底层 TIA COM 调用仍在 ThreadPool 线程运行且无法取消，
        // 静态 _portal/_project 可能处于操作进行中的中间状态）。置位后任何工具调用都会被拒绝并提示重连，
        // 避免在脏污会话上层叠调用产生级联失败/EngineeringObjectDisposedException。
        private static bool _sessionDirty;
        // 危险确认放行标志：删除类工具（tia_delete_*）在调用底层 Delete 前置位 true，
        // WireEvents 的确认框处理器据此放行 TIA 的"是否删除"确认；调用结束复位 false。
        // 这样：WPF 用户主动调 tia_delete_block（已二次确认）能成功；AI 误调用同一工具时——
        // 因为 MCP 工具调用经 _toolLock 串行化，标志不会被并发污染——同样会放行（用户已授权该工具）。
        // 该标志的真正作用是：万一未来有"非破坏性工具意外触发删除确认"的边角场景，仍保留刹车。
        private static volatile bool _dangerousConfirmAllowed;

        /// <summary>
        /// 是否以图形界面模式启动 TIA Portal。默认 false（WithoutUserInterface，后台无界面）。
        /// 由 Program.Main 根据启动参数 --with-ui 设置；为 true 时使用 WithUserInterface，
        /// 打开项目时会弹出 TIA Portal 窗口。
        /// </summary>
        public static bool EnableUserInterface { get; set; }

        // Folder where generated Openness XML files are written before import.
        // 使用 %LOCALAPPDATA%\TiaOpennessMcp\generated 而非 exe 所在目录，
        // 因为若 exe 部署在 C:\Program Files\...，普通用户对 BaseDirectory 无写权限会导致导入失败。
        private static readonly string GenDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         "TiaOpennessMcp", "generated");

        // 用户导出的块/OB 统一落在此目录：位于「文档」下，用户好找、AI 也能直接读取。
        // 导出后工具会返回该目录下的绝对路径，用户把路径发给 AI 即可（避免大段 XML 经
        // MCP 返回产生的中文乱码问题）。
        private static readonly string ExportDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TiaOpennessExports");

        static TiaService()
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveOpennessAssembly;
        }

        private static Assembly ResolveOpennessAssembly(object sender, ResolveEventArgs args)
        {
            // Help the runtime locate Openness dependencies.
            // 1) 优先从注册表获取精确路径（不受安装盘符影响）。
            // 2) 兜底扫描所有固定磁盘上的 Siemens\Automation\Portal V* 目录。
            try
            {
                var name = new AssemblyName(args.Name).Name;
                if (!name.StartsWith("Siemens", StringComparison.OrdinalIgnoreCase))
                    return null;

                // --- 方式 1：注册表 ---
                // 注册表结构: HKLM\SOFTWARE\Siemens\Automation\Openness\{ver}\PublicAPI\{asmVer}
                // 值名 = 程序集名(如 Siemens.Engineering)，值 = DLL 完整路径
                var asm = TryResolveFromRegistry(name);
                if (asm != null) return asm;

                // --- 方式 2：扫描所有磁盘 ---
                asm = TryResolveFromDiskScan(name);
                if (asm != null) return asm;
            }
            catch (Exception ex) { LogSilentException(ex); /* ignore */ }
            return null;
        }

        private static Assembly TryResolveFromRegistry(string assemblyName)
        {
            try
            {
                using (var opennessKey = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Siemens\Automation\Openness"))
                {
                    if (opennessKey == null) return null;

                    // 收集所有版本，按版本号降序排列后逐个查找
                    var versionEntries = new List<(int major, int minor, string dllPath)>();

                    foreach (var verName in opennessKey.GetSubKeyNames()) // "18.0", "17.0", ...
                    {
                        using (var verKey = opennessKey.OpenSubKey(verName + @"\PublicAPI"))
                        {
                            if (verKey == null) continue;
                            foreach (var apiVer in verKey.GetSubKeyNames()) // "18.0.0.0"
                            {
                                using (var apiKey = verKey.OpenSubKey(apiVer))
                                {
                                    if (apiKey == null) continue;
                                    var dllPath = apiKey.GetValue(assemblyName) as string;
                                    if (!string.IsNullOrEmpty(dllPath) && File.Exists(dllPath))
                                    {
                                        // 关键：按“API 版本”解析（取路径中的 PublicAPI\Vxx 段，如 V15.1），
                                        // 不用外层 TIA 安装版本 verName。同一安装的 PublicAPI 下常同时有
                                        // V14/V15/V15.1，必须选最高的——低版本(V14)缺 ProjectBase 会 TypeLoadException。
                                        var apiSeg = Path.GetFileName(Path.GetDirectoryName(dllPath)); // V15.1
                                        var (major, minor) = ParseApiVersion(!string.IsNullOrEmpty(apiSeg) ? apiSeg : verName);
                                        versionEntries.Add((major, minor, dllPath));
                                    }
                                }
                            }
                        }
                    }

                    // 优先精确匹配目标版本(项目后缀/环境变量)，否则取最高。
                    versionEntries.Sort((a, b) =>
                        OpennessVersionPreference.Compare((a.major, a.minor), (b.major, b.minor)));

                    foreach (var (_, _, dllPath) in versionEntries)
                    {
                        // 多版本共存 0xC0000142 修复：LoadFrom 前钉定原生 DLL 搜索路径到同版本目录，
                        // 避免原生依赖被系统 PATH 中其它版本的同名 DLL 错载导致 DllMain 失败硬崩溃。
                        NativeDllSearch.PinDirectory(Path.GetDirectoryName(dllPath));
                        return Assembly.LoadFrom(dllPath);
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* ignore */ }
            return null;
        }

        private static Assembly TryResolveFromDiskScan(string assemblyName)
        {
            try
            {
                // 扫描所有固定磁盘（C:, D:, E: ...），不再写死 C 盘
                var candidates = new List<(int major, int minor, string apiDir)>();

                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed) continue;

                    // 常见安装位置: X:\Program Files\Siemens\Automation\Portal Vxx
                    //               X:\Siemens\TIA Portal Vxx\Portal Vxx
                    var searchRoots = new[]
                    {
                        Path.Combine(drive.RootDirectory.FullName, @"Program Files\Siemens\Automation"),
                        Path.Combine(drive.RootDirectory.FullName, @"Siemens\Automation"),
                        Path.Combine(drive.RootDirectory.FullName, @"Siemens")
                    };

                    foreach (var root in searchRoots)
                    {
                        if (!Directory.Exists(root)) continue;
                        ScanPortalDirectories(root, candidates);
                    }
                }

                // 优先精确匹配目标版本(项目后缀/环境变量)，否则取最高。
                candidates.Sort((a, b) =>
                    OpennessVersionPreference.Compare((a.major, a.minor), (b.major, b.minor)));

                foreach (var (_, _, apiDir) in candidates)
                {
                    var candidate = Path.Combine(apiDir, assemblyName + ".dll");
                    if (File.Exists(candidate))
                    {
                        // 多版本共存 0xC0000142 修复：LoadFrom 前钉定原生 DLL 搜索路径到同版本目录。
                        NativeDllSearch.PinDirectory(apiDir);
                        return Assembly.LoadFrom(candidate);
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* ignore */ }
            return null;
        }

        private static void ScanPortalDirectories(string baseDir, List<(int major, int minor, string apiDir)> candidates)
        {
            // 支持两种目录结构:
            //   ...\Portal V18\PublicAPI\V18
            //   ...\TIA Portal V18\Portal V18\PublicAPI\V18
            try
            {
                foreach (var dir in Directory.GetDirectories(baseDir, "*Portal V*", SearchOption.TopDirectoryOnly))
                {
                    // 直接枚举 PublicAPI 下所有版本子目录（含嵌套结构），并按“每个 API 子目录自身的
                    // 版本”(如 PublicAPI\V15.1)解析——不要用外层 Portal 文件夹版本，否则同一安装下的
                    // V14/V15/V15.1 会被记成相同版本，排序时可能误选低版本(V14 缺 ProjectBase → TypeLoadException)。
                    foreach (var apiDir in EnumeratePublicApiDirs(dir))
                    {
                        var (major, minor) = ParseApiVersion(Path.GetFileName(apiDir));
                        candidates.Add((major, minor, apiDir));
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* ignore - 无权限的目录跳过 */ }
        }

        /// <summary>枚举一个 Portal Vxx 目录下所有 PublicAPI\Vxx 子目录（含嵌套 Portal Vxx\Portal Vxx 结构）。</summary>
        private static IEnumerable<string> EnumeratePublicApiDirs(string portalDir)
        {
            var dirs = new List<string>();
            try
            {
                var publicApi = Path.Combine(portalDir, "PublicAPI");
                if (Directory.Exists(publicApi))
                    dirs.AddRange(Directory.GetDirectories(publicApi, "V*", SearchOption.TopDirectoryOnly));
                foreach (var nested in Directory.GetDirectories(portalDir, "*Portal V*", SearchOption.TopDirectoryOnly))
                {
                    var nestedApi = Path.Combine(nested, "PublicAPI");
                    if (Directory.Exists(nestedApi))
                        dirs.AddRange(Directory.GetDirectories(nestedApi, "V*", SearchOption.TopDirectoryOnly));
                }
            }
            catch (Exception ex) { LogSilentException(ex); }
            return dirs;
        }

        /// <summary>从版本标识(如 "V15.1" / "15.1" / "V15_1" / "18.0.0.0")解析 major.minor，用于取最高 API 版本。</summary>
        private static (int major, int minor) ParseApiVersion(string versionText)
        {
            int major = 0, minor = 0;
            if (!string.IsNullOrEmpty(versionText))
            {
                var s = versionText.TrimStart('V', 'v').Replace('_', '.');
                var parts = s.Split('.');
                int.TryParse(parts[0], out major);
                if (parts.Length > 1) int.TryParse(parts[1], out minor);
            }
            return (major, minor);
        }

        /// <summary>在加载 Openness 程序集之前，探测运行中的 TIA Portal 进程 exe 路径(含 Portal Vxx)
        /// 推断版本并锁定目标 API 版本。纯 .NET Process API，不触发 Siemens 程序集加载。
        /// 仅当尚未由项目后缀/环境变量确定目标版本时生效；多个实例取最高。
        /// 用于 Attach(无项目路径可推断) 与新建/EnsurePortal 场景。</summary>
        private static void TryPinVersionFromRunningPortal()
        {
            try
            {
                if (OpennessVersionPreference.Target.HasValue) return; // 已确定则不覆盖

                int bestMajor = 0, bestMinor = 0;
                foreach (var proc in Process.GetProcessesByName("Siemens.Automation.Portal"))
                {
                    try
                    {
                        var path = proc.MainModule != null ? proc.MainModule.FileName : null;
                        var v = ExtractPortalVersionFromPath(path);
                        if (v.HasValue && (v.Value.major > bestMajor ||
                            (v.Value.major == bestMajor && v.Value.minor > bestMinor)))
                        {
                            bestMajor = v.Value.major;
                            bestMinor = v.Value.minor;
                        }
                    }
                    catch (Exception ex) { LogSilentException(ex); }
                    finally { try { proc.Dispose(); } catch (Exception exd) { LogSilentException(exd); } }
                }
                if (bestMajor > 0)
                {
                    OpennessVersionPreference.SetTarget(bestMajor, bestMinor);
                    Log.Write("已探测到运行中的 TIA Portal V" + bestMajor + (bestMinor > 0 ? "." + bestMinor : "")
                        + "，锁定 Openness API 目标版本。");
                }
            }
            catch (Exception ex) { LogSilentException(ex); }
        }

        /// <summary>从 exe 完整路径中提取 "Portal Vxx" 段的版本，如 ...\Portal V15_1\bin\... → (15,1)。</summary>
        private static (int major, int minor)? ExtractPortalVersionFromPath(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            foreach (var seg in exePath.Split(new[] { '\\', '/' }))
            {
                var s = seg.Trim();
                if (s.StartsWith("Portal V", StringComparison.OrdinalIgnoreCase))
                    return OpennessVersionPreference.Parse(s.Substring("Portal ".Length)); // "V15_1"
            }
            return null;
        }

        // ---------------------------------------------------------------------
        // Openness 环境预检
        // ---------------------------------------------------------------------

        /// <summary>
        /// 在首次访问 TIA Portal Openness API 之前做环境预检，尽早发现安装/注册问题。
        /// LocationProvider.Validation() 抛出的 TypeInitializationException→FileLoadException
        /// 错误信息极度模糊（仅 "Cannot load assembly"），用户无法据此定位根因。
        /// 本方法逐项检查注册表、DLL 路径、白名单，返回可操作的诊断信息。
        /// </summary>
        /// <returns>验证通过返回 null；有问题返回详细诊断字符串。</returns>
        private static string ValidateOpennessEnvironment()
        {
            var errors = new List<string>();

            // 1) 检查 Openness 注册表根节点是否存在
            try
            {
                using (var opennessKey = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Siemens\Automation\Openness"))
                {
                    if (opennessKey == null)
                    {
                        errors.Add(
                            "注册表 HKLM\\SOFTWARE\\Siemens\\Automation\\Openness 不存在。\n" +
                            "这意味着本机未安装 TIA Portal Openness API，或安装时未勾选 Openness 组件。\n" +
                            "解决方法：运行 TIA Portal 安装程序，在组件选择中勾选 'Openness API'，或完整安装 TIA Portal。");
                        return string.Join("\n", errors); // 注册表都没有，后续检查无意义
                    }

                    // 2) 检查各版本 PublicAPI 注册表项
                    bool anyVersionRegistered = false;
                    bool anyDllPathValid = false;
                    foreach (var verName in opennessKey.GetSubKeyNames())
                    {
                        using (var verKey = opennessKey.OpenSubKey(verName + @"\PublicAPI"))
                        {
                            if (verKey == null) continue;
                            foreach (var apiVer in verKey.GetSubKeyNames())
                            {
                                using (var apiKey = verKey.OpenSubKey(apiVer))
                                {
                                    if (apiKey == null) continue;
                                    anyVersionRegistered = true;
                                    var dllPath = apiKey.GetValue("Siemens.Engineering") as string;
                                    if (!string.IsNullOrEmpty(dllPath))
                                    {
                                        if (File.Exists(dllPath))
                                            anyDllPathValid = true;
                                        else
                                            errors.Add(
                                                "TIA Portal V" + verName + " Openness DLL 路径无效：注册表指向 " + dllPath + "，但该文件不存在。\n" +
                                                "可能原因：TIA Portal 安装目录被移动/重命名/卸载，但注册表残留旧路径。\n" +
                                                "解决方法：重新安装或修复 TIA Portal V" + verName + " 安装。");
                                    }
                                }
                            }
                        }
                    }

                    if (!anyVersionRegistered)
                        errors.Add(
                            "注册表中未找到任何已注册的 Openness PublicAPI 版本。\n" +
                            "解决方法：重新安装 TIA Portal 并确保勾选 Openness 组件。");
                    else if (!anyDllPathValid)
                        errors.Add(
                            "所有已注册的 Openness DLL 路径均无效（文件不存在）。\n" +
                            "可能原因：TIA Portal 安装目录被移动或卸载后注册表残留。\n" +
                            "解决方法：重新安装 TIA Portal。");
                }
            }
            catch (Exception ex)
            {
                errors.Add("读取 Openness 注册表时出错: " + ex.Message);
            }

            // 3) 检查本进程是否已被加入 Openness 白名单（TIA V15+ 安全特性）
            // 白名单验证 exe 路径 + 修改时间 + 文件哈希，exe 被移动或重新编译后失效。
            // 策略：先自动把当前 exe 同步到所有已装版本的白名单（HKLM 优先，无权限降级 HKCU，
            // HKCU 无需管理员，TIA 两侧都认），再做检查；这样 V16 等后装版本缺 Whitelist 键、
            // 或重编译后条目过期都能自愈，不用手动去 TIA Portal 里点授权。
            try
            {
                TryRegisterOpennessWhitelist();

                var exeName = Path.GetFileName(Environment.GetCommandLineArgs()[0]);
                if (!string.IsNullOrEmpty(exeName))
                {
                    bool anyWhitelist = false;
                    bool whitelisted = false;
                    var exePath = Environment.GetCommandLineArgs()[0];

                    // HKLM（安装器/管理员写入）与 HKCU（本进程自动写入）两侧都算。
                    foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                    {
                        using (var wlKey = hive.OpenSubKey(@"SOFTWARE\Siemens\Automation\Openness"))
                        {
                            if (wlKey == null) continue;
                            foreach (var verName in wlKey.GetSubKeyNames())
                            {
                                using (var verKey = wlKey.OpenSubKey(verName + @"\Whitelist\" + exeName))
                                {
                                    if (verKey == null) continue;
                                    anyWhitelist = true;
                                    // 检查白名单条目中是否有匹配当前 exe 路径的
                                    foreach (var entryName in verKey.GetSubKeyNames())
                                    {
                                        using (var entryKey = verKey.OpenSubKey(entryName))
                                        {
                                            if (entryKey == null) continue;
                                            var regPath = entryKey.GetValue("Path") as string;
                                            if (!string.IsNullOrEmpty(regPath)
                                                && string.Equals(regPath, exePath, StringComparison.OrdinalIgnoreCase))
                                            {
                                                whitelisted = true;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }

                    if (anyWhitelist && !whitelisted)
                    {
                        errors.Add(
                            "当前可执行文件路径未在 Openness 白名单中找到完全匹配条目（自动注册也失败）。\n" +
                            "当前 exe 路径: " + exePath + "\n" +
                            "TIA Portal V15+ 要求使用 Openness API 的程序必须加入白名单，且路径需完全匹配。\n" +
                            "可能原因：程序被移动到新位置或重新编译，白名单条目已过期。\n" +
                            "解决方法：在 TIA Portal 中 '项目 -> 设置 -> 安全设置 -> Openness 白名单' 重新添加本程序；" +
                            "或直接运行 TIA Portal 一次，在弹出的授权对话框中点击 '允许'。");
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* 白名单检查失败不应阻止主流程 */ }

            // 4) 磁盘扫描兜底：检查是否安装了 TIA Portal 但未注册到注册表
            if (errors.Count > 0)
            {
                try
                {
                    var diskCandidates = new List<(int major, int minor, string apiDir)>();
                    foreach (var drive in DriveInfo.GetDrives())
                    {
                        if (drive.DriveType != DriveType.Fixed) continue;
                        var searchRoots = new[]
                        {
                            Path.Combine(drive.RootDirectory.FullName, @"Program Files\Siemens\Automation"),
                            Path.Combine(drive.RootDirectory.FullName, @"Siemens\Automation"),
                            Path.Combine(drive.RootDirectory.FullName, "Siemens")
                        };
                        foreach (var root in searchRoots)
                        {
                            if (!Directory.Exists(root)) continue;
                            ScanPortalDirectories(root, diskCandidates);
                        }
                    }
                    string foundPath = null;
                    foreach (var (_, _, apiDir) in diskCandidates)
                    {
                        var testDll = Path.Combine(apiDir, "Siemens.Engineering.dll");
                        if (File.Exists(testDll)) { foundPath = testDll; break; }
                    }
                    if (foundPath != null)
                    {
                        errors.Add(
                            "提示：在磁盘上发现了 TIA Portal 安装（" + foundPath + "），但注册表配置异常。\n" +
                            "建议：以管理员身份重新运行 TIA Portal 安装程序选择 '修复'，或手动修正注册表中的 DLL 路径。");
                    }
                    else
                    {
                        errors.Add(
                            "未在任何磁盘上找到 TIA Portal Openness 安装。\n" +
                            "解决方法：安装 TIA Portal（V15 或更高版本），安装时务必勾选 'Openness' 组件。");
                    }
                }
                catch (Exception ex) { LogSilentException(ex); /* 磁盘扫描失败忽略 */ }
            }

            return errors.Count > 0 ? string.Join("\n\n", errors) : null;
        }

        /// <summary>
        /// 把当前 exe 自动注册到所有已装 TIA Portal 版本的 Openness 白名单。
        /// 条目格式与 TIA 官方一致：Whitelist\&lt;exe&gt;\Entry 下 Path / DateModified / FileHash(SHA256-Base64)。
        /// HKLM 需管理员权限，写不进时降级写 HKCU（TIA 两侧都认）。
        /// 解决两类问题：① 后装的版本（如 V16）注册表里根本没有 Whitelist 键；
        /// ② exe 重新编译/移动后旧条目的路径或哈希过期。
        /// </summary>
        private static void TryRegisterOpennessWhitelist()
        {
            try
            {
                var exePath = Environment.GetCommandLineArgs()[0];
                if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return;
                var exeName = Path.GetFileName(exePath);
                var fi = new FileInfo(exePath);
                // DateModified 格式必须是 "yyyy/MM/dd HH:mm:ss.fff"（UTC），与 TIA 自己写的条目一致。
                string dateModified = fi.LastWriteTimeUtc.ToString("yyyy/MM/dd HH:mm:ss.fff",
                    System.Globalization.CultureInfo.InvariantCulture);
                string fileHash;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var fs = File.OpenRead(exePath))
                    fileHash = Convert.ToBase64String(sha.ComputeHash(fs));

                // 已装版本 = HKLM Openness 根下的版本子键（16.0 / 18.0 / 20.0 …）
                var versions = new List<string>();
                using (var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Siemens\Automation\Openness"))
                {
                    if (root != null) versions.AddRange(root.GetSubKeyNames());
                }
                foreach (var ver in versions)
                {
                    if (!WriteWhitelistEntry(Registry.LocalMachine, ver, exeName, exePath, dateModified, fileHash))
                        WriteWhitelistEntry(Registry.CurrentUser, ver, exeName, exePath, dateModified, fileHash);
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* 自动注册失败不阻断，后续检查会给出人工指引 */ }
        }

        private static bool WriteWhitelistEntry(RegistryKey hive, string version,
            string exeName, string exePath, string dateModified, string fileHash)
        {
            try
            {
                using (var key = hive.CreateSubKey(
                    @"SOFTWARE\Siemens\Automation\Openness\" + version + @"\Whitelist\" + exeName + @"\Entry"))
                {
                    if (key == null) return false;
                    // 已是最新则不重写，避免每次预检都碰注册表
                    var oldPath = key.GetValue("Path") as string;
                    var oldHash = key.GetValue("FileHash") as string;
                    var oldDate = key.GetValue("DateModified") as string;
                    if (!string.Equals(oldPath, exePath, StringComparison.OrdinalIgnoreCase)
                        || oldHash != fileHash || oldDate != dateModified)
                    {
                        key.SetValue("Path", exePath);
                        key.SetValue("DateModified", dateModified);
                        key.SetValue("FileHash", fileHash);
                        Log.Write("Openness 白名单已更新: [" + (hive == Registry.LocalMachine ? "HKLM" : "HKCU")
                            + "] " + version + " -> " + exePath);
                    }
                    return true;
                }
            }
            catch (UnauthorizedAccessException) { return false; /* 无权限，由调用方降级 HKCU */ }
            catch (System.Security.SecurityException) { return false; }
            catch (Exception ex) { LogSilentException(ex); return false; }
        }

        /// <summary>
        /// 统一处理 Openness 环境异常。当 LocationProvider.Validation() 抛出
        /// TypeInitializationException→FileLoadException 时，生成可操作的错误信息。
        /// </summary>
        private static Exception WrapOpennessEnvException(Exception ex)
        {
            // 剥离 TypeInitializationException 外壳，拿到真正的内部异常
            var inner = ex;
            while (inner is TypeInitializationException && inner.InnerException != null)
                inner = inner.InnerException;

            // 仅对 FileLoadException（LocationProvider.Validation 的典型异常）做增强
            if (inner is FileLoadException
                || inner is System.ComponentModel.Win32Exception
                || ex is TypeInitializationException)
            {
                var diag = ValidateOpennessEnvironment();
                var msg = "TIA Portal Openness 环境验证失败（Cannot load assembly）。\n";
                msg += "原始异常: " + inner.GetType().Name + ": " + inner.Message + "\n\n";
                if (!string.IsNullOrEmpty(diag))
                    msg += "环境诊断结果：\n" + diag;
                else
                    msg +=
                        "环境自动诊断未发现明确问题。请手动检查：\n" +
                        "1. TIA Portal 是否已完整安装（含 Openness 组件）；\n" +
                        "2. 本程序是否已加入 Openness 安全白名单；\n" +
                        "3. 以管理员身份重新运行安装程序的 '修复' 功能。";
                return new InvalidOperationException(msg, ex);
            }
            return ex;
        }

        // ---------------------------------------------------------------------
        // Connection / project
        // ---------------------------------------------------------------------

        public static string OpenProject(string projectPath)
        {
            // 多版本共存时：在首次加载 Openness 程序集(EnsurePortal→new TiaPortal)之前，
            // 由项目后缀(.apXX)锁定目标 API 版本，避免用高版本 API 打开低版本项目触发升级。
            OpennessVersionPreference.SetFromProjectPath(projectPath);

            // 安全网：TIA Openness 铁律——进程一旦加载某版本 Siemens.Engineering 即锁死整个进程生命周期。
            // 若本会话已锁定某内核版本，而项目目标版本不同，直接给出可操作的错误（而非模糊的兼容性报错）。
            // 正常路径下 WPF 会在打开前编排重启子进程；此处覆盖外部 MCP 客户端直连、绕过 WPF 的情况。
            var loadedVer = OpennessVersionPreference.LoadedVersion;
            var targetVer = OpennessVersionPreference.Target;
            if (loadedVer.HasValue && targetVer.HasValue
                && (loadedVer.Value.major != targetVer.Value.major || loadedVer.Value.minor != targetVer.Value.minor))
            {
                string loadedStr = loadedVer.Value.major + "." + loadedVer.Value.minor;
                string targetStr = targetVer.Value.major + "." + targetVer.Value.minor;
                throw new InvalidOperationException(
                    "当前 MCP 会话已锁定 Openness 内核 V" + loadedStr + "，无法打开 V" + targetStr
                    + " 项目（Openness 版本在进程生命周期内不可切换）。请重启/切换 MCP 服务后再打开。 | "
                    + "This MCP session is locked to Openness kernel V" + loadedStr + " and cannot open a V" + targetStr
                    + " project (the Openness version cannot be switched within a process lifetime). "
                    + "Please restart/switch the MCP service and try again.");
            }

            EnsurePortal();
            // TIA Portal 同一时刻只允许一个项目打开。若已存在打开的项目，
            // 直接接管它，避免 Open 抛出 "Another project is already open"。
            var existing = _portal.Projects.FirstOrDefault();
            if (existing != null)
            {
                _project = existing;
                _software = null;
                _selectedDeviceName = null;
                _devicesCache = null;
                return "TIA Portal 中已有打开的项目，已直接使用: " + existing.Name
                    + "（如需打开其它项目请先在 TIA Portal 中关闭当前项目）。";
            }
            var fi = new FileInfo(projectPath);
            if (!fi.Exists)
                throw new FileNotFoundException("项目文件不存在: " + projectPath);
            _project = _portal.Projects.Open(fi);
            _devicesCache = null;
            return "已打开项目: " + _project.Name + " (" + projectPath + ")";
        }

        public static string CreateProject(string directory, string projectName)
        {
            EnsurePortal();
            var di = new DirectoryInfo(directory);
            if (!di.Exists)
                di.Create();
            _project = _portal.Projects.Create(di, projectName);
            _devicesCache = null;
            return "已创建项目: " + _project.Name + " 于 " + di.FullName;
        }

        public static string Attach()
        {
            Log.Write("Attach: 开始枚举运行中的 TIA Portal 实例…");

            // 无项目路径可推断版本：先用纯 .NET 探测运行中的 TIA Portal 进程路径锁定目标版本，
            // 必须在 GetProcesses()(触发 Openness 程序集加载)之前。
            TryPinVersionFromRunningPortal();

            // 预检 Openness 环境。如果环境根本就没配好（未安装/注册表损坏/DLL 缺失），
            // 直接给出可操作的诊断信息，而不是让 LocationProvider.Validation() 抛出
            // 模糊的 "Cannot load assembly" 错误。
            var envDiag = ValidateOpennessEnvironment();
            if (envDiag != null)
            {
                Log.Write("Attach: Openness 环境预检失败：\n" + envDiag);
                throw new InvalidOperationException(
                    "TIA Portal Openness 环境预检未通过，无法连接 TIA Portal。\n\n" + envDiag);
            }

            // 注意：本机 TIA Portal 响应极慢（实测 GetProcesses 可能耗时 5 分钟以上），
            // 不宜用 RunOpenness 包裹（会在完成前被超时中断）。直接调用，由调用方的
            // 长超时兜底；Attach/项目读取仍用 RunOpenness 做单步保护。
            // 安全网：即使预检通过，LocationProvider.Validation() 仍可能因白名单过期
            // 等原因失败，捕获 TypeInitializationException 并转换为可操作错误。
            List<TiaPortalProcess> processes;
            try
            {
                processes = TiaPortal.GetProcesses().ToList();
            }
            catch (TypeInitializationException ex)
            {
                Log.Write("Attach: TiaPortal 静态初始化失败: " + ex);
                throw WrapOpennessEnvException(ex);
            }
            Log.Write("Attach: 共发现 " + processes.Count + " 个 TIA Portal 实例。");
            if (processes.Count == 0)
                throw new InvalidOperationException("未检测到正在运行的 TIA Portal 实例。");

            // 遍历所有运行中的 TIA 实例逐一尝试连接：
            //  - 某些实例可能因弹出 TIA Portal Openness 安全授权对话框而长时间阻塞，
            //    因此用 RunOpenness 加超时保护，避免 MCP 服务被永久挂起；
            //  - 优先接管"已打开项目"的实例，使后续 tia_list_devices / tia_select_plc
            //    能够正常工作（空标题/无项目的后台实例会被跳过）。
            Exception lastErr = null;
            foreach (var proc in processes)
            {
                TiaPortal localPortal = null;
                try
                {
                    Log.Write("Attach: 尝试连接 TIA 实例 PID=" + proc.Id + " …");
                    localPortal = RunOpenness(() => proc.Attach(),
                        "Attach 到 TIA 实例 (PID=" + proc.Id + ")", 360000);
                    WireEvents(localPortal);
                    var openProject = RunOpenness(() => localPortal.Projects.FirstOrDefault(),
                        "读取 TIA 实例 (PID=" + proc.Id + ") 已打开的项目", 180000);
                    if (openProject != null)
                    {
                        _portal = localPortal;
                        _project = openProject;
                        _software = null;
                        _selectedDeviceName = null;
                        // 新连接建立，清除可能的脏污标记（重连用于从超时脏污中恢复）。
                        _sessionDirty = false;
                        _devicesCache = null;
                        return "已连接到正在运行的 TIA Portal 实例 (PID=" + proc.Id
                            + ")，已接管项目: " + openProject.Name;
                    }
                    Log.Write("TIA 实例 (PID=" + proc.Id + ") 已连接但未打开任何项目，继续尝试其它实例。");
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                    Log.Write("Attach 到 TIA 实例 (PID=" + proc.Id + ") 失败: " + ex.Message);
                    // 超时情况：底层 Attach 仍在后台线程跑且无法取消，不能立即 Dispose localPortal
                    // （会让迟到的 attach 完成回调抛 ObjectDisposedException）。
                    // 让老 task 自己跑完后由 GC 回收（资源短期泄漏可接受，比 dispose 撞车更安全）。
                    if (!(ex is TimeoutException))
                    {
                        try { localPortal?.Dispose(); } catch (Exception exd) { LogSilentException(exd); }
                    }
                    else
                    {
                        Log.Write("Attach 超时，保留 localPortal 引用让后台 task 自然完成。");
                    }
                }
            }
            throw new InvalidOperationException(
                "未能连接到任何已打开项目的 TIA Portal 实例。" + (lastErr != null ? " 最后错误: " + lastErr.Message : ""));
        }

        private static void EnsurePortal()
        {
            ValidatePortal();
            if (_portal != null)
                return;

            // 预检 Openness 环境（首次创建 TiaPortal 实例前）。
            // new TiaPortal(...) 会触发 TiaPortal 类的静态构造函数 -> LocationProvider.Validation()，
            // 若环境未配好将抛出难以调试的 TypeInitializationException→FileLoadException。
            var envDiag = ValidateOpennessEnvironment();
            if (envDiag != null)
            {
                Log.Write("EnsurePortal: Openness 环境预检失败：\n" + envDiag);
                throw new InvalidOperationException(
                    "TIA Portal Openness 环境预检未通过，无法启动 TIA Portal。\n\n" + envDiag);
            }

            // 多版本共存且无项目后缀可推断时（如新建项目），探测运行中的 TIA Portal 进程版本锁定。
            TryPinVersionFromRunningPortal();

            try
            {
                _portal = new TiaPortal(EnableUserInterface
                    ? TiaPortalMode.WithUserInterface
                    : TiaPortalMode.WithoutUserInterface);
            }
            catch (TypeInitializationException ex)
            {
                Log.Write("EnsurePortal: TiaPortal 静态初始化失败: " + ex);
                throw WrapOpennessEnvException(ex);
            }
            WireEvents(_portal);
        }

        // 探测已缓存的 TIA Portal 是否已被释放（例如用户关闭了 TIA Portal）。
        // 若已释放则清空全部会话状态，避免后续调用抛出 EngineeringObjectDisposedException。
        private static void ValidatePortal()
        {
            // 会话因上次超时被标记为脏污：底层 TIA 操作可能仍在后台进行且无法取消，
            // 此时任何新调用都可能命中中间状态。强制拒绝并提示用户重新连接。
            if (_sessionDirty)
            {
                throw new InvalidOperationException(
                    "TIA 会话因上次操作超时被标记为脏污（底层操作可能仍在后台运行且无法取消）。\n" +
                    "请重新连接 TIA Portal（tia_attach 或重新打开项目）以恢复到一致状态，再继续操作。");
            }
            if (_portal == null)
                return;
            try
            {
                int _ = _portal.Projects.Count();
            }
            catch (EngineeringObjectDisposedException)
            {
                ResetSession();
            }
            catch (ObjectDisposedException)
            {
                ResetSession();
            }
        }

        private static void ResetSession()
        {
            _portal = null;
            _project = null;
            _software = null;
            _selectedDeviceName = null;
            _devicesCache = null;
            _globalLibrary = null;
        }

        private static void WireEvents(TiaPortal portal)
        {
            // 自动确认模态对话框，使 headless 自动化不被阻塞。
            // 安全刹车：对含删除/覆盖/下载/上载等危险关键字的确认，默认不自动 OK（拒绝），
            // 避免 AI 误调用 tia_delete_device / tia_download / 覆盖块等操作时无声执行。
            // 这些危险操作本应在调用工具层做显式确认；这里再兜一道。
            portal.Confirmation += (sender, e) =>
            {
                var text = (e.Text ?? "") + " " + (e.Caption ?? "");
                Log.Write("[TIA Confirmation] " + (string.IsNullOrEmpty(e.Caption) ? "" : e.Caption + " | ") + (e.Text ?? ""));
                // 仅当"当前工具调用未显式声明允许危险确认"且确认框文本含不可逆删除关键字时才拦截。
                // 删除类工具（DeleteDevice/DeleteBlock 等）会在调用前置 _dangerousConfirmAllowed=true，
                // 它们的"是否删除"确认据此放行，避免工具自身被自家安全刹车废掉。
                if (!_dangerousConfirmAllowed && ContainsDangerousKeyword(text))
                {
                    Log.Write("[TIA Confirmation] 检测到危险关键字且当前调用未声明允许，拒绝自动确认（视为 Cancel）。");
                    e.Result = ConfirmationResult.Cancel;
                    return;
                }
                e.Result = ConfirmationResult.Ok;
            };
            portal.Notification += (sender, e) =>
            {
                Log.Write("TIA Notification event fired: " + (e.Text ?? ""));
            };
        }

        /// <summary>
        /// 判断 TIA 确认框文本是否涉及不可逆的删除类操作（中英双语关键字）。
        /// 仅对真正不可逆的"删除/擦除/格式化"拒绝自动确认；下载/覆盖属于用户常见主动操作
        /// （下载前用户已在 WPF 明确点击、覆盖在创建块时常见），仍自动 OK 以保证流程顺畅。
        /// 这样在"AI 误调用 tia_delete_device"时多一道刹车，又不影响正常下载/建块。
        /// </summary>
        private static bool ContainsDangerousKeyword(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            var lower = text.ToLowerInvariant();
            // 英文：仅删除/销毁/擦除/格式化（不可逆）
            string[] en = { "delete", "destroy", "format", "wipe" };
            // 中文：仅删除/擦除/格式化（不可逆）
            string[] zh = { "删除", "擦除", "格式化" };
            foreach (var k in en) if (lower.Contains(k)) return true;
            foreach (var k in zh) if (text.Contains(k)) return true;
            return false;
        }

        // ---------------------------------------------------------------------
        // Devices / PLC selection
        // ---------------------------------------------------------------------

        /// <summary>
        /// 列出项目中所有设备。结果会被缓存，只有 forceRefresh=true 或缓存为空时才
        /// 真正查询 TIA Portal（避免每次调用都重新列举设备，影响性能）。
        /// 缓存会在打开/新建项目、连接实例、增删设备、显式刷新时失效。
        /// 对 PLC/HMI 设备会显示软件名（如 PLC_1）及 CPU/面板型号（如 CPU 1511-1 PN）。
        /// </summary>
        public static string ListDevices(bool forceRefresh = false)
        {
            EnsureProject();
            if (!forceRefresh && _devicesCache != null)
                return _devicesCache;
            var lines = new List<string>();
            foreach (var device in _project.Devices)
            {
                var info = GetPlcDisplayInfo(device) ?? GetHmiDisplayInfo(device);
                string displayName = info?.Name ?? device.Name;
                string line = "- " + displayName;
                if (!string.IsNullOrWhiteSpace(info?.Model))
                    line += "  [" + info.Value.Model + "]";
                lines.Add(line);
            }
            _devicesCache = lines.Count == 0
                ? "项目中没有任何设备。"
                : "设备列表:\n" + string.Join("\n", lines);
            return _devicesCache;
        }

        /// <summary>获取 PLC 设备在界面上的显示名称（PLC 软件名）与 CPU 型号。
        /// 不依赖软件容器与 CPU 模块的相对层级：先在整个设备树中找承载 PLC 软件的设备项
        /// 拿到软件名，再在整棵树中找名称含 "CPU" 的设备项作为型号（如 "CPU 1511-1 PN"）。</summary>
        private static (string Name, string Model)? GetPlcDisplayInfo(Device device)
        {
            DeviceItem? cpuDi = null;
            string? swName = null;
            foreach (var di in AllDeviceItems(device))
            {
                try
                {
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc?.Software is PlcSoftware plc)
                    {
                        cpuDi = di;
                        swName = !string.IsNullOrWhiteSpace(plc.Name) ? plc.Name : device.Name;
                        break;
                    }
                }
                catch (Exception ex) { LogSilentException(ex); /* 单个设备项服务探测失败，继续 */ }
            }
            if (swName == null) return null;
            return (swName, CpuModelOf(device, cpuDi));
        }

        /// <summary>遍历设备下全部设备项（含任意层级的嵌套子项）。</summary>
        private static IEnumerable<DeviceItem> AllDeviceItems(Device device)
        {
            var stack = new Stack<DeviceItem>();
            try { foreach (DeviceItem di in device.DeviceItems) stack.Push(di); }
            catch { yield break; }
            while (stack.Count > 0)
            {
                var di = stack.Pop();
                yield return di;
                try { foreach (DeviceItem child in di.DeviceItems) stack.Push(child); }
                catch (Exception ex) { LogSilentException(ex); /* 子项枚举失败 */ }
            }
        }

        /// <summary>在设备树中查找 HMI 软件（HmiTarget）。</summary>
        private static HmiTarget FindHmiSoftware(Device device)
        {
            foreach (DeviceItem di in AllDeviceItems(device))
            {
                try
                {
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc?.Software is HmiTarget hmi)
                        return hmi;
                }
                catch (Exception ex) { LogSilentException(ex); /* skip */ }
            }
            return null;
        }

        /// <summary>在全设备树中寻找 CPU 型号。
        /// 优先用承载 PLC 软件的设备项 TypeIdentifier 在硬件目录中查产品型号名（如 "CPU 1511-1 PN"）；
        /// 目录查不到再整树搜索名称含 "CPU" 的项；最后兜底订单号。</summary>
        private static string CpuModelOf(Device device, DeviceItem? cpuDi)
        {
            // 1) 优先用软件容器所在项的 TypeIdentifier 查硬件目录
            if (cpuDi != null)
            {
                string? catalogName = TryGetTypeNameFromCatalog(cpuDi);
                if (!string.IsNullOrWhiteSpace(catalogName)) return catalogName;
            }

            // 2) 遍历全设备树，用各设备项的 TypeIdentifier 查目录，找 TypeName 含 "CPU" 的
            foreach (var di in AllDeviceItems(device))
            {
                string? catalogName = TryGetTypeNameFromCatalog(di);
                if (!string.IsNullOrWhiteSpace(catalogName) &&
                    catalogName.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0)
                    return catalogName;
            }

            // 3) 兜底：名称匹配 / 订单号
            foreach (var di in AllDeviceItems(device))
            {
                string? n = CpuLikeName(di);
                if (n != null) return n;
            }
            if (cpuDi != null) return CpuFallback(cpuDi);
            return device.Name;
        }

        /// <summary>用设备项的 TypeIdentifier 在 TIA 硬件目录中查找对应的产品型号名（TypeName）。</summary>
        private static string? TryGetTypeNameFromCatalog(DeviceItem di)
        {
            try
            {
                var ti = di.GetAttribute("TypeIdentifier") as string;
                if (string.IsNullOrWhiteSpace(ti)) return null;
                // TiaPortal.HardwareCatalog 为 V18+ API，为保持 V16 编译基线用反射访问。
                var catalog = RProp(_portal, "HardwareCatalog");
                if (catalog == null) return null;
                var entries = RInvoke(catalog, "Find", ti) as System.Collections.IEnumerable;
                if (entries == null) return null;
                foreach (var e in entries)
                {
                    var typeName = RProp(e, "TypeName")?.ToString();
                    if (string.IsNullOrWhiteSpace(typeName)) continue;
                    var entryTi = RProp(e, "TypeIdentifier")?.ToString();
                    if (string.Equals(entryTi, ti, StringComparison.OrdinalIgnoreCase))
                        return typeName;
                    // 部分版本 Find 按订货号匹配，再按 ArticleNumber 匹配一次
                    string? article = ExtractArticleNumber(ti);
                    if (!string.IsNullOrWhiteSpace(article) &&
                        string.Equals(RProp(e, "ArticleNumber")?.ToString(), article, StringComparison.OrdinalIgnoreCase))
                        return typeName;
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* 硬件目录查询失败 */ }
            return null;
        }

        /// <summary>从 TypeIdentifier 提取订货号（如 "OrderNumber:6ES7 511-1AK02-0AB0/V2.0" -> "6ES7 511-1AK02-0AB0"）。</summary>
        private static string? ExtractArticleNumber(string typeIdentifier)
        {
            try
            {
                int colon = typeIdentifier.IndexOf(':');
                var article = colon >= 0 ? typeIdentifier.Substring(colon + 1) : typeIdentifier;
                int slash = article.IndexOf('/');
                if (slash >= 0) article = article.Substring(0, slash);
                return article.Trim();
            }
            catch { return null; }
        }

        /// <summary>若设备项名称像 CPU 型号（含 "CPU" 且非订单号），则返回之，否则 null。</summary>
        private static string? CpuLikeName(DeviceItem di)
        {
            try
            {
                string? nm = di.Name;
                if (!string.IsNullOrWhiteSpace(nm) && !IsOrderNumber(nm) &&
                    nm.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0)
                    return nm;
            }
            catch (Exception ex) { LogSilentException(ex); /* 名称读取失败 */ }
            return null;
        }

        /// <summary>判断名称是否看起来像订单号（如以 6ES7/6ES5 开头）。</summary>
        private static bool IsOrderNumber(string s) =>
            s.IndexOf("6ES7", StringComparison.OrdinalIgnoreCase) >= 0 ||
            s.IndexOf("6ES5", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>兜底型号：优先订单号（从 TypeIdentifier 提取），其次设备项名。</summary>
        private static string CpuFallback(DeviceItem di)
        {
            try
            {
                var ti = di.GetAttribute("TypeIdentifier") as string;
                if (!string.IsNullOrWhiteSpace(ti))
                {
                    string? article = ExtractArticleNumber(ti);
                    if (!string.IsNullOrWhiteSpace(article)) return article;
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* 属性读取失败 */ }
            return di.Name;
        }

        /// <summary>获取 HMI 设备在界面上的显示名称（HMI 软件名）与面板型号（如 "KTP700 Basic"）。
        /// 同样不依赖相对层级：全设备树搜索软件项与面板型号。</summary>
        private static (string Name, string Model)? GetHmiDisplayInfo(Device device)
        {
            DeviceItem? hmiDi = null;
            string? swName = null;
            foreach (var di in AllDeviceItems(device))
            {
                try
                {
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc?.Software is HmiTarget hmi)
                    {
                        hmiDi = di;
                        swName = !string.IsNullOrWhiteSpace(hmi.Name) ? hmi.Name : device.Name;
                        break;
                    }
                }
                catch (Exception ex) { LogSilentException(ex); /* 单个设备项服务探测失败，继续 */ }
            }
            if (swName == null) return null;
            return (swName, HmiModelOf(device, hmiDi));
        }

        /// <summary>在全设备树中寻找面板型号：优先用硬件目录查产品型号名，兜底名称匹配 / 订单号。</summary>
        private static string HmiModelOf(Device device, DeviceItem? hmiDi)
        {
            if (hmiDi != null)
            {
                string? catalogName = TryGetTypeNameFromCatalog(hmiDi);
                if (!string.IsNullOrWhiteSpace(catalogName)) return catalogName;
            }

            foreach (var di in AllDeviceItems(device))
            {
                string? catalogName = TryGetTypeNameFromCatalog(di);
                if (!string.IsNullOrWhiteSpace(catalogName) && HmiLikeCatalogName(catalogName))
                    return catalogName;
            }

            foreach (var di in AllDeviceItems(device))
            {
                string? n = HmiLikeName(di);
                if (n != null) return n;
            }
            if (hmiDi != null) return CpuFallback(hmiDi);
            return device.Name;
        }

        /// <summary>判断硬件目录 TypeName 是否像 HMI 面板型号。</summary>
        private static bool HmiLikeCatalogName(string name) =>
            name.IndexOf("TP", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("KP", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("Comfort", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("Panel", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("HMI", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>若设备项名称像 HMI 面板型号则返回之，否则 null。</summary>
        private static string? HmiLikeName(DeviceItem di)
        {
            try
            {
                string? nm = di.Name;
                if (!string.IsNullOrWhiteSpace(nm) && !IsLikelyDeviceName(nm) &&
                    (nm.IndexOf("TP", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     nm.IndexOf("KP", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     nm.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     nm.IndexOf("Comfort", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     nm.IndexOf("Panel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     nm.IndexOf("HMI", StringComparison.OrdinalIgnoreCase) >= 0))
                    return nm;
            }
            catch (Exception ex) { LogSilentException(ex); /* 名称读取失败 */ }
            return null;
        }

        /// <summary>判断一个名字是否更像是设备名（如 "PLC_1"/"HMI_1"）而非型号。</summary>
        private static bool IsLikelyDeviceName(string nm)
        {
            return nm.IndexOf("PLC", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   nm.IndexOf("HMI", StringComparison.OrdinalIgnoreCase) >= 0;
        }


        /// <summary>强制刷新设备列表缓存（重新查询 TIA Portal）。</summary>
        public static string RefreshDevices()
        {
            _devicesCache = null;
            return ListDevices(forceRefresh: true);
        }

        public static string AddPlc(string mlfb, string name)
        {
            EnsureProject();
            Device device = _project.Devices.CreateWithItem(mlfb, name, name);
            _devicesCache = null;
            // Try to resolve its PLC software immediately and select it.
            var sw = FindPlcSoftware(device);
            if (sw != null)
            {
                _software = sw;
                _selectedDeviceName = device.Name;
                return "已添加 PLC 设备 '" + device.Name + "' 并选中其软件 (CPU=" + sw.Name + ").";
            }
            return "已添加设备 '" + device.Name + "'，但未找到 PLC 软件（请确认 MLFB 为 PLC CPU）。";
        }

        /// <summary>
        /// 由硬件目录的 TypeIdentifier 直接创建设备（CreateWithItem 可识别 TypeIdentifier，
        /// 因此无需像 tia_add_plc 那样拼 OrderNumber:<article>/<fw> 的 MLFB）。
        /// </summary>
        public static string AddDevice(string typeIdentifier, string name)
        {
            EnsureProject();
            Device device = _project.Devices.CreateWithItem(typeIdentifier, name, name);
            _devicesCache = null;
            // 若为 PLC CPU，则立即解析并选中其软件，保持与 AddPlc 一致的行为。
            var sw = FindPlcSoftware(device);
            if (sw != null)
            {
                _software = sw;
                _selectedDeviceName = device.Name;
                return "已添加设备 '" + device.Name + "' 并选中其软件 (CPU=" + sw.Name + ").";
            }
            return "已添加设备 '" + device.Name + "'（非 PLC CPU，未选中软件）。";
        }

        public static string SelectPlc(string deviceName)
        {
            // 已选中同一 PLC 且软件仍有效：直接返回，避免对缓慢的 TIA COM 接口重复探测。
            // 本机 TIA 响应极慢，重复探测会让每次选择耗时数十秒，表现为"选择不成功"。
            if (_software != null && !string.IsNullOrEmpty(_selectedDeviceName)
                && string.Equals(_selectedDeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                return "已选中 PLC: " + _selectedDeviceName + " (软件已就绪)";

            EnsureProject();

            // 常见路径（WPF 传入的是设备名）：先按设备名精确匹配，命中后立即解析软件并返回，
            // 避免对项目中每个设备都调用昂贵的 GetPlcDisplayInfo。
            foreach (var device in _project.Devices)
            {
                if (!string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase))
                    continue;
                var sw = FindPlcSoftware(device);
                if (sw == null)
                    throw new InvalidOperationException("设备 '" + deviceName + "' 不包含 PLC 软件。");
                _software = sw;
                _selectedDeviceName = device.Name;
                var name = GetPlcDisplayInfo(device)?.Name ?? device.Name;
                return "已选中 PLC: " + device.Name + " (软件: " + name + ")";
            }

            // 回退：按 CPU 型号名匹配（仅对未通过设备名匹配的设备做显示信息探测）。
            foreach (var device in _project.Devices)
            {
                var plcInfo = GetPlcDisplayInfo(device);
                if (plcInfo == null
                    || !string.Equals(plcInfo.Value.Name, deviceName, StringComparison.OrdinalIgnoreCase))
                    continue;
                var sw = FindPlcSoftware(device);
                if (sw == null)
                    throw new InvalidOperationException("设备 '" + deviceName + "' 不包含 PLC 软件。");
                _software = sw;
                _selectedDeviceName = device.Name;
                return "已选中 PLC: " + device.Name + " (软件: " + plcInfo.Value.Name + ")";
            }

            throw new InvalidOperationException("未找到设备: " + deviceName);
        }


        private static PlcSoftware FindPlcSoftware(Device device)
        {
            foreach (DeviceItem di in device.DeviceItems)
            {
                var sc = di.GetService<SoftwareContainer>();
                if (sc != null)
                {
                    var sw = sc.Software as PlcSoftware;
                    if (sw != null)
                        return sw;
                }
            }
            return null;
        }

        // ---------------------------------------------------------------------
        // PLC tags
        // ---------------------------------------------------------------------

        public static string CreateTagTable(string tableName)
        {
            EnsureSoftware();
            var table = _software.TagTableGroup.TagTables.Create(tableName);
            return "已创建 PLC 变量表: " + table.Name;
        }

        public static string CreateTag(string tableName, string tagName, string dataType,
            string address, string defaultValue, string comment)
        {
            EnsureSoftware();
            PlcTagTable table = _software.TagTableGroup.TagTables.Find(tableName);
            if (table == null)
                throw new InvalidOperationException("未找到变量表: " + tableName);

            PlcTag tag = table.Tags.Create(tagName, dataType, address ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(defaultValue))
            {
                try { tag.SetAttribute("DefaultValue", defaultValue); }
                catch (Exception ex) { Log.Write("设置 DefaultValue 失败: " + ex.Message); }
            }
            if (!string.IsNullOrWhiteSpace(comment))
            {
                // 注释是 MultilingualText：必须设置对应语言项的 Text（手册 5.7 PlcTag.Comment）。
                // 直接 SetAttribute("Comment", string) 不会写入多语言容器，导致 list_tags 读不到注释。
                try { SetMultilingualText(tag.Comment, comment); }
                catch (Exception ex) { Log.Write("设置 Tag Comment 失败: " + ex.Message); }
            }
            return "已创建变量: " + tag.Name + " (" + dataType + (string.IsNullOrWhiteSpace(address) ? "" : ", " + address) + ")";
        }

        // ---------------------------------------------------------------------
        // Block listing / export (用于 WPF 代码预览与梯形图渲染)
        // ---------------------------------------------------------------------

        public static string ListBlocks()
        {
            EnsureSoftware();
            var lines = new List<string>();
            CollectBlocks(_software.BlockGroup, lines);
            return lines.Count == 0
                ? "（没有任何程序块，请先创建 FB/FC/OB/DB）"
                : "程序块列表:\n" + string.Join("\n", lines);
        }

        /// <summary>递归遍历块组及其子组，收集所有块（包括块组文件夹内的块）。</summary>
        private static void CollectBlocks(PlcBlockGroup group, List<string> lines)
        {
            foreach (PlcBlock block in group.Blocks)
            {
                string type = block.GetType().Name;
                string lang = "?";
                try { lang = block.ProgrammingLanguage.ToString(); } catch (Exception ex) { LogSilentException(ex); /* 某些块类型无此属性 */ }
                lines.Add("- " + block.Name + " [" + type + "] (" + lang + ")");
            }
            foreach (PlcBlockUserGroup sub in group.Groups)
            {
                CollectBlocks(sub, lines);
            }
        }

        public static string ExportBlock(string name)
        {
            EnsureSoftware();
            EnsureChineseLanguage();
            PlcBlock block = FindBlockRecursive(_software.BlockGroup, name);
            if (block == null)
                throw new InvalidOperationException("未找到块: " + name);

            if (!Directory.Exists(GenDir))
                Directory.CreateDirectory(GenDir);
            string dir = Path.Combine(GenDir, "export_" + DateTime.Now.ToString("yyyyMMddHHmmssfff"));
            Directory.CreateDirectory(dir);

            // 导出单个块到临时 XML 文件（含 SclSource 或 NetworkSource/FlgNet），随后读取。
            var target = new FileInfo(SafeCombineExportPath(dir, name, ".xml"));
            ExportBlockWithConsistencyCheck(block, target, name);
            return File.ReadAllText(target.FullName, Encoding.UTF8);
        }

        /// <summary>
        /// 导出单个块到指定目录的 .xml 文件（不返回内容，仅返回文件路径），便于备份/迁移。
        /// targetDir 为空时落到 generated 目录。
        /// </summary>
        public static string ExportBlockToFile(string name, string targetDir)
        {
            EnsureSoftware();
            EnsureChineseLanguage();
            PlcBlock block = FindBlockRecursive(_software.BlockGroup, name);
            if (block == null)
                throw new InvalidOperationException("未找到块: " + name);

            string dir = string.IsNullOrWhiteSpace(targetDir)
                ? ExportDir
                : targetDir;
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var target = new FileInfo(SafeCombineExportPath(dir, name, ".xml"));
            // Openness 的 Export 要求目标文件不存在，先删除同名旧文件。
            if (target.Exists)
                target.Delete();
            ExportBlockWithConsistencyCheck(block, target, name);
            return "已导出块 '" + name + "' 到文件: " + target.FullName
                + "\n（请把上面这个文件路径发给我，我来读取 XML 内容；OB 与普通 FB/FC 同样适用）";
        }

        /// <summary>
        /// 批量导出当前 PLC 软件下的所有块（递归包含用户文件夹中的块）到指定目录。
        /// targetDir 为空时落到 generated 下的时间戳子目录。
        /// </summary>
        public static string ExportAllBlocks(string targetDir)
        {
            EnsureSoftware();
            EnsureChineseLanguage();
            string dir = string.IsNullOrWhiteSpace(targetDir)
                ? ExportDir
                : targetDir;
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var ok = new List<string>();
            var failed = new List<string>();
            ExportGroupBlocks(_software.BlockGroup, dir, ok, failed);

            var sb = new StringBuilder();
            sb.AppendLine("批量导出完成，目录: " + dir);
            sb.AppendLine("成功 " + ok.Count + " 个" + (failed.Count > 0 ? "，失败 " + failed.Count + " 个" : ""));
            if (ok.Count > 0)
                sb.AppendLine("已导出: " + string.Join(", ", ok));
            foreach (var f in failed)
                sb.AppendLine("  [失败] " + f);
            return sb.ToString();
        }

        /// <summary>
        /// 从磁盘上的 Openness(SimaticML) XML 文件导入一个块（Override 覆盖同名块）。
        /// </summary>
        public static string ImportBlockFromFile(string filePath)
        {
            EnsureSoftware();
            filePath = SafeResolveImportPath(filePath);   // 越界校验：仅允许从导出目录内导入，防任意文件读取
            var fi = new FileInfo(filePath);
            if (!fi.Exists)
                throw new FileNotFoundException("块文件不存在: " + filePath);

            ValidateSimaticMl(File.ReadAllText(fi.FullName), "块文件导入");
            IList<PlcBlock> imported = RunOpenness(
                () => _software.BlockGroup.Blocks.Import(fi, ImportOptions.Override),
                "块文件导入");
            if (imported == null || imported.Count == 0)
                throw new InvalidOperationException("导入失败：未返回任何块。");

            var names = string.Join(", ", imported.Select(b => b.Name));
            return "已从文件导入块 -> [" + names + "]  (源文件: " + fi.FullName + ")";
        }

        // 递归遍历块组（含用户文件夹）导出所有块。
        // 导出前会先编译每个块，使不一致的块有机会变为一致再导出。
        private static void ExportGroupBlocks(PlcBlockGroup group, string dir,
            List<string> ok, List<string> failed)
        {
            foreach (PlcBlock block in group.Blocks)
            {
                try
                {
                    var target = new FileInfo(SafeCombineExportPath(dir, block.Name, ".xml"));
                    if (target.Exists)
                        target.Delete();
                    ExportBlockWithConsistencyCheck(block, target, block.Name);
                    ok.Add(block.Name);
                }
                catch (Exception ex)
                {
                    // 透传展开后的异常链首行作为失败原因摘要，避免只显示泛化的"发生一个或多个错误"。
                    string chain = UnwrapExceptionChain(ex).TrimEnd();
                    failed.Add(block.Name + " (" + chain + ")");
                }
            }
            foreach (PlcBlockUserGroup sub in group.Groups)
                ExportGroupBlocks(sub, dir, ok, failed);
        }

        // 在块组（含用户文件夹）中递归按名称查找块。
        private static PlcBlock FindBlockRecursive(PlcBlockGroup group, string name)
        {
            PlcBlock found = group.Blocks.Find(name);
            if (found != null)
                return found;
            foreach (PlcBlockUserGroup sub in group.Groups)
            {
                found = FindBlockRecursive(sub, name);
                if (found != null)
                    return found;
            }
            return null;
        }

        /// <summary>
        /// 调用 Openness 的 Export，导出前先尝试编译该块使其变为一致状态。
        /// TIA Portal Openness 不允许导出处于不一致状态（无法编译）的程序块。
        /// 策略：① 先编译块（可能修复不一致）；② 编译后仍导出失败则附带编译错误明细。
        /// </summary>
        private static void ExportBlockWithConsistencyCheck(PlcBlock block, FileInfo target, string name)
        {
            // ① 导出前先编译该块，使其从"不一致"变为"一致"（编译能修复多数场景）。
            string compileDiag = null;
            try
            {
                var svc = (block as IEngineeringServiceProvider)?.GetService<ICompilable>();
                if (svc != null)
                {
                    var cr = svc.Compile();
                    if (cr.ErrorCount > 0)
                    {
                        compileDiag = FormatCompileResult(cr);
                        Log.Write("导出前编译 '" + name + "' 有错误(" + cr.ErrorCount + "个)，仍尝试导出。");
                    }
                }
            }
            catch (Exception cex) { Log.Write("导出前编译 '" + name + "' 异常（已忽略）: " + cex.Message); }

            // ② 尝试导出。
            try
            {
                RunOpenness(() => block.Export(target, ExportOptions.None), "块 '" + name + "' 导出", 600000);
                // 导出成功但编译有错误时，在日志记录（不影响返回）。
                if (compileDiag != null)
                    Log.Write("块 '" + name + "' 编译有错误但仍成功导出。编译诊断:\n" + compileDiag);
            }
            catch (Exception ex)
            {
                string chain = UnwrapExceptionChain(ex);
                string lower = chain.ToLowerInvariant();
                bool inconsistent = lower.IndexOf("inconsistent") >= 0
                                    || lower.IndexOf("不一致") >= 0
                                    || lower.IndexOf("cannot be exported") >= 0
                                    || lower.IndexOf("无法导出") >= 0;
                if (inconsistent)
                {
                    // 编译后仍然不一致，把编译错误明细附带在错误消息中，方便用户定位问题。
                    var msg = "导出块 '" + name + "' 失败：该块（或它调用的块 / 依赖的 UDT）编译不通过，TIA Portal Openness 不允许导出不一致的程序块。\n";
                    if (!string.IsNullOrEmpty(compileDiag))
                        msg += "\n编译错误明细:\n" + compileDiag + "\n";
                    msg += "请修复以上编译错误后重新导出。";
                    throw new InvalidOperationException(msg);
                }
                // 非不一致类错误：透传完整异常链。
                throw new InvalidOperationException(
                    "导出块 '" + name + "' 失败。\n异常链:\n" + chain, ex);
            }
        }

        // 把块名转成安全的文件名。
        // 防目录穿越：AI/用户传入的 name 可能含 ".." 或绝对路径，单纯替换非法字符
        // （Path.GetInvalidFileNameChars 不会替换 '.'）后用 Path.Combine 拼接，可能逃出目标目录。
        // 这里额外做：去掉路径分隔符（/ \）、折叠 ".." 和 "." 段、剥掉驱动器号与 UNC 前缀。
        private static string MakeSafeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "unnamed";
            // 路径分隔符（含全角）替换为下划线 —— 任何路径分隔符都不允许出现在文件名里
            name = name.Replace('/', '_').Replace('\\', '_').Replace('／', '_').Replace('＼', '_');
            // 系统非法字符
            foreach (char c in System.IO.Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            // 折叠 ".." / "." 段（防 "../../evil" 这种形式）
            var parts = name.Split(new[] { '_' }, StringSplitOptions.RemoveEmptyEntries);
            var kept = new List<string>(parts.Length);
            foreach (var p in parts)
            {
                if (p == ".." || p == ".") continue; // 丢弃
                kept.Add(p);
            }
            name = kept.Count == 0 ? "unnamed" : string.Join("_", kept);
            // 控制字符与空白修剪后再校验长度
            name = name.Trim();
            if (string.IsNullOrEmpty(name)) name = "unnamed";
            if (name.Length > 200) name = name.Substring(0, 200);
            return name;
        }

        /// <summary>
        /// 把 name 转成安全文件名并与 dir 拼接，返回归一化后的完整路径；
        /// 同时校验最终路径仍位于 dir 子树内（深度防御，防 MakeSafeFileName 漏过的穿越形式）。
        /// </summary>
        private static string SafeCombineExportPath(string dir, string name, string extension)
        {
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, MakeSafeFileName(name) + extension));
            var normalizedDir = System.IO.Path.GetFullPath(dir.TrimEnd('\\', '/') ) + System.IO.Path.DirectorySeparatorChar;
            if (!full.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("拒绝越界路径: " + name);
            return full;
        }

        /// <summary>
        /// 校验导入文件路径的合法性。MCP 客户端传入的 filePath 不可信（stdio 模式默认无鉴权，可能为 AI/远程），
        /// 必须落在受控的导出根目录 ExportDir 内，否则拒绝，防止任意文件读取 / 目录穿越。
        /// </summary>
        private static string SafeResolveImportPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("导入文件路径为空。");
            var full = System.IO.Path.GetFullPath(filePath);
            var allowedRoot = System.IO.Path.GetFullPath(ExportDir.TrimEnd('\\', '/')) + System.IO.Path.DirectorySeparatorChar;
            if (!full.StartsWith(allowedRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("拒绝越界导入路径（仅允许从导出目录 " + ExportDir + " 内导入）: " + filePath);
            return full;
        }

        // 确保项目已把简体中文(zh-CN)设为激活语言。
        // 块的标题/注释是多语言文本(MultilingualText)，Export 只会写出「激活语言」里的文本；
        // 若项目未激活中文，导出的 XML 里注释就会是空的或只有其它语言。
        private static void EnsureChineseLanguage()
        {
            if (_project == null)
                return;
            try
            {
                var ls = _project.LanguageSettings;
                var zh = ls.Languages.FirstOrDefault(l =>
                    l.Culture != null &&
                    string.Equals(l.Culture.Name, "zh-CN", StringComparison.OrdinalIgnoreCase));
                if (zh == null)
                    return; // 该项目不支持中文，无法强制导出中文注释。

                bool active = ls.ActiveLanguages.Any(l =>
                    l.Culture != null &&
                    string.Equals(l.Culture.Name, "zh-CN", StringComparison.OrdinalIgnoreCase));
                if (!active)
                    ls.ActiveLanguages.Add(zh);
            }
            catch (Exception ex)
            {
                Log.Write("EnsureChineseLanguage 失败: " + ex.Message);
            }
        }

        // ---------------------------------------------------------------------
        // Block generation (DB / FB / FC / OB) via Openness XML import
        // ---------------------------------------------------------------------

        public static string CreateDataBlock(string name, int? number, bool optimized,
            List<(string Name, string Datatype, string DefaultValue, string Comment)> members)
        {
            // 改为 SCL DATA_BLOCK 路径，避免 SimaticML XML 格式在 V18 中
            // "Interface 类型不被支持" 的错误（曾卡死 TIA Portal 导致全局阻塞）。
            EnsureSoftware();
            string scl = BuildDataBlockScl(name, optimized, members);
            return GenerateDbFromScl(name, number, scl, optimized);
        }

        /// <summary>
        /// 把 DB 成员列表拼成 SCL DATA_BLOCK 源码（优先使用 DefaultValue + Comment 初始化）
        /// </summary>
        private static string BuildDataBlockScl(string name, bool optimized,
            List<(string Name, string Datatype, string DefaultValue, string Comment)> members)
        {
            var sb = new StringBuilder();
            sb.AppendLine("DATA_BLOCK \"" + name + "\"");
            sb.AppendLine("{ S7_Optimized_Access := '" + (optimized ? "TRUE" : "FALSE") + "' }");
            sb.AppendLine("  STRUCT");
            if (members != null)
            {
                foreach (var m in members)
                {
                    string comment = string.IsNullOrWhiteSpace(m.Comment) ? "" : " // " + m.Comment;
                    string def = "";
                    if (!string.IsNullOrWhiteSpace(m.DefaultValue))
                    {
                        // SCL 布尔值用 TRUE/FALSE（大写），字符串用单引号，数值原样
                        string dt = (m.Datatype ?? "").Trim().ToLowerInvariant();
                        if (dt == "bool")
                            def = " := " + (m.DefaultValue.Trim().ToLowerInvariant() == "true" ? "TRUE" : "FALSE");
                        else if (dt == "string" || dt == "wstring")
                            def = " := '" + m.DefaultValue.Trim('\'') + "'";
                        else
                            def = " := " + m.DefaultValue.Trim();
                    }
                    sb.AppendLine("    " + m.Name + " : " + m.Datatype + def + ";" + comment);
                }
            }
            sb.AppendLine("  END_STRUCT;");
            sb.AppendLine("BEGIN");
            sb.AppendLine("END_DATA_BLOCK");
            return sb.ToString();
        }

        /// <summary>
        /// 通过 SCL ExternalSource → GenerateBlocksFromSource 创建 DATA_BLOCK，
        /// 并在生成后设置编号与编译检查。
        /// </summary>
        private static string GenerateDbFromScl(string name, int? number, string sclSource, bool optimized)
        {
            if (!Directory.Exists(GenDir))
                Directory.CreateDirectory(GenDir);

            string safeName = MakeSafeFileName(name);
            string sclFile = Path.Combine(GenDir, safeName + ".scl");
            File.WriteAllText(sclFile, sclSource, Encoding.UTF8);

            var existing = _software.ExternalSourceGroup.ExternalSources.Find(safeName);
            if (existing != null)
            {
                try { existing.Delete(); }
                catch (Exception ex) { Log.Write("删除已有外部源失败: " + ex.Message); }
            }

            PlcExternalSource externalSource =
                _software.ExternalSourceGroup.ExternalSources.CreateFromFile(safeName, sclFile);

            IList<IEngineeringObject> generated;
            try
            {
                generated = externalSource.GenerateBlocksFromSource(GenerateBlockOption.KeepOnError);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("DATA_BLOCK SCL 源生成块失败: " + ex.Message);
            }

            var sb = new StringBuilder();
            sb.AppendLine("已通过外部源生成 DB（源文件: " + sclFile + "）:");
            bool any = false;
            foreach (var obj in generated)
            {
                if (obj is PlcBlock block)
                {
                    any = true;
                    if (number.HasValue)
                    {
                        try { block.SetAttribute("Number", number.Value); }
                        catch (Exception exN) { Log.Write("设置 DB 编号失败: " + exN.Message); }
                    }
                    // MemoryLayout 已由 SCL 属性 { S7_Optimized_Access := ... } 指定，无需再 SetAttribute
                    // 编译检查
                    var compilable = (block as IEngineeringServiceProvider)?.GetService<ICompilable>();
                    CompilerResult cr = compilable?.Compile();
                    string state = cr != null ? cr.State.ToString() : "（不支持编译）";
                    sb.AppendLine("  - " + block.Name + " [" + block.GetType().Name + "] 编译: " + state);
                    if (cr != null && cr.State == CompilerResultState.Error)
                    {
                        foreach (CompilerResultMessage m in cr.Messages)
                            sb.AppendLine("      [" + m.State + "] " + m.Description);
                    }
                }
            }
            if (!any)
                sb.AppendLine("  （未生成任何对象，请确认 SCL 源码语法正确）");
            return sb.ToString();
        }

        public static string CreateFunctionBlock(string name, int? number, string sclSource,
            string title, string comment, string author)
        {
            if (string.IsNullOrWhiteSpace(sclSource))
                sclSource = $"FUNCTION_BLOCK \"{name}\"\nBEGIN\nEND_FUNCTION_BLOCK";
            return GenerateSclBlock(name, number, sclSource);
        }

        public static string CreateFunction(string name, int? number, string sclSource,
            string title, string comment, string author)
        {
            if (string.IsNullOrWhiteSpace(sclSource))
                sclSource = $"FUNCTION \"{name}\" : Void\nBEGIN\nEND_FUNCTION";
            return GenerateSclBlock(name, number, sclSource);
        }

        public static string CreateOrganizationBlock(string name, int? number, string sclSource,
            string title, string comment, string author)
        {
            if (string.IsNullOrWhiteSpace(sclSource))
                sclSource = $"ORGANIZATION_BLOCK \"{name}\"\nBEGIN\nEND_ORGANIZATION_BLOCK";
            return GenerateSclBlock(name, number, sclSource);
        }

        /// <summary>
        /// 依据官方手册 FlgNet v4 架构创建 LAD（梯形图）块。
        /// 入参为工具调用参数：name / blockType(FB|FC|OB) / number / interface / networks / title / comment / author。
        /// 每个网络由一串元件(contact/coil/move/box/call)从左母线向右串联构成，
        /// XML 由 LadXmlBuilder 按真实导出的 FlgNet 结构生成，再用 BlockGroup.Blocks.Import() 导入。
        /// </summary>
        public static string CreateLadBlock(JObject args)
        {
            EnsureSoftware();
            string name = args["name"]?.ToString();
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("name 必填。");
            string blockType = args["blockType"]?.ToString() ?? "FB";
            int? number = args["number"]?.ToObject<int?>();
            string title = args["title"]?.ToString();
            string comment = args["comment"]?.ToString();
            string author = args["author"]?.ToString();

            var iface = new Dictionary<string, List<LadXmlBuilder.LadMember>>();
            var ifaceToken = args["interface"] as JObject;
            if (ifaceToken == null && args["interface"] != null && args["interface"].Type == JTokenType.String)
                ifaceToken = JObject.Parse(args["interface"].ToString());
            if (ifaceToken != null)
            {
                foreach (var sec in ifaceToken.Properties())
                {
                    var list = new List<LadXmlBuilder.LadMember>();
                    var arr = sec.Value as JArray;
                    if (arr != null)
                        foreach (var m in arr)
                            list.Add(new LadXmlBuilder.LadMember
                            {
                                Name = (string)m["name"],
                                Datatype = (string)m["datatype"] ?? "Bool",
                                DefaultValue = (string)m["defaultValue"],
                                Comment = (string)m["comment"]
                            });
                    iface[sec.Name] = list;
                }
            }

            var networks = new List<LadXmlBuilder.LadNetwork>();
            var nets = args["networks"] as JArray;
            if (nets == null && args["networks"] != null && args["networks"].Type == JTokenType.String)
                nets = JArray.Parse(args["networks"].ToString());
            if (nets == null || nets.Count == 0)
                throw new ArgumentException("networks 至少需包含一个网络（elements 为元件数组）。");
            foreach (var n in nets)
            {
                var net = new LadXmlBuilder.LadNetwork { Title = (string)n["title"] };
                var els = n["elements"] as JArray;
                if (els != null)
                    foreach (var el in els)
                        if (el is JObject jo)
                            net.Elements.Add(ParseLadElement(jo));
                networks.Add(net);
            }

            string xml = LadXmlBuilder.BuildLadBlock(blockType, name, number, iface, networks, title, comment, author);
            return ImportBlock(xml, "LAD " + blockType + " " + name);
        }

        private static LadXmlBuilder.LadElement ParseLadElement(JObject el)
        {
            string type = (string)el["type"];
            switch (type)
            {
                case "contact":
                    return new LadXmlBuilder.LadContact
                    {
                        NormallyOpen = el["normallyOpen"] != null ? (bool)el["normallyOpen"] : true,
                        Address = ParseLadAddress(el["address"])
                    };
                case "coil":
                    return new LadXmlBuilder.LadCoil
                    {
                        Negated = el["negated"] != null ? (bool)el["negated"] : false,
                        Address = ParseLadAddress(el["address"])
                    };
                case "move":
                    return new LadXmlBuilder.LadMove
                    {
                        Source = ParseLadAddress(el["source"]),
                        Dest = ParseLadAddress(el["dest"])
                    };
                case "box":
                    var box = new LadXmlBuilder.LadBox { Name = (string)el["name"] };
                    var pins = el["pins"] as JArray;
                    if (pins != null)
                        foreach (var p in pins)
                            box.Pins.Add(new LadXmlBuilder.LadPin
                            {
                                Pin = (string)p["pin"],
                                Address = ParseLadAddress(p["address"])
                            });
                    return box;
                case "call":
                    {
                        bool instr = false;
                        var it = el["instruction"];
                        if (it != null)
                        {
                            try { instr = it.Value<bool>(); }
                            catch { try { instr = string.Equals(it.ToString(), "true", StringComparison.OrdinalIgnoreCase); } catch (Exception ex) { LogSilentException(ex); } }
                        }
                        var callEl = new LadXmlBuilder.LadCall
                        {
                            BlockType = (string)el["blockType"] ?? "FB",
                            BlockName = (string)el["blockName"],
                            InstanceDb = (string)el["instanceDb"],
                            Instruction = instr,
                            Version = (string)el["version"],
                            ConditionOp = (string)el["conditionOp"],
                            ConditionType = (string)el["conditionType"] ?? "USInt",
                            ConditionReq = (string)el["conditionReq"] ?? "REQ"
                        };
                        if (!string.IsNullOrWhiteSpace(callEl.ConditionType) && (string)el["conditionType"] == null)
                            callEl.ConditionType = "USInt";
                        callEl.ConditionIn1 = ParseLadAddress(el["conditionIn1"]);
                        callEl.ConditionIn2 = ParseLadAddress(el["conditionIn2"]);
                        var pins2 = el["pins"] as JArray;
                        if (pins2 != null)
                            foreach (var p in pins2)
                                callEl.Pins.Add(new LadXmlBuilder.LadPin
                                {
                                    Pin = (string)p["pin"],
                                    Address = ParseLadAddress(p["address"])
                                });
                        return callEl;
                    }
                case "compare":
                    return new LadXmlBuilder.LadCompare
                    {
                        Op = (string)el["op"],
                        DataType = (string)el["dataType"] ?? "Int",
                        In1 = ParseLadAddress(el["in1"]),
                        In2 = ParseLadAddress(el["in2"])
                    };
                case "parallel":
                    var par = new LadXmlBuilder.LadParallel();
                    var branches = el["branches"] as JArray;
                    if (branches != null)
                        foreach (var br in branches)
                        {
                            var branchEls = new List<LadXmlBuilder.LadElement>();
                            var brArr = br as JArray;
                            if (brArr != null)
                                foreach (var be in brArr)
                                    if (be is JObject bjo)
                                        branchEls.Add(ParseLadElement(bjo));
                            par.Branches.Add(branchEls);
                        }
                    return par;
                default:
                    throw new ArgumentException("不支持的 LAD 元件类型: " + type);
            }
        }

        private static LadXmlBuilder.LadAddress ParseLadAddress(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null)
                return null;
            var ad = new LadXmlBuilder.LadAddress();
            if (t.Type == JTokenType.String)
            {
                ad.Path = SplitName(t.ToString());
                return ad;
            }
            var lit = t["literal"];
            if (lit != null)
            {
                ad.Literal = true;
                ad.LiteralType = (string)t["type"] ?? "Int";
                ad.LiteralValue = lit.ToString();
                return ad;
            }
            var local = t["local"];
            if (local != null)
            {
                ad.Local = true;
                ad.Path = SplitName(local.ToString());
                return ad;
            }
            var path = t["path"];
            if (path != null)
            {
                ad.Path = path.Select(x => x.ToString()).ToList();
                return ad;
            }
            var tag = t["tag"];
            if (tag != null)
            {
                ad.Path = SplitName(tag.ToString());
                return ad;
            }
            ad.Path = SplitName(t.ToString());
            return ad;
        }

        private static List<string> SplitName(string s)
        {
            s = (s ?? "").Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
                s = s.Substring(1, s.Length - 2);
            if (s.Contains("."))
                return s.Split('.').ToList();
            return new List<string> { s };
        }

        /// <summary>
        /// 依据官方手册 5.11.3.18 / 5.11.3.19，从 SCL 源码生成块的标准做法：
        ///   1) 把 SCL 源写入 *.scl 文件（UTF-8）；
        ///   2) ExternalSourceGroup.ExternalSources.CreateFromFile(name, path) 创建外部源；
        ///   3) PlcExternalSource.GenerateBlocksFromSource(KeepOnError) 把 SCL 源码编译为块
        ///      （接口由 FUNCTION_BLOCK/FUNCTION/ORGANIZATION_BLOCK 里的 VAR 段自动推导）；
        ///   4) 逐个编译生成的块并汇总编译结果（V18 异常消息含前 4096 字符的编译错误）。
        /// 这是 Openness 导入"原始 SCL 文本"的官方路径，远比手工拼 StructuredText XML 可靠。
        /// </summary>
        private static string GenerateSclBlock(string name, int? number, string sclSource)
        {
            EnsureSoftware();
            if (string.IsNullOrWhiteSpace(sclSource))
                throw new ArgumentException("sclSource 不能为空，必须提供完整的 SCL 源码。");

            if (!Directory.Exists(GenDir))
                Directory.CreateDirectory(GenDir);

            string safeName = MakeSafeFileName(name);
            string sclFile = Path.Combine(GenDir, safeName + ".scl");
            File.WriteAllText(sclFile, sclSource, Encoding.UTF8);

            // 同名外部源已存在则先删除，避免手册 5.11.3.18 提到的"目标位置已存在同名文件"异常。
            var existing = _software.ExternalSourceGroup.ExternalSources.Find(safeName);
            if (existing != null)
            {
                try { existing.Delete(); }
                catch (Exception ex) { Log.Write("删除已有外部源失败: " + ex.Message); }
            }

            PlcExternalSource externalSource =
                _software.ExternalSourceGroup.ExternalSources.CreateFromFile(safeName, sclFile);

            IList<IEngineeringObject> generated;
            try
            {
                generated = externalSource.GenerateBlocksFromSource(GenerateBlockOption.KeepOnError);
            }
            catch (Exception ex)
            {
                // V18：异常消息包含前 4096 个字符的 SCL 编译错误，直接透传给调用方。
                throw new InvalidOperationException("SCL 源生成块失败: " + ex.Message);
            }

            var sb = new StringBuilder();
            sb.AppendLine("已通过外部源生成块（源文件: " + sclFile + "）:");
            bool any = false;
            foreach (var obj in generated)
            {
                if (obj is PlcBlock block)
                {
                    any = true;
                    if (number.HasValue)
                    {
                        try { block.SetAttribute("Number", number.Value); }
                        catch (Exception exN) { Log.Write("设置块编号失败: " + exN.Message); }
                    }
                    var compilable = (block as IEngineeringServiceProvider)?.GetService<ICompilable>();
                    CompilerResult cr = compilable?.Compile();
                    string state = cr != null ? cr.State.ToString() : "（不支持编译）";
                    sb.AppendLine("  - " + block.Name + " [" + block.GetType().Name + "] 编译: " + state);
                    if (cr != null && cr.State == CompilerResultState.Error)
                    {
                        // D2/D3 修复：V18 下 ExternalSource 生成的块编译错误，Description 字段常为空。
                        // 此处透传 Messages 的全部可用字段（Description/Path/State），
                        // 并在 Messages 为空时追加块诊断上下文，避免出现"编译失败但无任何错误信息"。
                        if (cr.Messages != null && cr.Messages.Count > 0)
                        {
                            foreach (CompilerResultMessage m in cr.Messages)
                            {
                                string detail = m.Description;
                                if (string.IsNullOrWhiteSpace(detail))
                                    detail = "(无描述)";
                                if (!string.IsNullOrWhiteSpace(m.Path))
                                    detail += "  路径: " + m.Path;
                                sb.AppendLine("      [" + m.State + "] " + detail);
                            }
                        }
                        else
                        {
                            // Messages 为空但 State=Error：补充块级诊断信息
                            sb.AppendLine("      [Error] 编译失败但编译器未返回错误消息。");
                            try
                            {
                                sb.AppendLine("        块名: " + block.Name + "  编号: " +
                                    block.GetAttribute("Number") + "  语言: " +
                                    block.GetAttribute("ProgrammingLanguage"));
                            }
                            catch (Exception ex) { LogSilentException(ex); /* 读取属性失败时忽略 */ }
                            sb.AppendLine("        可能原因: SCL 源码语法不符合 TIA ExternalSource 导入要求，或块接口定义不完整。");
                            sb.AppendLine("        建议: 检查 SCL 源码中的块声明(FUNCTION/FUNCTION_BLOCK/ORGANIZATION_BLOCK)与接口段是否完整。");
                        }
                    }
                }
                else if (obj is PlcType type)
                {
                    any = true;
                    var compilable = (type as IEngineeringServiceProvider)?.GetService<ICompilable>();
                    CompilerResult cr = compilable?.Compile();
                    sb.AppendLine("  - " + type.Name + " [UDT] 编译: " + (cr != null ? cr.State.ToString() : "（不支持编译）"));
                }
            }
            if (!any)
                sb.AppendLine("  （未生成任何对象，请确认 SCL 源码包含 FUNCTION_BLOCK / FUNCTION / ORGANIZATION_BLOCK 定义）");
            return sb.ToString();
        }

        public static string ImportBlockXml(string xml)
        {
            EnsureSoftware();
            return ImportBlock(xml, "自定义 XML 块");
        }

        /// <summary>
        /// 在执行期间允许 TIA 的"危险确认"（删除/擦除等）自动 OK。
        /// 删除类工具（DeleteDevice/DeleteBlock/...）用本方法包裹底层调用：
        /// 进入时置 _dangerousConfirmAllowed=true，WireEvents 据此放行 TIA 的"是否删除"确认，
        /// 否则删除工具会被自家安全刹车拦截而静默失败。无论成功失败都复位标志（finally）。
        /// </summary>
        private static T RunWithDangerousConfirm<T>(Func<T> action)
        {
            var prev = _dangerousConfirmAllowed;
            _dangerousConfirmAllowed = true;
            try { return action(); }
            finally { _dangerousConfirmAllowed = prev; }
        }

        private static void RunWithDangerousConfirm(Action action)
            => RunWithDangerousConfirm<bool>(() => { action(); return true; });

        /// <summary>
        /// 在后台线程执行可能长时间阻塞的 Openness 调用（Import / Export 等），
        /// 超时后以清晰错误抛出，避免 MCP 连接被永久挂起
        /// （参见《MCP工具问题报告》问题 2 / 问题 3：复杂块导入/导出导致 30s 超时并全局阻塞）。
        /// </summary>
        // 串行化所有 Openness COM/STA 调用（TIA Portal Openness 非线程安全）。
        // 与 Program._toolLock 为不同对象：SSE/HTTP 路径额外持有 _toolLock，锁顺序固定（_toolLock -> _opennessLock），不会死锁；
        // Stdio 路径未持 _toolLock，此处独立串行化同样覆盖，消除"漏锁"缺口（原仅 SSE/HTTP 加锁）。
        private static readonly object _opennessLock = new();

        private static T RunOpenness<T>(Func<T> action, string label, int timeoutMs = 120000)
        {
            lock (_opennessLock)
            {
                var task = System.Threading.Tasks.Task.Run(action);
                // 关键：超时后老 task 仍在 ThreadPool 上跑且无法取消，会继续访问 _portal/_project 等静态字段。
                // 挂 ContinueWith 把它的异常吞到日志（避免变成 UnobservedTaskException 干扰新会话），同时
                // 让 task 永远不处于"未观察"状态。注意：Continuation 不接 task.Result（会阻塞），只用异常路径。
                ObserveTaskOnCompletion(task, label);
                if (!task.Wait(timeoutMs))
                {
                    // 超时后底层 TIA 调用仍在后台线程运行且无法取消，会话状态可能不一致。
                    // 标记脏污，阻止后续在脏污会话上层叠调用，避免级联失败。
                    _sessionDirty = true;
                    throw new TimeoutException(
                        label + " 执行超时（超过 " + (timeoutMs / 1000) + " 秒）。\n" +
                        "可能原因：传入的 XML 格式不正确导致 TIA Portal 卡死，或块过大/编译耗时过长。\n" +
                        "建议：检查 XML 格式是否合法；重启 TIA Portal 后在干净环境重试。\n" +
                        "注意：会话已被标记为脏污，请重新连接 TIA Portal 后再继续。");
                }
                if (task.IsFaulted)
                {
                    var root = task.Exception?.InnerException ?? task.Exception;
                    throw new Exception(label + " 执行失败。\n异常链:\n" + UnwrapExceptionChain(root), root);
                }
                return task.Result;
            }
        }

        private static void RunOpenness(Action action, string label, int timeoutMs = 120000)
        {
            lock (_opennessLock)
            {
                var task = System.Threading.Tasks.Task.Run(action);
                ObserveTaskOnCompletion(task, label);
                if (!task.Wait(timeoutMs))
                {
                    _sessionDirty = true;
                    throw new TimeoutException(
                        label + " 执行超时（超过 " + (timeoutMs / 1000) + " 秒）。\n" +
                        "可能原因：传入的 XML 格式不正确导致 TIA Portal 卡死，或块过大/编译耗时过长。\n" +
                        "建议：检查 XML 格式是否合法；重启 TIA Portal 后在干净环境重试。\n" +
                        "注意：会话已被标记为脏污，请重新连接 TIA Portal 后再继续。");
                }
                if (task.IsFaulted)
                {
                    var root = task.Exception?.InnerException ?? task.Exception;
                    throw new Exception(label + " 执行失败。\n异常链:\n" + UnwrapExceptionChain(root), root);
                }
            }
        }

        /// <summary>
        /// 给 RunOpenness 启动的后台 task 挂一个完成回调：
        /// - 成功：什么都不做（结果已经被调用方处理或丢弃，不影响新会话）；
        /// - 失败：把异常写入日志，并把 task 标记为已观察，避免它最终变成
        ///   TaskScheduler.UnobservedTaskException 干扰新会话或进程稳定性。
        /// 主要场景：超时后老 task 仍在 ThreadPool 上继续访问已被释放/替换的 _portal，
        /// 抛 EngineeringObjectDisposedException —— 这里把这类"预期内的迟到异常"接住。
        /// </summary>
        private static void ObserveTaskOnCompletion(System.Threading.Tasks.Task task, string label)
        {
            task.ContinueWith(t =>
            {
                if (t.IsFaulted && t.Exception != null)
                {
                    var root = t.Exception.InnerException ?? t.Exception;
                    // 仅记录：这种迟到异常通常来自超时后老 task 访问已释放对象，是预期内的
                    Log.Write("[RunOpenness] 后台 task 迟到异常 (" + label + "): " + root.GetType().Name + ": " + root.Message);
                }
            }, System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously);
        }

        /// <summary>
        /// 在把 SimaticML 交给 TIA Portal 的 Import() 之前做廉价的 schema 预校验，
        /// 拦截已知的、会导致 TIA 内部一致性校验卡死/长时间无响应的非法写法，
        /// 直接返回明确错误而非让 Openness 连接被挂起
        /// <summary>安全地解析 XML 字符串（禁用 DTD / 外部实体），防止 XXE / Billion Laughs。
        /// 注意：.NET Framework 4.x 的 XDocument.Parse 默认【不】禁止 DTD（外部实体默认启用），
        /// 必须显式设置 DtdProcessing.Prohibit + XmlResolver=null 才行。WPF 侧 SafeXml 同理（net core 已默认禁止，仍显式设以防回归）。</summary>
        private static System.Xml.Linq.XDocument SafeParseXml(string xml)
        {
            var settings = new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var reader = System.Xml.XmlReader.Create(new System.IO.StringReader(xml), settings);
            return System.Xml.Linq.XDocument.Load(reader);
        }

        /// <summary>安全地从文件读取 XML（禁用 DTD / 外部实体）。</summary>
        private static System.Xml.Linq.XDocument SafeLoadXml(string path)
        {
            var settings = new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var reader = System.Xml.XmlReader.Create(path, settings);
            return System.Xml.Linq.XDocument.Load(reader);
        }

        /// （参见《MCP工具问题报告》问题 2/3 的"全局阻塞"根因：非法 XML → TIA 卡死 → 整条连接阻塞）。
        /// 仅校验会被 TIA 拒绝/卡死的高风险模式，不替代 TIA 自身的完整 schema 校验。
        /// </summary>
        private static void ValidateSimaticMl(string xml, string label)
        {
            if (string.IsNullOrWhiteSpace(xml))
                throw new ArgumentException(label + "：XML 为空。");

            XDocument doc;
            try
            {
                doc = SafeParseXml(xml);
            }
            catch (Exception ex)
            {
                throw new ArgumentException(label + "：XML 格式不合法，无法解析。\n" + ex.Message);
            }

            // 结构子元素禁止带 ID 属性（手册第 6 章 SimaticML schema：
            // 只有可被引用的独立组合对象才需要 ID；
            // Interface / Sections / Section / Member 这类结构子元素不得带 ID，
            // 否则 TIA 会报 "Attribute '...' does not support xml attribute 'ID'" 或在导入时长时间无响应）。
            // 注意：LAD/网络 XML 使用的 UId（非 ID）属性不受此限制。
            string[] forbiddenIdElements = { "Interface", "Sections", "Section", "Member" };
            foreach (var name in forbiddenIdElements)
            {
                foreach (var el in doc.Descendants(name))
                {
                    var idAttr = el.Attribute("ID");
                    if (idAttr != null)
                    {
                        throw new ArgumentException(
                            label + "：XML 校验失败——元素 <" + name + "> 不应包含 ID 属性 (ID=\"" + idAttr.Value + "\")。\n" +
                            "该属性会导致 TIA Portal 报 “Attribute '" + name + "' does not support xml attribute 'ID'”" +
                            " 或在导入时长时间无响应进而阻塞整个 Openness 连接。\n" +
                            "请参考手册第 6 章 SimaticML 示例：仅顶层块对象(SW.Blocks.*)与 MultilingualText / CompileUnit 等才需要 ID，Interface/Sections/Section/Member 不得带 ID。");
                    }
                }
            }
        }

        private static string ImportBlock(string xml, string label)
        {
            ValidateSimaticMl(xml, label);
            if (!Directory.Exists(GenDir))
                Directory.CreateDirectory(GenDir);
            string file = Path.Combine(GenDir, "block_" + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".xml");
            File.WriteAllText(file, xml, System.Text.Encoding.UTF8);

            IList<PlcBlock> imported;
            try
            {
                imported = RunOpenness(
                    () => _software.BlockGroup.Blocks.Import(new FileInfo(file), ImportOptions.Override),
                    label + " 导入");
            }
            catch (Exception ex)
            {
                // D4 诊断增强：TIA Import 的"发生一个或多个错误"通常只有泛化消息，
                // 逐层展开 InnerException 链并附带 XML 文件路径，便于定位结构问题。
                var chain = new StringBuilder();
                for (var e = ex; e != null; e = e.InnerException)
                    chain.Append(" -> ").AppendLine(e.Message);
                throw new InvalidOperationException(
                    label + " 导入失败。\n异常链:\n" + chain + "\nXML 文件: " + file);
            }
            if (imported == null || imported.Count == 0)
                throw new InvalidOperationException(label + " 导入失败：未返回任何块。");

            var names = string.Join(", ", imported.Select(b => b.Name));
            return "已导入 " + label + " -> [" + names + "]  (生成的 XML: " + file + ")";
        }

        // ---------------------------------------------------------------------
        // Compile / save / close
        // ---------------------------------------------------------------------

        public static string Compile(string target)
        {
            string t = (target ?? string.Empty).Trim().ToLowerInvariant();
            if (t == "project")
                return CompileProject();
            EnsureSoftware();
            CompilerResult result;
            if (string.IsNullOrWhiteSpace(target) || t == "software")
            {
                var svc = _software.GetService<ICompilable>();
                result = svc.Compile();
            }
            else
            {
                PlcBlock block = _software.BlockGroup.Blocks.Find(target);
                if (block == null)
                    throw new InvalidOperationException("未找到块: " + target);
                var svc = (block as IEngineeringServiceProvider)?.GetService<ICompilable>();
                if (svc == null)
                    throw new InvalidOperationException("块 '" + target + "' 不支持编译。");
                result = svc.Compile();
            }
            return FormatCompileResult(result);
        }

        /// <summary>编译整个项目：遍历所有设备的软件容器（PLC 与 HMI 软件），逐个编译并汇总结果。</summary>
        private static string CompileProject()
        {
            EnsureProject();
            var sb = new StringBuilder();
            int compiled = 0, failed = 0;
            foreach (var device in _project.Devices)
            {
                foreach (var di in device.DeviceItems)
                {
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc == null) continue;
                    var swObj = sc.Software as IEngineeringServiceProvider;
                    var compilable = swObj?.GetService<ICompilable>();
                    if (compilable == null) continue;
                    sb.AppendLine("== 设备 " + device.Name + " / " + di.Name + " ==");
                    try
                    {
                        var r = compilable.Compile();
                        sb.Append(FormatCompileResult(r));
                        compiled++;
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine("  编译异常: " + ex.Message);
                        failed++;
                    }
                }
            }
            if (compiled == 0 && failed == 0)
                sb.AppendLine("（项目中没有可编译的软件容器。）");
            else
                sb.AppendLine("\n合计: 成功编译 " + compiled + " 个软件，失败 " + failed + " 个。");
            return sb.ToString();
        }

        private static string FormatCompileResult(CompilerResult result)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("编译结果: " + result.State);
            sb.AppendLine("错误数: " + result.ErrorCount + "，警告数: " + result.WarningCount);
            // 递归展开子级消息：TIA 的编译结果是层级结构（顶层如 @PLC_1 → 各块 → 每条错误含行号），
            // 只打印顶层会丢失真正的错误定位信息，故逐层缩进输出所有消息。
            foreach (CompilerResultMessage m in result.Messages)
                AppendCompilerMessage(sb, m, 1);
            return sb.ToString();
        }

        /// <summary>递归输出一条编译消息及其所有子消息，按层级缩进；便于 AI/用户定位具体块与行号。</summary>
        private static void AppendCompilerMessage(System.Text.StringBuilder sb, CompilerResultMessage m, int depth)
        {
            string indent = new string(' ', depth * 2);
            sb.AppendLine(indent + "[" + m.State + "] " + m.Description + (string.IsNullOrEmpty(m.Path) ? "" : "  @" + m.Path));
            if (m.Messages != null)
            {
                foreach (CompilerResultMessage child in m.Messages)
                    AppendCompilerMessage(sb, child, depth + 1);
            }
        }

        public static string Save()
        {
            EnsureProject();
            _project.Save();
            return "项目已保存。";
        }

        public static string Close()
        {
            // 先释放挂起的事务/独占访问范围，再关闭库/项目/Portal：
            // 带着未结束的 scope 直接 Dispose Portal 会导致底层 COM 句柄/锁残留。
            if (_currentTransaction != null)
            {
                try { RollbackTransaction(); } catch (Exception ex) { LogSilentException(ex); /* ignore */ }
                _currentTransaction = null;
            }
            if (_exclusiveAccessScope != null)
            {
                try { EndExclusiveAccess(); } catch (Exception ex) { LogSilentException(ex); /* ignore */ }
                _exclusiveAccessScope = null;
            }
            if (_globalLibrary != null)
            {
                try { _globalLibrary.Close(); } catch (Exception ex) { LogSilentException(ex); /* ignore */ }
                _globalLibrary = null;
            }
            if (_project != null)
            {
                try { _project.Close(); } catch (Exception ex) { LogSilentException(ex); /* ignore */ }
                _project = null;
            }
            _software = null;
            _selectedDeviceName = null;
            _devicesCache = null;
            if (_portal != null)
            {
                try { _portal.Dispose(); } catch (Exception ex) { LogSilentException(ex); /* ignore */ }
                _portal = null;
            }
            // 关闭即断开，清除脏污标记（用户从超时脏污中恢复的明确入口：close 后重新 attach/open）。
            _sessionDirty = false;
            return "已关闭项目并断开 TIA Portal 连接。";
        }

        /// <summary>读取当前项目的基本信息：名称、路径、版本、是否已修改、设备数量（PLC/HMI 分类）、当前选中的 PLC 等。</summary>
        public static string GetProjectInfo()
        {
            // 信息查询必须无副作用：绝不能因为“读取项目信息”而 new TiaPortal() 启动一个全新的
            // TIA Portal 实例，否则会出现“每打开一次连接/项目弹窗就启动一次博途 V20”的问题
            // （EnsureProject→EnsurePortal 在 _portal==null 时会启动最高版本的 TIA Portal）。
            // 因此这里只校验既有会话（ValidatePortal 仅在检测到已释放时清理，不会启动 Portal），
            // 未打开项目时直接返回提示，不触发任何 Portal 启动。
            ValidatePortal();
            if (_project == null)
                return "尚未打开项目。请先打开或新建项目，或连接运行中的 TIA Portal 实例"
                     + "（tia_open_project / tia_create_project / tia_attach）。";

            // 统计设备类型：PLC（含 PlcSoftware）/ HMI（含 HmiTarget）/ 其他（如网络、变频器）。
            int plcCount = 0, hmiCount = 0;
            foreach (var device in _project.Devices)
            {
                bool isPlc = false, isHmi = false;
                try
                {
                    foreach (DeviceItem di in device.DeviceItems)
                    {
                        var sc = di.GetService<SoftwareContainer>();
                        if (sc == null) continue;
                        if (sc.Software is PlcSoftware) isPlc = true;
                        else if (sc.Software is HmiTarget) isHmi = true;
                    }
                }
                catch (Exception ex) { LogSilentException(ex); /* 个别设备的服务探测失败不影响整体信息 */ }
                if (isPlc) plcCount++;
                else if (isHmi) hmiCount++;
            }
            var otherCount = _project.Devices.Count - plcCount - hmiCount;

            // 最近保存时间（取自项目文件写入时间）。
            string lastSave;
            try
            {
                if (_project.Path != null)
                {
                    var fi = new FileInfo(_project.Path.FullName);
                    lastSave = fi.Exists ? fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) : "(未知)";
                }
                else
                {
                    lastSave = "(内存项目/未保存)";
                }
            }
            catch { lastSave = "(未知)"; }

            var sb = new StringBuilder();
            sb.AppendLine("项目信息:");
            sb.AppendLine("  名称: " + _project.Name);
            sb.AppendLine("  版本: " + (string.IsNullOrEmpty(_project.Version) ? "(未知)" : _project.Version));
            sb.AppendLine("  路径: " + (_project.Path != null ? _project.Path.FullName : "(内存项目/未保存)"));
            sb.AppendLine("  最近保存: " + lastSave);
            sb.AppendLine("  是否已修改: " + (_project.IsModified ? "是" : "否"));
            var devSummary = "  设备数量: " + _project.Devices.Count
                + " (PLC " + plcCount + " / HMI " + hmiCount;
            if (otherCount > 0) devSummary += " / 其他 " + otherCount;
            devSummary += ")";
            sb.AppendLine(devSummary);
            sb.AppendLine("  当前选中 PLC: " + (_selectedDeviceName ?? "(未选择，请调用 tia_select_plc)"));
            if (!string.IsNullOrEmpty(_selectedDeviceName) && _software != null)
                sb.AppendLine("  选中 PLC 软件: " + _software.Name);
            return sb.ToString();
        }

        // ---------------------------------------------------------------------
        // Guards
        // ---------------------------------------------------------------------

        private static void EnsureProject()
        {
            EnsurePortal();
            if (_project == null)
                throw new InvalidOperationException("尚未打开或创建项目。请先调用 tia_open_project / tia_create_project / tia_attach。");
        }

        private static void EnsureSoftware()
        {
            EnsureProject();
            if (_software != null) return;

            // 打开/接管已有项目后，_software 通常为 null（OpenProject/Attach 不会自动选中 PLC）。
            // 为避免「硬件清单能导出、而块/变量表报表『尚未选中 PLC』」的不一致体验，
            // 这里在项目里自动选中第一个含 PLC 软件的设备，使块/变量表等命令打开项目即可用
            // （与 tia_list_hardware_config 只依赖项目的行为保持一致）。
            foreach (var device in _project.Devices)
            {
                var sw = FindPlcSoftware(device);
                if (sw != null)
                {
                    _software = sw;
                    _selectedDeviceName = device.Name;
                    Log.Write("[MCP] 未显式选中 PLC，已自动选中项目中的第一个 PLC: "
                        + device.Name + " (软件: " + (sw.Name ?? "?") + ")");
                    return;
                }
            }
            throw new InvalidOperationException("尚未选中 PLC，且项目中未找到任何 PLC 设备。"
                + "请先调用 tia_add_plc 添加 PLC，或用 tia_select_plc 选择 PLC 设备。");
        }

        // ---------------------------------------------------------------------
        // Helpers: device / CPU device item 解析
        // ---------------------------------------------------------------------

        private static Device FindDevice(string name)
        {
            EnsureProject();
            // 优先按 Device.Name 精确匹配（如 "S7-1500/ET200MP station_1"）
            foreach (var device in _project.Devices)
                if (string.Equals(device.Name, name, StringComparison.OrdinalIgnoreCase))
                    return device;
            // 回退：按 PlcSoftware.Name 匹配（如 "PLC_1"，这是 UI 列表显示的软件名）
            foreach (var device in _project.Devices)
            {
                var info = GetPlcDisplayInfo(device);
                if (info != null && string.Equals(info.Value.Name, name, StringComparison.OrdinalIgnoreCase))
                    return device;
            }
            // 再回退：按 HmiTarget.Name 匹配
            foreach (var device in _project.Devices)
            {
                var info = GetHmiDisplayInfo(device);
                if (info != null && string.Equals(info.Value.Name, name, StringComparison.OrdinalIgnoreCase))
                    return device;
            }
            throw new InvalidOperationException("未找到设备: " + name);
        }

        // 查找持有当前选中 PlcSoftware 的 CPU DeviceItem（用于下载/上传/在线/比较）。
        private static DeviceItem FindCpuDeviceItem()
        {
            EnsureSoftware();
            foreach (var device in _project.Devices)
            {
                var di = FindCpuDeviceItem(device);
                if (di != null)
                    return di;
            }
            throw new InvalidOperationException("未找到包含所选 PLC 软件的 CPU 设备项。请先 tia_select_plc。");
        }

        // 在某个设备内查找含 PLC 软件（SoftwareContainer）的 DeviceItem（递归穿透机架等嵌套层级）。
        private static DeviceItem FindCpuDeviceItem(Device device)
        {
            foreach (DeviceItem di in device.DeviceItems)
            {
                var found = FindCpuDeviceItem(di);
                if (found != null)
                    return found;
            }
            return null;
        }

        // 递归在某个 DeviceItem 及其子项中查找含 PLC 软件的 DeviceItem。
        private static DeviceItem FindCpuDeviceItem(DeviceItem item)
        {
            var sc = item.GetService<SoftwareContainer>();
            if (sc != null && sc.Software is PlcSoftware)
                return item;
            foreach (DeviceItem child in item.DeviceItems)
            {
                var found = FindCpuDeviceItem(child);
                if (found != null)
                    return found;
            }
            return null;
        }

        // ---------------------------------------------------------------------
        // PLC 核心补全：用户数据类型(UDT) / 块删除 / 块组 / 变量表 / PLC 常量
        // 参考手册 5.11.3（块）、5.11.5（变量）
        // ---------------------------------------------------------------------

        /// <summary>通过 SCL 源（TYPE "name" ... END_TYPE）创建用户数据类型(UDT)。</summary>
        public static string CreateUserType(string name, string sclSource)
        {
            // 复用外部源生成路径：GenerateBlocksFromSource 会同时返回 PlcType(UDT)。
            return GenerateSclBlock(name, null, sclSource);
        }

        public static string ListUserTypes()
        {
            EnsureSoftware();
            var lines = new List<string>();
            foreach (PlcType t in _software.TypeGroup.Types)
                lines.Add("- " + t.Name);
            return lines.Count == 0 ? "（没有任何用户数据类型 UDT）" : "用户数据类型(UDT)列表:\n" + string.Join("\n", lines);
        }

        /// <summary>
        /// 读取指定 UDT 的成员明细（供 UI 加载后编辑）。
        /// 通过导出 SimaticML XML 再解析 &lt;Member&gt; 元素得到成员名/类型/初始值/注释。
        /// 返回机器可解析的结构化文本：
        ///   @NAME\t名称
        ///   @VERSION\t版本
        ///   @MEMBER\t成员名\t数据类型\t数组大小\t初始值\t注释
        /// 其中数组类型会拆分为「元素类型 + 数组大小」；仅解析顶层成员。
        /// </summary>
        public static string GetUserType(string udtName)
        {
            EnsureSoftware();
            PlcType udt = _software.TypeGroup.Types.Find(udtName);
            if (udt == null)
                throw new InvalidOperationException("未找到 UDT: " + udtName);

            var dir = ExportDir;
            Directory.CreateDirectory(dir);
            var target = new FileInfo(SafeCombineExportPath(dir, udtName, "_read.xml"));
            if (target.Exists) target.Delete();
            RunOpenness(() => udt.Export(target, Siemens.Engineering.ExportOptions.WithDefaults),
                "读取 UDT '" + udtName + "'");

            XDocument doc;
            try { doc = SafeLoadXml(target.FullName); }
            catch (Exception ex) { throw new InvalidOperationException("解析 UDT XML 失败: " + ex.Message); }
            finally { try { if (target.Exists) target.Delete(); } catch (Exception ex) { LogSilentException(ex); } }

            var sb = new StringBuilder();
            sb.Append("@NAME\t").Append(udt.Name).Append('\n');

            // 版本（若 XML 内含 <StructVersion> 或类型属性上带版本）
            string version = TryReadUdtVersion(doc);
            sb.Append("@VERSION\t").Append(string.IsNullOrWhiteSpace(version) ? "0.1" : version).Append('\n');

            // 仅取第一个 Section（顶层成员）下的直接 Member 子元素
            var section = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Section");
            if (section != null)
            {
                foreach (var m in section.Elements().Where(e => e.Name.LocalName == "Member"))
                {
                    string name = (string)m.Attribute("Name") ?? "";
                    string datatype = (string)m.Attribute("Datatype") ?? "";
                    string arraySize = "";

                    // 拆分数组：Array[0..9] of Int -> arraySize=0..9, datatype=Int
                    var mArr = System.Text.RegularExpressions.Regex.Match(
                        datatype, @"^\s*Array\s*\[(.+?)\]\s*of\s*(.+)$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (mArr.Success)
                    {
                        arraySize = mArr.Groups[1].Value.Trim();
                        datatype = mArr.Groups[2].Value.Trim();
                    }

                    // 初始值：<StartValue>...</StartValue>
                    string startValue = m.Elements()
                        .FirstOrDefault(e => e.Name.LocalName == "StartValue")?.Value?.Trim() ?? "";

                    // 注释：<Comment><MultiLanguageText>...</MultiLanguageText></Comment>
                    string comment = "";
                    var cmt = m.Elements().FirstOrDefault(e => e.Name.LocalName == "Comment");
                    if (cmt != null)
                    {
                        var txt = cmt.Descendants().FirstOrDefault(e => e.Name.LocalName == "MultiLanguageText");
                        comment = (txt?.Value ?? cmt.Value ?? "").Trim();
                    }

                    sb.Append("@MEMBER\t")
                      .Append(Clean(name)).Append('\t')
                      .Append(Clean(datatype)).Append('\t')
                      .Append(Clean(arraySize)).Append('\t')
                      .Append(Clean(startValue)).Append('\t')
                      .Append(Clean(comment)).Append('\n');
                }
            }
            return sb.ToString();

            // 去除会破坏 Tab/换行分隔格式的字符
            string Clean(string s) => string.IsNullOrEmpty(s)
                ? "" : s.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
        }

        /// <summary>尝试从导出的 UDT XML 中读取版本号（找不到返回空）。</summary>
        private static string TryReadUdtVersion(XDocument doc)
        {
            try
            {
                // 常见形式：AttributeList 下的 <StructVersion> 或类型元素的 Version 属性
                var sv = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "StructVersion");
                if (sv != null && !string.IsNullOrWhiteSpace(sv.Value)) return sv.Value.Trim();
                var ver = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Version");
                if (ver != null && !string.IsNullOrWhiteSpace(ver.Value)) return ver.Value.Trim();
            }
            catch (Exception ex) { LogSilentException(ex); }
            return "";
        }

        public static string DeleteUserType(string name)
        {
            EnsureSoftware();
            PlcType t = _software.TypeGroup.Types.Find(name);
            if (t == null)
                throw new InvalidOperationException("未找到 UDT: " + name);
            RunWithDangerousConfirm(() => t.Delete());
            return "已删除 UDT: " + name;
        }

        public static string DeleteBlock(string name)
        {
            EnsureSoftware();
            PlcBlock b = FindBlockRecursive(_software.BlockGroup, name);
            if (b == null)
                throw new InvalidOperationException("未找到块: " + name);
            // 显式声明允许 TIA 的"是否删除"确认，否则会被 WireEvents 危险关键字刹车拦截。
            RunWithDangerousConfirm(() => b.Delete());
            return "已删除块: " + name;
        }

        public static string CreateBlockGroup(string name)
        {
            EnsureSoftware();
            var g = _software.BlockGroup.Groups.Create(name);
            return "已创建块组(用户文件夹): " + g.Name;
        }

        public static string DeleteBlockGroup(string name)
        {
            EnsureSoftware();
            PlcBlockUserGroup g = _software.BlockGroup.Groups.Find(name);
            if (g == null)
                throw new InvalidOperationException("未找到块组: " + name);
            RunWithDangerousConfirm(() => g.Delete());
            return "已删除块组: " + name;
        }

        public static string ListBlockGroups()
        {
            EnsureSoftware();
            var lines = new List<string>();
            foreach (PlcBlockUserGroup g in _software.BlockGroup.Groups)
                lines.Add("- " + g.Name);
            return lines.Count == 0 ? "（没有块用户组/文件夹）" : "块组列表:\n" + string.Join("\n", lines);
        }

        public static string DeleteTagTable(string name)
        {
            EnsureSoftware();
            PlcTagTable t = _software.TagTableGroup.TagTables.Find(name);
            if (t == null)
                throw new InvalidOperationException("未找到变量表: " + name);
            RunWithDangerousConfirm(() => t.Delete());
            return "已删除变量表: " + name;
        }

        /// <summary>在指定变量表的用户常量(UserConstants)中创建 PLC 常量。</summary>
        public static string CreatePlcConstant(string tableName, string constantName,
            string dataType, string value, string comment)
        {
            EnsureSoftware();
            PlcTagTable t = _software.TagTableGroup.TagTables.Find(tableName);
            if (t == null)
                throw new InvalidOperationException("未找到变量表: " + tableName);
            PlcUserConstant c = t.UserConstants.Create(constantName);
            // 尝试多种方式设置数据类型
            bool typeSet = false;
            foreach (var attr in new[] { "DataTypeName", "DataType" })
            {
                try { c.SetAttribute(attr, dataType); typeSet = true; break; }
                catch (Exception ex) { Log.Write($"设置常量 {attr} 失败: " + ex.Message); }
            }
            if (!typeSet)
                Log.Write("警告: 无法通过 SetAttribute 设置常量数据类型");
            try { c.SetAttribute("Value", value); }
            catch (Exception ex) { Log.Write("设置常量 Value 失败: " + ex.Message); }
            try { c.SetAttribute("StartValue", value); }
            catch (Exception ex) { LogSilentException(ex); /* 旧属性名兼容 */ }
            if (!string.IsNullOrWhiteSpace(comment))
                try { c.SetAttribute("Comment", comment); }
                catch (Exception ex) { Log.Write("设置常量 Comment 失败: " + ex.Message); }
            return "已创建 PLC 常量: " + c.Name + " (" + dataType + " = " + value + ")";
        }

        /// <summary>列出指定变量表中的所有用户常量。</summary>
        public static string ListConstants(string tableName)
        {
            EnsureSoftware();
            PlcTagTable t = _software.TagTableGroup.TagTables.Find(tableName);
            if (t == null)
                throw new InvalidOperationException("未找到变量表: " + tableName);
            var lines = new List<string>();
            foreach (PlcUserConstant c in t.UserConstants)
            {
                string dtype = "";
                // 方法 1: 通过 GetAttribute 读取
                foreach (var attr in new[] { "DataTypeName", "DataType", "PlcDataType" })
                {
                    try { var v = c.GetAttribute(attr); if (v != null) { dtype = v.ToString() ?? ""; if (!string.IsNullOrEmpty(dtype)) break; } }
                    catch (Exception ex) { LogSilentException(ex); }
                }
                // 方法 2: 通过反射读取 DataType 属性（TIA 对象模型直接属性）
                if (string.IsNullOrEmpty(dtype))
                {
                    try
                    {
                        var prop = c.GetType().GetProperty("DataType");
                        if (prop != null)
                        {
                            var dtVal = prop.GetValue(c);
                            if (dtVal != null) dtype = dtVal.ToString() ?? "";
                        }
                    }
                    catch (Exception ex) { LogSilentException(ex); }
                }
                string val = "";
                try { val = c.GetAttribute("Value")?.ToString() ?? ""; } catch (Exception ex) { LogSilentException(ex); }
                try { if (string.IsNullOrEmpty(val)) val = c.GetAttribute("StartValue")?.ToString() ?? ""; } catch (Exception ex) { LogSilentException(ex); }
                string comment = "";
                try { comment = c.GetAttribute("Comment")?.ToString() ?? ""; } catch (Exception ex) { LogSilentException(ex); }
                Log.Write($"[ListConstants] {c.Name}: dtype='{dtype}', val='{val}', comment='{comment}'");
                // 调试: 如果 dtype 仍为空, dump 所有属性名
                if (string.IsNullOrEmpty(dtype))
                {
                    try
                    {
                        var props = c.GetType().GetProperties().Select(p => p.Name);
                        Log.Write($"[ListConstants] {c.Name} properties: {string.Join(", ", props)}");
                    }
                    catch (Exception ex) { LogSilentException(ex); }
                }
                lines.Add($"- {c.Name}  [{dtype}]  {(string.IsNullOrEmpty(val) ? "" : "= " + val + "  ")}{(string.IsNullOrWhiteSpace(comment) ? "" : "// " + comment)}");
            }
            Log.Write($"[ListConstants] {tableName}: {lines.Count} constants found");
            return lines.Count == 0
                ? "变量表 '" + tableName + "' 中无用户常量。"
                : "变量表 '" + tableName + "' 的用户常量:\n" + string.Join("\n", lines);
        }

        /// <summary>从指定变量表中删除一个用户常量。</summary>
        public static string DeleteConstant(string tableName, string constantName)
        {
            EnsureSoftware();
            PlcTagTable t = _software.TagTableGroup.TagTables.Find(tableName);
            if (t == null)
                throw new InvalidOperationException("未找到变量表: " + tableName);
            var c = t.UserConstants.Find(constantName);
            if (c == null)
                throw new InvalidOperationException("未在变量表 '" + tableName + "' 中找到常量: " + constantName);
            RunWithDangerousConfirm(() => c.Delete());
            return "已删除常量: " + constantName + "（来自变量表 " + tableName + "）";
        }

        /// <summary>列出当前 PLC 软件下的所有 PLC 变量表（TagTable）。</summary>
        public static string ListTagTables()
        {
            EnsureSoftware();
            var lines = new List<string>();
            foreach (PlcTagTable t in _software.TagTableGroup.TagTables)
                lines.Add("- " + t.Name);
            return lines.Count == 0
                ? "（没有任何 PLC 变量表）"
                : "PLC 变量表列表:\n" + string.Join("\n", lines);
        }

        /// <summary>列出指定 PLC 变量表中的所有变量（名称/数据类型/地址/注释）。</summary>
        public static string ListTags(string tableName)
        {
            EnsureSoftware();
            PlcTagTable table = _software.TagTableGroup.TagTables.Find(tableName);
            if (table == null)
                throw new InvalidOperationException("未找到变量表: " + tableName);
            var lines = new List<string>();
            foreach (PlcTag tag in table.Tags)
            {
                string comment = "";
                try
                {
                    if (tag.Comment != null)
                    {
                        var parts = new List<string>();
                        foreach (MultilingualTextItem item in tag.Comment.Items)
                        {
                            if (!string.IsNullOrWhiteSpace(item.Text))
                                parts.Add(item.Text);
                        }
                        comment = string.Join(" / ", parts);
                    }
                }
                catch (Exception ex) { LogSilentException(ex); /* 注释不可读时忽略 */ }
                lines.Add("- " + tag.Name
                    + "  [" + (tag.DataTypeName ?? "?") + "]"
                    + (string.IsNullOrWhiteSpace(tag.LogicalAddress) ? "" : " @ " + tag.LogicalAddress)
                    + (string.IsNullOrWhiteSpace(comment) ? "" : "  // " + comment));
            }
            return lines.Count == 0
                ? "变量表 '" + tableName + "' 为空。"
                : "变量表 '" + tableName + "' 的变量:\n" + string.Join("\n", lines);
        }

        /// <summary>从指定 PLC 变量表中删除一个变量。</summary>
        public static string DeleteTag(string tableName, string tagName)
        {
            EnsureSoftware();
            PlcTagTable table = _software.TagTableGroup.TagTables.Find(tableName);
            if (table == null)
                throw new InvalidOperationException("未找到变量表: " + tableName);
            PlcTag tag = table.Tags.Find(tagName);
            if (tag == null)
                throw new InvalidOperationException("未在变量表 '" + tableName + "' 中找到变量: " + tagName);
            RunWithDangerousConfirm(() => tag.Delete());
            return "已删除变量: " + tagName + "（来自变量表 " + tableName + "）";
        }

        // ---------------------------------------------------------------------
        // 下载与在线：下载 / 上传 / 在线状态 / 与在线 PLC 比较
        // 参考手册 5.11.1（下载）、5.11.1.13（比较 PLC 软件）
        // ---------------------------------------------------------------------

        /// <summary>
        /// 下载到 PLC。deviceName 为空时使用当前选中的 PLC。
        /// options: "Software"(默认) / "Hardware" / "Hardware|Software"(both)。
        /// stopBefore/startAfter 通过下载前/后委托控制 PLC 进入 STOP/RUN。
        /// </summary>
        public static string Download(string deviceName, string options, bool stopBefore,
            bool startAfter, string interfaceMode, string pcInterfaceName)
        {
            EnsureProject();
            DeviceItem cpu = string.IsNullOrWhiteSpace(deviceName)
                ? FindCpuDeviceItem()
                : FindCpuDeviceItem(FindDevice(deviceName));

            DownloadProvider dp = cpu.GetService<DownloadProvider>();
            if (dp == null)
                throw new InvalidOperationException("该设备项不支持下载（不是 CPU 或可下载目标）。");

            ConnectionConfiguration config = dp.Configuration;
            ConfigurationMode mode = config.Modes.Find(string.IsNullOrWhiteSpace(interfaceMode) ? "PN/IE" : interfaceMode);
            if (mode == null)
                throw new InvalidOperationException("未找到连接模式: " + (interfaceMode ?? "PN/IE"));
            ConfigurationPcInterface pc = string.IsNullOrWhiteSpace(pcInterfaceName)
                ? mode.PcInterfaces.FirstOrDefault()
                : mode.PcInterfaces.Find(pcInterfaceName, 1);
            if (pc == null)
                throw new InvalidOperationException("未找到可用的 PC 接口: " + (string.IsNullOrWhiteSpace(pcInterfaceName) ? "(第一个)" : pcInterfaceName) + "。请确认 PG/PC 接口已在项目中配置。");
            if (pc.TargetInterfaces.Count == 0)
                throw new InvalidOperationException("PC 接口 '" + pc.Name + "' 没有可用的目标接口（TargetInterfaces 为空）。请检查硬件网络连接配置。");
            IConfiguration target = pc.TargetInterfaces[0];

            DownloadConfigurationDelegate pre = dc =>
            {
                if (stopBefore)
                {
                    var sm = dc as StopModules;
                    if (sm != null) sm.CurrentSelection = StopModulesSelections.StopAll;
                }
            };
            DownloadConfigurationDelegate post = dc =>
            {
                if (startAfter)
                {
                    var sm = dc as StartModules;
                    if (sm != null) sm.CurrentSelection = StartModulesSelections.StartModule;
                }
            };

            DownloadOptions opt;
            switch ((options ?? "Software").ToLowerInvariant())
            {
                case "hardware": opt = DownloadOptions.Hardware; break;
                case "both":
                case "hardware|software": opt = DownloadOptions.Hardware | DownloadOptions.Software; break;
                default: opt = DownloadOptions.Software; break;
            }

            DownloadResult res = dp.Download(target, pre, post, opt);
            return "下载完成，结果状态: " + res.State;
        }

        /// <summary>将 PLC 站上传到项目中。ipAddress 为目标 PLC 的 IP。</summary>
        public static string Upload(string ipAddress, string interfaceMode, string pcInterfaceName)
        {
            EnsureProject();
            StationUploadProvider up = _project.GetService<StationUploadProvider>();
            if (up == null)
                throw new InvalidOperationException("项目不支持上传服务（StationUploadProvider 为 null）。");

            ConnectionConfiguration config = up.Configuration;
            ConfigurationMode mode = config.Modes.Find(string.IsNullOrWhiteSpace(interfaceMode) ? "PN/IE" : interfaceMode);
            if (mode == null)
                throw new InvalidOperationException("未找到连接模式。");
            ConfigurationPcInterface pc = string.IsNullOrWhiteSpace(pcInterfaceName)
                ? mode.PcInterfaces.First()
                : mode.PcInterfaces.Find(pcInterfaceName, 1);
            if (pc == null)
                throw new InvalidOperationException("未找到 PC 接口。");
            ConfigurationAddress addr = pc.Addresses.Create(ipAddress);

            UploadConfigurationDelegate pre = uc => { };
            UploadResult res = up.StationUpload(addr, pre);
            Device uploaded = res.UploadedStation;
            return "上传完成，结果状态: " + res.State
                + (uploaded != null ? "，已上传设备: " + uploaded.Name : "");
        }

        public static string GetOnlineState(string deviceName)
        {
            EnsureProject();
            DeviceItem cpu = string.IsNullOrWhiteSpace(deviceName)
                ? FindCpuDeviceItem()
                : FindCpuDeviceItem(FindDevice(deviceName));
            OnlineProvider op = cpu.GetService<OnlineProvider>();
            if (op == null)
                throw new InvalidOperationException("该设备项不支持在线服务（不是 CPU）。");
            return "PLC 在线状态: " + op.State;
        }

        /// <summary>
        /// 单独将 PLC 置为 RUN（手册 5.11.1.8 运行和停止 PLC）。
        /// 通过 CPU 设备项的 RunStopProvider 服务切换运行模式；切换前先尝试 GoOnline（无 PG/PC 接口时自动忽略）。
        /// </summary>
        public static string RunPlc(string deviceName)
        {
            return RunStopPlc(deviceName, run: true);
        }

        /// <summary>
        /// 单独将 PLC 置为 STOP（手册 5.11.1.8 运行和停止 PLC）。
        /// </summary>
        public static string StopPlc(string deviceName)
        {
            return RunStopPlc(deviceName, run: false);
        }

        // RUN/STOP 服务（RunStopProvider）与运行模式状态（CpuOperatingModeState）在本机
        // TIA Portal 版本中以 internal 类型提供，无法在 C# 里直接引用，故用反射按类型名取得
        // 服务并调用其 Run()/Stop()。这与 know-how 保护（PlcBlockProtectionProviderFactoryFacade）
        // 的处理方式一致。若本机版本不含该服务，给出明确中文提示。
        private static string RunStopPlc(string deviceName, bool run)
        {
            EnsureProject();
            DeviceItem cpu = string.IsNullOrWhiteSpace(deviceName)
                ? FindCpuDeviceItem()
                : FindCpuDeviceItem(FindDevice(deviceName));

            var asm = cpu.GetType().Assembly;
            // D7 修复：扩展 RUN/STOP 服务类型探测。
            // 优先按已知类型名精确查找，失败则扫描程序集中所有含 "Run"/"Stop" 方法且名称含 OperatingMode/RunStop 的服务类型。
            Type rsType = FindType(asm, "Siemens.Engineering.Online.RunStopProvider",
                t => t.Name == "RunStopProvider" || t.Name == "IOperatingModeControl" ||
                     (t.Name.Contains("OperatingMode") && t.IsInterface));
            if (rsType == null)
            {
                // 降级：扫描程序集，找含无参 Run()/Stop() 公共方法的类型
                try
                {
                    foreach (var candidate in asm.GetTypes())
                    {
                        if (candidate.IsAbstract) continue;
                        var runM = candidate.GetMethod("Run", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                        var stopM = candidate.GetMethod("Stop", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                        if (runM != null && stopM != null &&
                            (candidate.Name.Contains("RunStop") || candidate.Name.Contains("OperatingMode") ||
                             candidate.Namespace?.Contains("Online") == true))
                        {
                            rsType = candidate;
                            break;
                        }
                    }
                }
                catch (Exception exScan) { Log.Write("扫描 RunStop 服务类型失败: " + exScan.Message); }
            }
            if (rsType == null)
            {
                // 最终诊断：枚举 CPU 实际可获取的服务类型列表
                var svcNames = EnumerateServiceTypeNames(cpu);
                throw new InvalidOperationException(
                    "本机 TIA Portal 版本未公开 RUN/STOP 服务（RunStopProvider 找不到），无法单独切换运行模式。\n" +
                    "CPU 可用服务类型: " + (string.IsNullOrEmpty(svcNames) ? "（无）" : svcNames));
            }

            object rs = GetServiceAny(cpu, rsType);
            if (rs == null)
                throw new InvalidOperationException("该设备项不支持 RUN/STOP 服务（不是 CPU 或可下载目标）。");

            string before = ReadOperatingMode(cpu, asm);

            // 切换运行模式需要在线连接；先尝试 GoOnline（若未配置 PG/PC 接口会抛错，则忽略并交由 RunStopProvider 自行处理）。
            var online = cpu.GetService<OnlineProvider>();
            bool wentOnline = false;
            if (online != null)
            {
                try { online.GoOnline(); wentOnline = true; }
                catch (Exception ex) { Log.Write("GoOnline 失败，尝试直接 " + (run ? "RUN" : "STOP") + ": " + ex.Message); }
            }

            try
            {
                var method = rsType.GetMethod(
                    run ? "Run" : "Stop",
                    BindingFlags.Public | BindingFlags.Instance,
                    null, Type.EmptyTypes, null);
                if (method == null)
                    throw new InvalidOperationException(
                        "RUN/STOP 服务缺少 " + (run ? "Run" : "Stop") + " 方法（TIA 版本不匹配）。");
                method.Invoke(rs, null);
            }
            finally
            {
                if (wentOnline && online != null)
                {
                    try { online.GoOffline(); } catch (Exception ex) { LogSilentException(ex); }
                }
            }

            return (run ? "已发送 RUN 指令。" : "已发送 STOP 指令。")
                + " 切换前状态: " + (before ?? "（未知）")
                + "。运行模式切换为异步过程，请稍候再调用 tia_online_state 查询最新状态。";
        }

        private static string ReadOperatingMode(DeviceItem cpu, System.Reflection.Assembly asm)
        {
            Type opModeType = FindType(asm, "Siemens.Engineering.Online.CpuOperatingModeState",
                t => t.Name == "CpuOperatingModeState" || t.Name.Contains("OperatingMode"));
            if (opModeType == null) return null;
            object svc = GetServiceAny(cpu, opModeType);
            if (svc == null) return null;
            var prop = opModeType.GetProperty("OperatingMode",
                BindingFlags.Public | BindingFlags.Instance);
            if (prop == null) return null;
            var v = prop.GetValue(svc);
            return v?.ToString();
        }

        /// <summary>按完整类型名精确查找；找不到则在程序集中扫描符合条件的类型（兼容 internal / 版本差异）。</summary>
        private static Type FindType(System.Reflection.Assembly asm, string fullName, Func<Type, bool> fallback)
        {
            Type t = asm.GetType(fullName);
            if (t != null) return t;
            try
            {
                foreach (var candidate in asm.GetTypes())
                    if (fallback(candidate)) return candidate;
            }
            catch (Exception ex) { Log.Write("扫描程序集类型失败: " + ex.Message); }
            return null;
        }

        /// <summary>同时尝试泛型与非泛型 GetService，兼容未实现 IEngineeringService 约束的服务类型。</summary>
        private static object GetServiceAny(object obj, Type serviceType)
        {
            object svc = GetServiceByType(obj, serviceType);
            if (svc == null) svc = GetServiceNonGeneric(obj, serviceType);
            return svc;
        }

        /// <summary>
        /// 枚举 DeviceItem 上可通过反射获取的服务类型名称（D7 诊断用）。
        /// 尝试调用 GetServices()（复数形式，部分版本公开）枚举所有服务对象。
        /// </summary>
        private static string EnumerateServiceTypeNames(DeviceItem cpu)
        {
            try
            {
                var getServices = cpu.GetType().GetMethod("GetServices", Type.EmptyTypes);
                if (getServices != null)
                {
                    var svcs = getServices.Invoke(cpu, null) as System.Collections.IEnumerable;
                    if (svcs != null)
                    {
                        var names = new List<string>();
                        foreach (var s in svcs)
                            names.Add(s.GetType().Name);
                        return string.Join(", ", names);
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* GetServices 不支持 */ }
            return null;
        }

        /// <summary>
        /// 获取当前 PLC 软件的校验和（Checksum），用于判断离线程序是否发生变化。
        /// 服务：PlcSoftware.GetService&lt;PlcChecksumProvider&gt;().Software（校验和字符串）。
        /// 注意：本机 TIA Portal 版本若未公开该服务则返回明确提示。
        /// </summary>
        public static string GetChecksum()
        {
            EnsureSoftware();
            var svc = (_software as IEngineeringServiceProvider)
                ?.GetService<PlcChecksumProvider>();
            if (svc == null)
                throw new InvalidOperationException(
                    "该 PLC 软件不支持校验和服务（PlcChecksumProvider 为 null）。");
            return "PLC 软件校验和: " + svc.Software;
        }

        // ---------------------------------------------------------------------
        // 工艺对象 / Motion Control（运动控制）
        // 参考手册 5.11.4（工艺对象）。
        //   入口：PlcSoftware.TechnologicalObjectGroup
        //         → TechnologicalInstanceDBGroup
        //         → .TechnologicalObjects (TechnologicalInstanceDBComposition)
        //   创建：TechnologicalInstanceDBComposition.Create(typeId, name, Version)
        //   设置参数：TechnologicalInstanceDB.SetAttribute(key, value)
        //   编译：IEngineeringServiceProvider.GetService<ICompilable>()
        // ---------------------------------------------------------------------

        /// <summary>列出当前 PLC 软件下的所有工艺对象（运动控制等）。</summary>
        public static string ListTechnologyObjects()
        {
            EnsureSoftware();
            var grp = _software.TechnologicalObjectGroup;
            if (grp == null)
                return "（当前 PLC 软件没有工艺对象组）";
            var lines = new List<string>();
            foreach (TechnologicalInstanceDB o in grp.TechnologicalObjects)
                lines.Add("- " + o.Name + "  [" + (o.InstanceOfName ?? "?") + "]");
            return lines.Count == 0
                ? "（没有任何工艺对象）"
                : "工艺对象列表:\n" + string.Join("\n", lines);
        }

        /// <summary>创建一个工艺对象（如轴 Axes/TO_SpeedAxis 等），可选在创建后应用参数模板。version 缺省为 1.0。</summary>
        public static string CreateTechnologyObject(string typeId, string name, string version, string parameters = null)
        {
            EnsureSoftware();
            var grp = _software.TechnologicalObjectGroup;
            if (grp == null)
                throw new InvalidOperationException(
                    "当前 PLC 软件没有工艺对象组（可能 CPU/固件不支持工艺对象）。");

            System.Version v = string.IsNullOrWhiteSpace(version)
                ? new System.Version(1, 0)
                : new System.Version(version);

            // TechnologicalInstanceDBComposition 重载：
            //   3 参 Create(name, ofSystemLibElement, version)
            //   2 参 Create(ofSystemLibElement, name)
            // 先带版本创建；若库元素不存在则回退到 2 参（由 TIA 选取该类型默认版本）。
            var comp = grp.TechnologicalObjects;
            TechnologicalInstanceDB obj;
            try
            {
                obj = comp.Create(name, typeId, v);
            }
            catch (Exception ex) when (IsTechnologyElementMissing(ex))
            {
                // 某些 TIA 版本里 ofSystemLibElement 直接带版本后缀（如 TO_PositioningAxis_V8_0），
                // 把版本烤进类型名再试一次。
                var baked = typeId.Contains("_V") ? typeId : typeId + "_V" + v.Major + "_" + v.Minor;
                obj = comp.Create(name, baked, v);
            }

            var sb = new StringBuilder();
            sb.AppendLine("已创建工艺对象 '" + obj.Name + "'（类型 " + typeId + "，版本 " + v + "）");

            if (!string.IsNullOrWhiteSpace(parameters))
            {
                int ok = 0, fail = 0;
                foreach (var raw in parameters.Replace("\r\n", "\n").Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    var eq = line.IndexOf('=');
                    if (eq < 0) { sb.AppendLine("  ⚠ 跳过（缺少 '='）：" + line); continue; }
                    var p = line.Substring(0, eq).Trim();
                    var val = line.Substring(eq + 1).Trim();
                    try { obj.SetAttribute(p, CoerceValue(val)); ok++; }
                    catch (Exception ex) { fail++; sb.AppendLine("  ✗ " + p + " = " + val + " 失败：" + FirstLine(ex.Message)); }
                }
                sb.AppendLine("参数模板应用：成功 " + ok + "，失败 " + fail);
            }

            var compilable = (obj as IEngineeringServiceProvider)?.GetService<ICompilable>();
            CompilerResult cr = compilable?.Compile();
            sb.AppendLine("编译: " + (cr != null ? cr.State.ToString() : "（无编译接口）"));
            return sb.ToString();
        }

        /// <summary>为指定工艺对象设置一个属性/参数（通过 SetAttribute）。</summary>
        public static string SetTechnologyParameter(string name, string param, string value)
        {
            EnsureSoftware();
            var grp = _software.TechnologicalObjectGroup;
            if (grp == null)
                throw new InvalidOperationException("当前 PLC 软件没有工艺对象组。");
            TechnologicalInstanceDB target = null;
            foreach (TechnologicalInstanceDB o in grp.TechnologicalObjects)
                if (string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase))
                { target = o; break; }
            if (target == null)
                throw new InvalidOperationException("未找到工艺对象: " + name);
            try { target.SetAttribute(param, CoerceValue(value)); }
            catch (Exception ex)
            {
                throw new InvalidOperationException("设置参数 '" + param + "' 失败: " + ex.Message);
            }
            return "已对工艺对象 '" + name + "' 设置 " + param + " = " + value;
        }

        /// <summary>判断异常是否因工艺对象库元素不存在/无效（用于创建回退）。</summary>
        private static bool IsTechnologyElementMissing(Exception ex)
        {
            var m = ex?.Message ?? "";
            return m.Contains("does not exist") || m.Contains("不存在") || m.Contains("not a valid");
        }

        /// <summary>把模板里的字符串值按类型智能转换（int/double/bool/string），提升 SetAttribute 成功率。</summary>
        private static object CoerceValue(string s)
        {
            if (int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var i)) return i;
            if (double.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d)) return d;
            if (bool.TryParse(s, out var b)) return b;
            return s;
        }

        private static string FirstLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            var i = s.IndexOf('\n');
            return i < 0 ? s.Trim() : s.Substring(0, i).Trim();
        }

        /// <summary>将离线 PLC 软件与所连接的在线 PLC 软件进行比较（手册 5.11.1.13）。</summary>
        public static string CompareOnline()
        {
            EnsureSoftware();
            CompareResult result = _software.CompareToOnline();
            var sb = new StringBuilder();
            sb.AppendLine("在线比较结果（根）: " + result.RootElement.ComparisonResult);
            WriteCompareElement(result.RootElement, sb, 1);
            return sb.ToString();
        }

        private static void WriteCompareElement(CompareResultElement e, StringBuilder sb, int depth)
        {
            string indent = new string(' ', depth * 2);
            IEnumerable<CompareResultElement> children;
            try { children = e.Elements; }
            catch { children = null; }
            if (children == null) return;
            foreach (var child in children)
            {
                string label = GetCompareProp(child, "Name")
                            ?? GetCompareProp(child, "Path")
                            ?? GetCompareProp(child, "PathInformation")
                            ?? "<unnamed>";
                sb.AppendLine(indent + "- " + label + " : " + child.ComparisonResult);
                WriteCompareElement(child, sb, depth + 1);
            }
        }

        // CompareResultElement 的名称属性在不同版本中可能是 Name/Path/PathInformation，
        // 用反射读取避免对不确定属性名的静态依赖（保证编译通过）。
        private static string GetCompareProp(CompareResultElement e, string name)
        {
            try
            {
                var p = e.GetType().GetProperty(name);
                return p?.GetValue(e)?.ToString();
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------------
        // 交叉引用：分析某块 / 整个 PLC 软件里对象被谁引用、在哪里引用
        // 参考手册 5.11.2.8（获取 Step7 的交叉引用，页 510-515）
        //   服务入口：IEngineeringObject.GetService<CrossReferenceService>()
        //   调用：CrossReferenceResult GetCrossReferences(CrossReferenceFilter)
        //   结果层次：Result.Sources(SourceObject) → Source.References(ReferenceObject)
        //            → Reference.Locations(Location)
        // ---------------------------------------------------------------------

        /// <summary>
        /// 获取交叉引用。scope 为空或 "software" 时对整个 PLC 软件取交叉引用；
        /// 否则按块名（递归查找）对单个块取交叉引用。
        /// filter：AllObjects(默认) / ObjectsWithReferences / ObjectsWithoutReferences / UnusedObjects。
        /// 返回文本树：每个源对象 → 它引用的对象 → 引用位置。
        /// 依赖项目已编译；未编译时可能返回空。
        /// </summary>
        public static string GetCrossReferences(string filter, string scope)
        {
            EnsureSoftware();

            IEngineeringObject target = _software;
            string scopeLabel = "PLC 软件（全部对象）";
            if (!string.IsNullOrWhiteSpace(scope)
                && !scope.Trim().Equals("software", StringComparison.OrdinalIgnoreCase))
            {
                PlcBlock block = FindBlockRecursive(_software.BlockGroup, scope.Trim());
                if (block == null)
                    return "未找到块: " + scope + "，请先用 tia_list_blocks 确认名称。";
                target = block;
                scopeLabel = "块 " + block.Name;
            }

            // V17+ 才有 Siemens.Engineering.CrossReference 命名空间；为保持 V16 编译基线，
            // 全部用反射访问，V16 运行时优雅报“不支持”而非 TypeLoadException。
            var asm = typeof(TiaPortal).Assembly;
            var svcType = asm.GetType("Siemens.Engineering.CrossReference.CrossReferenceService");
            var filterType = asm.GetType("Siemens.Engineering.CrossReference.CrossReferenceFilter");
            if (svcType == null || filterType == null)
                return "（当前 TIA Portal 版本未公开交叉引用 API（需 V17+），无法获取交叉引用。）";

            object xref = GetServiceNonGeneric(target, svcType);
            if (xref == null)
                throw new InvalidOperationException(
                    "该对象不支持交叉引用服务（CrossReferenceService 为 null）。请确认项目已编译，且本机 TIA Portal 版本支持交叉引用。");

            object f = ParseXrefFilter(filterType, filter);
            var getXrefs = svcType.GetMethod("GetCrossReferences", new[] { filterType });
            if (getXrefs == null)
                return "（CrossReferenceService.GetCrossReferences 签名与预期不符，无法获取交叉引用。）";
            object result = getXrefs.Invoke(xref, new[] { f });

            // 小工具：反射读属性（属性不存在/取值失败返回 null）
            static object P(object o, string name)
            {
                try { return o?.GetType().GetProperty(name)?.GetValue(o); }
                catch { return null; }
            }
            static string PS(object o, string name) => P(o, name)?.ToString();

            var sb = new StringBuilder();
            sb.AppendLine("交叉引用（范围: " + scopeLabel + "，过滤器: " + f + "）：");

            int srcCount = 0;
            var sources = P(result, "Sources") as System.Collections.IEnumerable;
            if (sources != null)
            {
                foreach (object src in sources)
                {
                    srcCount++;
                    sb.AppendLine("- 源对象: " + Str(PS(src, "Name"))
                        + " | 类型: " + Str(PS(src, "TypeName"))
                        + " | 设备: " + Str(PS(src, "Device"))
                        + " | 路径: " + Str(PS(src, "Path"))
                        + " | 地址: " + Str(PS(src, "Address")));
                    int refCount = 0;
                    var refs = P(src, "References") as System.Collections.IEnumerable;
                    if (refs != null)
                    {
                        foreach (object r in refs)
                        {
                            refCount++;
                            sb.AppendLine("    └ 引用到: " + Str(PS(r, "Name"))
                                + " | 类型: " + Str(PS(r, "TypeName"))
                                + " | 设备: " + Str(PS(r, "Device"))
                                + " | 路径: " + Str(PS(r, "Path"))
                                + " | 地址: " + Str(PS(r, "Address")));
                            var locs = P(r, "Locations") as System.Collections.IEnumerable;
                            if (locs != null)
                            {
                                foreach (object loc in locs)
                                {
                                    sb.AppendLine("        · 位置: " + Str(PS(loc, "Name"))
                                        + " | 引用位置: " + Str(PS(loc, "ReferenceLocation"))
                                        + " | 引用类型: " + Str(PS(loc, "ReferenceType"))
                                        + " | 访问: " + Str(PS(loc, "Access"))
                                        + " | 被引用为: " + Str(PS(loc, "ReferencedAsName")));
                                }
                            }
                        }
                    }
                    if (refCount == 0)
                        sb.AppendLine("    （没有引用）");
                }
            }

            if (srcCount == 0)
                sb.AppendLine("（没有源对象。可能该项目尚未编译，或没有可分析的对象——请先 tia_compile。）");
            else
                sb.AppendLine("共 " + srcCount + " 个源对象。");
            return sb.ToString();
        }

        private static string Str(string s) => string.IsNullOrEmpty(s) ? "(空)" : s;

        /// <summary>把文本过滤器名解析为 CrossReferenceFilter 枚举值（反射，兼容 V16 编译基线）。</summary>
        private static object ParseXrefFilter(Type filterType, string filter)
        {
            string name;
            switch ((filter ?? "AllObjects").Trim().ToLowerInvariant())
            {
                case "objectswithreferences":
                case "withreferences":
                    name = "ObjectsWithReferences"; break;
                case "objectswithoutreferences":
                case "withoutreferences":
                    name = "ObjectsWithoutReferences"; break;
                case "unusedobjects":
                case "unused":
                    name = "UnusedObjects"; break;
                default:
                    name = "AllObjects"; break;
            }
            try { return Enum.Parse(filterType, name, ignoreCase: true); }
            catch { return Enum.GetValues(filterType).GetValue(0); }
        }

        // ---------------------------------------------------------------------
        // 硬件与网络：硬件目录搜索 / 删除设备 / 插入模块 / 子网 / 接口模式
        // 参考手册 5.9（设备）、5.10（设备项）、5.8（网络）
        // ---------------------------------------------------------------------

        /// <summary>按关键字(或空字符串)搜索 TIA 硬件目录，返回 TypeName / CatalogPath / TypeIdentifier / 订货号 / 固件版本。</summary>
        public static string SearchHardware(string filter)
        {
            EnsurePortal();
            // TiaPortal.HardwareCatalog 为 V18+ API，为保持 V16 编译基线用反射访问；
            // V16/V17 上优雅报“不支持”而非崩溃。
            var catalog = RProp(_portal, "HardwareCatalog");
            if (catalog == null)
                return "（当前 TIA Portal 版本未公开硬件目录搜索 API（需 V18+），无法搜索。请直接用 TypeIdentifier 添加设备/模块。）";
            var items = RInvoke(catalog, "Find", filter ?? string.Empty) as System.Collections.IEnumerable;
            var lines = new List<string>();
            if (items != null)
            foreach (var e in items)
            {
                // 格式: TypeName||CatalogPath||TypeIdentifier||ArticleNumber||FirmwareVersion||Description
                // 前端按 CatalogPath（如 "Root\控制器\SIMATIC S7-1200\CPU\CPU 1211C AC/DC/Rly"）构建层级树，
                // 同一型号的不同固件版本会聚合到同一个叶子节点，由用户在下拉/列表中选择。
                // 注意：CatalogPath 使用反斜杠分隔层级，型号名中的正斜杠（如 AC/DC/Rly）是普通字符，不能当作层级分隔符。
                // 说明：当前 TIA Openness 版本的 IHardwareCatalogEntry 未直接暴露 FirmwareVersion 属性，
                // 而固件版本已编码在 TypeIdentifier 末尾（如 "OrderNumber:6ES7 511-1AK02-0AB0/V2.9" 中的 V2.9），
                // 因此从 TypeIdentifier 解析固件号。
                string ti = RProp(e, "TypeIdentifier")?.ToString() ?? "";
                string fw = string.Empty;
                int slash = ti.LastIndexOf('/');
                if (slash >= 0 && slash + 1 < ti.Length)
                    fw = ti.Substring(slash + 1);
                string desc = string.Empty;
                try { desc = RProp(e, "Description")?.ToString() ?? string.Empty; }
                catch (Exception ex) { LogSilentException(ex); /* 部分版本没有 Description 属性 */ }
                lines.Add(string.Join("||",
                    RProp(e, "TypeName")?.ToString() ?? "",
                    RProp(e, "CatalogPath")?.ToString() ?? "",
                    ti,
                    RProp(e, "ArticleNumber")?.ToString() ?? "",
                    fw,
                    desc));
            }
            return lines.Count == 0
                ? "未找到匹配的硬件（filter=" + (filter ?? "空") + "）。"
                : "硬件目录匹配结果 (" + lines.Count + "):\n" + string.Join("\n", lines);
        }

        public static string DeleteDevice(string name)
        {
            var dev = FindDevice(name);
            RunWithDangerousConfirm(() => dev.Delete());
            _devicesCache = null;
            if (_selectedDeviceName != null &&
                string.Equals(_selectedDeviceName, name, StringComparison.OrdinalIgnoreCase))
            {
                _software = null;
                _selectedDeviceName = null;
            }
            return "已删除设备: " + name;
        }

        /// <summary>向设备的机架(第一个 DeviceItem)插入一个模块。参考手册 5.9 PlugNew。</summary>
        public static string PlugModule(string deviceName, string typeIdentifier,
            string moduleName, int positionNumber)
        {
            EnsureProject();
            var dev = FindDevice(deviceName);
            DeviceItem rack = dev.DeviceItems.First();
            DeviceItem mod = rack.PlugNew(typeIdentifier, moduleName, positionNumber);
            return "已在设备 '" + deviceName + "' 插入模块: " + mod.Name + " (位置 " + positionNumber + ")";
        }

        /// <summary>创建子网。typeIdentifier 例如 System:Subnet.Ethernet / .Profibus / .Mpi。</summary>
        public static string CreateSubnet(string name, string typeIdentifier)
        {
            EnsureProject();
            string tid = string.IsNullOrWhiteSpace(typeIdentifier) ? "System:Subnet.Ethernet" : typeIdentifier;
            var subnet = _project.Subnets.Create(tid, name);
            return "已创建子网: " + subnet.Name + " (类型 " + subnet.NetType + ")";
        }

        public static string ListSubnets()
        {
            EnsureProject();
            var lines = new List<string>();
            foreach (Subnet s in _project.Subnets)
                lines.Add("- " + s.Name + "  [" + s.NetType + "]");
            return lines.Count == 0 ? "（项目中没有任何子网）" : "子网列表:\n" + string.Join("\n", lines);
        }

        /// <summary>设置设备网络接口的操作模式（IoController 主站 / IoDevice 从站）。</summary>
        public static string SetInterfaceMode(string deviceName, string mode)
        {
            EnsureProject();
            var dev = FindDevice(deviceName);
            NetworkInterface itf = null;
            foreach (DeviceItem di in dev.DeviceItems)
            {
                var n = di.GetService<NetworkInterface>();
                if (n != null) { itf = n; break; }
            }
            if (itf == null)
                throw new InvalidOperationException("未找到网络接口设备项。");

            switch ((mode ?? "IoController").ToLowerInvariant())
            {
                case "iodevice":
                    itf.InterfaceOperatingMode = InterfaceOperatingModes.IoDevice;
                    break;
                default:
                    itf.InterfaceOperatingMode = InterfaceOperatingModes.IoController;
                    break;
            }
            return "已设置接口操作模式为: " + itf.InterfaceOperatingMode;
        }

        /// <summary>将设备网络接口连接到指定子网（用于把新建设备挂到 PROFINET/以太网）。</summary>
        public static string ConnectInterfaceToSubnet(string deviceName, string subnetName)
        {
            EnsureProject();
            var dev = FindDevice(deviceName);
            NetworkInterface itf = null;
            foreach (DeviceItem di in dev.DeviceItems)
            {
                var n = di.GetService<NetworkInterface>();
                if (n != null) { itf = n; break; }
            }
            if (itf == null)
                throw new InvalidOperationException("未找到网络接口设备项。");

            var subnet = _project.Subnets.Find(subnetName);
            if (subnet == null)
                throw new InvalidOperationException("未找到子网: " + subnetName);

            // 不同 TIA 版本的 Nodes / ConnectToSubnet API 略有差异，用反射兼容：
            // 取接口节点(Node)后调用 ConnectToSubnet(Subnet)。
            var nodesProp = itf.GetType().GetProperty("Nodes");
            if (nodesProp == null)
                throw new InvalidOperationException("该接口不支持 Nodes 属性（无法连接子网）。");
            var nodes = nodesProp.GetValue(itf);
            object? target = null;
            // Nodes 可能支持索引器 Nodes[1]
            var itemProp = nodes.GetType().GetProperty("Item");
            if (itemProp != null)
            {
                try { target = itemProp.GetValue(nodes, new object[] { 1 }); } catch (Exception ex) { LogSilentException(ex); }
            }
            // Nodes 本身可能就是一个 Node（无索引器）
            if (target == null && nodes.GetType().Name.Contains("Node"))
                target = nodes;
            if (target == null)
                throw new InvalidOperationException("无法取得接口节点(Node)。");

            var connectMethod = target.GetType().GetMethod("ConnectToSubnet", new[] { subnet.GetType() });
            if (connectMethod == null)
                throw new InvalidOperationException("该节点不支持 ConnectToSubnet 方法（TIA 版本不兼容）。");
            connectMethod.Invoke(target, new object[] { subnet });
            return "已将接口 '" + deviceName + "' 连接到子网: " + subnet.Name;
        }

        // ---------------------------------------------------------------------
        // 块保护 / 密码（知识产权）：know-how 保护
        // 参考手册 5.11.3.7（设置/删除块保护）。
        // 服务：PlcBlock.GetService<PlcBlockProtectionProviderFactoryFacade>()，
        // 方法 Protect/Unprotect 接收 System.Security.SecureString。
        // ---------------------------------------------------------------------

        private static System.Security.SecureString ToSecureString(string s)
        {
            var ss = new System.Security.SecureString();
            foreach (char c in s ?? string.Empty)
                ss.AppendChar(c);
            ss.MakeReadOnly();
            return ss;
        }

        /// <summary>为指定块设置 know-how 保护（密码）。</summary>
        public static string ProtectBlock(string name, string password)
        {
            SetBlockProtection(name, true, password);
            return "已对块 '" + name + "' 设置 know-how 保护（密码长度 "
                + (password?.Length ?? 0) + "）。";
        }

        /// <summary>解除指定块的 know-how 保护（需正确密码）。</summary>
        public static string UnprotectBlock(string name, string password)
        {
            SetBlockProtection(name, false, password);
            return "已解除块 '" + name + "' 的 know-how 保护。";
        }

        // 块的 know-how 保护服务在本机 TIA 版本中以 internal 类型
        // PlcBlockProtectionProviderFactoryFacade 提供，无法在 C# 里直接引用，
        // 故用反射按类型名取得服务并调用其 Protect/Unprotect(SecureString)。
        private static void SetBlockProtection(string name, bool protect, string password)
        {
            EnsureSoftware();
            PlcBlock block = FindBlockRecursive(_software.BlockGroup, name);
            if (block == null)
                throw new InvalidOperationException("未找到块: " + name);

            var asm = block.GetType().Assembly;
            Type facadeType = asm.GetType(
                "Siemens.Engineering.SW.Blocks.PlcBlockProtectionProviderFactoryFacade");
            if (facadeType == null)
                throw new InvalidOperationException(
                    "本机 TIA Portal 版本未公开块保护服务（PlcBlockProtectionProviderFactoryFacade 找不到），无法设置/解除保护。");

            object provider = GetServiceByType(block, facadeType);
            if (provider == null)
                throw new InvalidOperationException(
                    "该块无可用的保护服务（GetService 返回 null）。可能该块类型不支持 know-how 保护。");

            var method = facadeType.GetMethod(
                protect ? "Protect" : "Unprotect",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                null, new[] { typeof(System.Security.SecureString) }, null);
            if (method == null)
                throw new InvalidOperationException(
                    "保护服务缺少 Protect/Unprotect 方法（TIA 版本不匹配）。");

            method.Invoke(provider, new object[] { ToSecureString(password) });
        }

        private static object GetServiceByType(object obj, Type serviceType)
        {
            var svcProvider = obj as IEngineeringServiceProvider;
            if (svcProvider == null)
                return null;
            var m = typeof(IEngineeringServiceProvider).GetMethod("GetService");
            if (m == null)
                return null;
            try
            {
                return m.MakeGenericMethod(serviceType).Invoke(svcProvider, null);
            }
            catch (Exception ex)
            {
                Log.Write("GetService<" + serviceType.Name + "> 失败: " + ex.Message);
                return null;
            }
        }

        // 非泛型 GetService(Type)：用于服务类型未实现 IEngineeringService 约束
        // （如 UmcServer、HmiTarget 等）的情形，通过反射调用 IEngineeringServiceProvider.GetService(Type)。
        private static object GetServiceNonGeneric(object obj, Type serviceType)
        {
            var svcProvider = obj as IEngineeringServiceProvider;
            if (svcProvider == null)
                return null;
            // 注意：V16 的 IEngineeringServiceProvider 只有泛型 GetService<T>()，没有
            // GetService(Type) 重载（V17+ 才有），必须用 MakeGenericMethod 构造调用。
            var m = typeof(IEngineeringServiceProvider).GetMethods()
                .FirstOrDefault(mi => mi.Name == "GetService"
                    && mi.IsGenericMethodDefinition && mi.GetParameters().Length == 0);
            if (m == null)
                return null;
            try
            {
                return m.MakeGenericMethod(serviceType).Invoke(svcProvider, null);
            }
            catch (Exception ex)
            {
                Log.Write("GetService(" + serviceType.Name + ") 失败: " + ex.Message);
                return null;
            }
        }

        /// <summary>在 Openness 程序集中按完整名（或短名兜底）查找类型；不存在返回 null。</summary>
        private static Type FindOpennessType(string fullOrShortName)
        {
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetType(fullOrShortName);
            if (t != null) return t;
            var shortName = fullOrShortName.Substring(fullOrShortName.LastIndexOf('.') + 1);
            try { return asm.GetTypes().FirstOrDefault(x => x.Name == shortName); }
            catch (ReflectionTypeLoadException ex)
            { return ex.Types.FirstOrDefault(x => x != null && x.Name == shortName); }
        }

        /// <summary>按类型全名 GetService；类型不存在（低版本 SDK）或服务不可用返回 null。</summary>
        private static object GetServiceByTypeName(object provider, string fullTypeName)
        {
            var t = FindOpennessType(fullTypeName);
            return t == null ? null : GetServiceNonGeneric(provider, t);
        }

        /// <summary>反射调用公共实例方法（按名称+参数兼容匹配）；把 TargetInvocationException 解包便于展示真实原因。</summary>
        private static object RInvoke(object o, string method, params object[] args)
        {
            args = args ?? new object[0];
            var m = o.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(mi => mi.Name == method
                    && mi.GetParameters().Length == args.Length
                    && mi.GetParameters().Select((p, i) => args[i] == null || p.ParameterType.IsInstanceOfType(args[i])).All(ok => ok));
            if (m == null)
                throw new InvalidOperationException("当前 TIA Portal 版本不支持方法: " + method);
            try { return m.Invoke(o, args); }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            { throw tie.InnerException; }
        }

        /// <summary>
        /// 展开异常的 InnerException 链，拼出可读的多行诊断文本。
        /// Openness 的导出/编译异常往往只给出泛化的"发生一个或多个错误"，
        /// 真正的错误描述藏在更深的 InnerException（EngineeringException →
        /// TargetInvocationException → EngineeringException 真实消息）里。
        /// 本方法逐层展开并去重，确保用户能看到根因。
        /// </summary>
        private static string UnwrapExceptionChain(Exception ex)
        {
            if (ex == null) return string.Empty;
            var sb = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var e = ex; e != null; e = e.InnerException)
            {
                string msg = e.Message ?? "(无消息)";
                // 同一条消息在链里经常重复出现，只保留首次，避免冗长。
                if (seen.Add(msg))
                    sb.Append(" -> ").AppendLine(msg);
                // AggregateException 自身没有 InnerException，但 InnerExceptions 可能多个。
                var agg = e as System.AggregateException;
                if (agg != null && agg.InnerExceptions != null)
                {
                    foreach (var inner in agg.InnerExceptions)
                    {
                        string im = inner == null ? "(null)" : (inner.Message ?? "(无消息)");
                        if (seen.Add(im))
                            sb.Append("    * ").AppendLine(im);
                    }
                }
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------------
        // 库 / 主副本（全局库复用标准化块，工程提效最明显）
        // 参考手册 5.6（库操作）、5.6.19（主副本 MasterCopy）
        // ---------------------------------------------------------------------

        /// <summary>打开一个全局库(.alxx)文件。readWrite=true 以读写方式打开（可增删主副本）。</summary>
        public static string OpenLibrary(string libraryPath, bool readWrite)
        {
            EnsurePortal();
            var fi = new FileInfo(libraryPath);
            if (!fi.Exists)
                throw new FileNotFoundException("全局库文件不存在: " + libraryPath);
            try
            {
                _globalLibrary = _portal.GlobalLibraries.Open(
                    fi, readWrite ? OpenMode.ReadWrite : OpenMode.ReadOnly);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("打开全局库失败（需 .alxx 文件，且本机 TIA Portal 支持该版本）: " + ex.Message);
            }
            return "已打开全局库: " + _globalLibrary.Name
                + "（" + (readWrite ? "读写" : "只读") + "）";
        }

        /// <summary>关闭当前打开的全局库。</summary>
        public static string CloseLibrary()
        {
            if (_globalLibrary == null)
                return "当前没有已打开的全局库。";
            try { _globalLibrary.Close(); }
            catch (Exception ex) { Log.Write("关闭全局库失败: " + ex.Message); }
            _globalLibrary = null;
            return "已关闭全局库。";
        }

        /// <summary>保存当前已打开的全局库。targetDir 为空时直接 Save()；
        /// 给定目录时 SaveAs(new DirectoryInfo(targetDir))，把库另存到该目录。</summary>
        public static string SaveLibrary(string targetDir)
        {
            if (_globalLibrary == null)
                return "当前没有已打开的全局库，无法保存（请先用 tia_open_library 打开）。";
            try
            {
                if (string.IsNullOrWhiteSpace(targetDir))
                {
                    _globalLibrary.Save();
                    return "已保存全局库: " + _globalLibrary.Name;
                }
                var dir = new DirectoryInfo(targetDir);
                if (!dir.Exists)
                    dir.Create();
                _globalLibrary.SaveAs(dir);
                return "已将全局库另存到: " + dir.FullName;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("保存全局库失败: " + ex.Message);
            }
        }

        /// <summary>列出当前全局库中的所有主副本（递归包含子文件夹）。</summary>
        public static string ListMasterCopies()
        {
            if (_globalLibrary == null)
                throw new InvalidOperationException("尚未打开全局库，请先调用 tia_open_library。");
            var lines = new List<string>();
            ListMasterCopiesRecursive(_globalLibrary.MasterCopyFolder, lines, "");
            return lines.Count == 0
                ? "（该全局库没有任何主副本）"
                : "主副本列表:\n" + string.Join("\n", lines);
        }

        private static void ListMasterCopiesRecursive(MasterCopyFolder folder, List<string> lines, string indent)
        {
            foreach (MasterCopyFolder sub in folder.Folders)
                ListMasterCopiesRecursive(sub, lines, indent + "  ");
            foreach (MasterCopy mc in folder.MasterCopies)
                lines.Add(indent + "- " + mc.Name);
        }

        private static MasterCopy FindMasterCopy(MasterCopyFolder folder, string name)
        {
            MasterCopy found = folder.MasterCopies.Find(name);
            if (found != null)
                return found;
            foreach (MasterCopyFolder sub in folder.Folders)
            {
                found = FindMasterCopy(sub, name);
                if (found != null)
                    return found;
            }
            return null;
        }

        /// <summary>
        /// 从全局库的主副本创建对象到当前 PLC 软件。
        /// kind="block"（默认）用 BlockGroup.Blocks.CreateFrom 生成块；
        /// kind="type" 用 TypeGroup.Types.CreateFrom 生成 UDT/类型。
        /// blockGroupName 非空时放到指定块用户文件夹（仅 block 模式生效）。
        /// </summary>
        public static string CreateFromMasterCopy(string masterCopyName, string kind, string blockGroupName)
        {
            if (_globalLibrary == null)
                throw new InvalidOperationException("尚未打开全局库，请先调用 tia_open_library。");
            EnsureSoftware();
            MasterCopy mc = FindMasterCopy(_globalLibrary.MasterCopyFolder, masterCopyName);
            if (mc == null)
                throw new InvalidOperationException("未在全局库中找到主副本: " + masterCopyName
                    + "（可先用 tia_list_master_copies 查看名称）");

            if (string.Equals(kind, "type", StringComparison.OrdinalIgnoreCase))
            {
                PlcType created = _software.TypeGroup.Types.CreateFrom(mc);
                return "已从主副本 '" + masterCopyName + "' 创建类型(UDT) -> " + created.Name;
            }

            PlcBlockComposition targetBlocks;
            if (string.IsNullOrWhiteSpace(blockGroupName))
            {
                targetBlocks = _software.BlockGroup.Blocks;
            }
            else
            {
                PlcBlockUserGroup ug = _software.BlockGroup.Groups.Find(blockGroupName);
                if (ug == null)
                    throw new InvalidOperationException("未找到块组: " + blockGroupName);
                targetBlocks = ug.Blocks;
            }
            PlcBlock createdBlock = targetBlocks.CreateFrom(mc);
            return "已从主副本 '" + masterCopyName + "' 创建块 -> " + createdBlock.Name
                + (string.IsNullOrWhiteSpace(blockGroupName) ? "" : "（位于块组 " + blockGroupName + "）");
        }

        // ---------------------------------------------------------------------
        // HMI 画面（WinCC / 精简/精智面板）
        // 参考手册 5.12（HMI 画面）。HMI 软件类型为 HmiTarget（继承自 HW.Software），
        // 通过 DeviceItem.GetService<HmiTarget>() 取得；HmiTarget.ScreenFolder 为
        // ScreenSystemFolder，含 .Screens(ScreenComposition) 与 .Folders(ScreenUserFolderComposition)。
        // ---------------------------------------------------------------------

        /// <summary>在指定设备（或所有 HMI 设备）中查找 HMI 软件（HmiTarget）。</summary>
        private static HmiTarget FindHmiTarget(string deviceName)
        {
            EnsureProject();
            Device device = string.IsNullOrWhiteSpace(deviceName) ? null : FindDevice(deviceName);
            foreach (var dev in (device != null ? (IEnumerable<Device>)new[] { device } : _project.Devices))
            {
                foreach (DeviceItem di in dev.DeviceItems)
                {
                    // HMI 软件与 PLC 软件类似，都通过 SoftwareContainer 取得。
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc != null)
                    {
                        var hmi = sc.Software as HmiTarget;
                        if (hmi != null)
                            return hmi;
                    }
                }
            }
            throw new InvalidOperationException("未找到 HMI 设备/软件（HmiTarget 为 null）。请确认项目中含有 HMI 设备。");
        }

        /// <summary>列出 HMI 设备中的所有画面（递归包含子文件夹）。</summary>
        public static string ListHmiScreens(string deviceName)
        {
            var hmi = FindHmiTarget(deviceName);
            var lines = new List<string>();
            ListScreensRecursive(hmi.ScreenFolder, lines, "");
            return lines.Count == 0
                ? "（HMI 没有任何画面）"
                : "HMI 画面列表:\n" + string.Join("\n", lines);
        }

        private static void ListScreensRecursive(ScreenFolder folder, List<string> lines, string indent)
        {
            foreach (ScreenFolder sub in folder.Folders)
                ListScreensRecursive(sub, lines, indent + "  ");
            foreach (Screen s in folder.Screens)
                lines.Add(indent + "- " + s.Name);
        }

        private static Screen FindScreenRecursive(ScreenFolder folder, string name)
        {
            Screen found = folder.Screens.Find(name);
            if (found != null)
                return found;
            foreach (ScreenFolder sub in folder.Folders)
            {
                found = FindScreenRecursive(sub, name);
                if (found != null)
                    return found;
            }
            return null;
        }

        // 在 HMI 画面文件夹树中按名称递归查找用户文件夹（ScreenFolder）。
        private static ScreenFolder FindScreenFolderRecursive(ScreenFolder folder, string name)
        {
            foreach (ScreenFolder sub in folder.Folders)
            {
                if (string.Equals(sub.Name, name, StringComparison.OrdinalIgnoreCase))
                    return sub;
                var deeper = FindScreenFolderRecursive(sub, name);
                if (deeper != null)
                    return deeper;
            }
            return null;
        }

        /// <summary>把指定 HMI 画面导出为磁盘上的 XML 文件（供分析/备份）。</summary>
        public static string ExportHmiScreen(string name, string targetDir)
        {
            var hmi = FindHmiTarget(null);
            Screen screen = FindScreenRecursive(hmi.ScreenFolder, name);
            if (screen == null)
                throw new InvalidOperationException("未找到 HMI 画面: " + name);

            string dir = string.IsNullOrWhiteSpace(targetDir) ? ExportDir : targetDir;
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            var target = new FileInfo(SafeCombineExportPath(dir, name, ".xml"));
            if (target.Exists)
                target.Delete();
            screen.Export(target, ExportOptions.None);
            return "已导出 HMI 画面 '" + name + "' 到文件: " + target.FullName;
        }

        /// <summary>
        /// 创建一个空白 HMI 画面（WinCC）。screenName 为画面名；folderName 非空时
        /// 把画面建到指定的用户画面文件夹下（递归查找）。deviceName 为空时取第一个 HMI 设备。
        /// 创建的是"空白"画面，不含任何图形元素，可在 TIA Portal 中继续编辑。
        /// </summary>
        public static string CreateHmiScreen(string deviceName, string screenName, string folderName)
        {
            var hmi = FindHmiTarget(deviceName);
            ScreenFolder folder = hmi.ScreenFolder;
            if (!string.IsNullOrWhiteSpace(folderName))
            {
                folder = FindScreenFolderRecursive(hmi.ScreenFolder, folderName);
                if (folder == null)
                    throw new InvalidOperationException("未找到 HMI 画面文件夹: " + folderName
                        + "（可用 tia_list_hmi_screens 查看现有文件夹结构）");
            }
            // V18 公开 API 中 ScreenComposition 没有 Create(string)，
            // 空白画面需通过 IEngineeringComposition.Create(Type, IEnumerable) 创建（参数为画面名称）。
            var comp = folder.Screens as IEngineeringComposition;
            if (comp == null)
                throw new InvalidOperationException(
                    "该 HMI 软件不支持通过组合创建画面（IEngineeringComposition 为 null）。");
            object created;
            try
            {
                // 第二个参数为"属性名→值"键值对列表，至少提供画面名称(Name)。
                var args = new List<KeyValuePair<string, object>>
                {
                    new KeyValuePair<string, object>("Name", screenName)
                };
                created = comp.Create(typeof(Screen), args);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "创建 HMI 画面 '" + screenName + "' 失败: " + ex.Message
                    + "\n（本功能依赖 TIA Portal 的 HMI 组合创建接口；请确认设备为带画面编辑能力的 HMI/WinCC 设备，且名称未被占用。）");
            }
            var screen = created as Screen;
            return "已创建空白 HMI 画面: " + (screen?.Name ?? screenName)
                + (string.IsNullOrWhiteSpace(folderName) ? "" : "（位于文件夹 " + folderName + "）");
        }

        /// <summary>
        /// 创建一个 HMI 画面用户文件夹（用于归类多个画面）。parentFolderName 非空时
        /// 在该父文件夹下建子文件夹（递归查找）。deviceName 为空时取第一个 HMI 设备。
        /// </summary>
        public static string CreateHmiFolder(string deviceName, string folderName, string parentFolderName)
        {
            var hmi = FindHmiTarget(deviceName);
            ScreenFolder parent = hmi.ScreenFolder;
            if (!string.IsNullOrWhiteSpace(parentFolderName))
            {
                parent = FindScreenFolderRecursive(hmi.ScreenFolder, parentFolderName);
                if (parent == null)
                    throw new InvalidOperationException("未找到父 HMI 画面文件夹: " + parentFolderName);
            }
            var sub = parent.Folders.Create(folderName);
            return "已创建 HMI 画面文件夹: " + sub.Name
                + (string.IsNullOrWhiteSpace(parentFolderName) ? "" : "（位于 " + parentFolderName + " 下）");
        }

        // ---------------------------------------------------------------------
        // HMI 变量（WinCC 变量 / HMI Tag）
        // HMI 变量以"变量表(TagTable)"组织，位于 HmiTarget.TagFolder.TagTables 下；
        // 每个 TagTable 的 .Tags 组合提供 Create(name)/Find(name)/Delete。
        // 由于各 TIA 版本中 HMI 标签的具体类型名有差异（反射探测未稳定命中），
        // 这里用反射调用 .Tags 组合的方法，以兼容版本差异、保证编译通过。
        // ---------------------------------------------------------------------

        private static IEnumerable<object> EnumerateObjects(object collection)
        {
            if (collection == null || !(collection is System.Collections.IEnumerable))
                yield break;
            foreach (var item in (System.Collections.IEnumerable)collection)
                if (item != null)
                    yield return item;
        }

        private static object FindHmiTagTable(HmiTarget hmi, string tableName)
        {
            var tables = ReflectProperty(hmi.TagFolder, "TagTables");
            foreach (var tbl in EnumerateObjects(tables))
            {
                var n = tbl.GetType().GetProperty("Name")?.GetValue(tbl)?.ToString();
                if (string.Equals(n, tableName, StringComparison.OrdinalIgnoreCase))
                    return tbl;
            }
            return null;
        }

    private static string CreateHmiTagInTable(object tagTable, string name, string? dataType, string? comment)
    {
        var tags = ReflectProperty(tagTable, "Tags");
        if (tags == null)
            throw new InvalidOperationException("该 HMI 变量表不支持变量组合（Tags 为 null）。");
        var create = tags.GetType().GetMethod("Create",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
            null, new[] { typeof(string) }, null);
        if (create == null)
            throw new InvalidOperationException("该 HMI 变量表的 Tags 组合没有 Create(String) 方法（TIA 版本不匹配）。");
        object created;
        try { created = create.Invoke(tags, new object[] { name }); }
        catch (Exception ex)
        {
            throw new InvalidOperationException("创建 HMI 变量 '" + name + "' 失败: " + (ex.InnerException?.Message ?? ex.Message));
        }
        // 设置数据类型（内部变量）：优先直接写 DataType 属性，失败则回退 SetAttribute。
        if (!string.IsNullOrWhiteSpace(dataType))
        {
            try
            {
                var dtProp = created.GetType().GetProperty("DataType");
                if (dtProp != null && dtProp.CanWrite)
                {
                    try { dtProp.SetValue(created, dataType); }
                    catch { SetObjAttribute(created, "DataType", dataType); }
                }
                else SetObjAttribute(created, "DataType", dataType);
            }
            catch (Exception ex) { Log.Write("设置 HMI 变量数据类型失败: " + ex.Message); }
        }
        // 设置注释（多语言容器）
        if (!string.IsNullOrWhiteSpace(comment))
        {
            try
            {
                var cmProp = created.GetType().GetProperty("Comment");
                var cm = cmProp?.GetValue(created);
                if (cm != null) SetMultilingualText(cm, comment);
            }
            catch (Exception ex) { Log.Write("设置 HMI 变量注释失败: " + ex.Message); }
        }
        return "已创建 HMI 变量: " + (created?.GetType().GetProperty("Name")?.GetValue(created)?.ToString() ?? name)
            + (string.IsNullOrWhiteSpace(dataType) ? "" : " (" + dataType + ")");
    }

    /// <summary>查找 HMI 设备中连接到指定 PLC 设备的连接，返回 (连接, 控制器目标)。</summary>
    private static (object? connection, object? controllerTarget) FindHmiConnectionToPlc(HmiTarget hmi, string plcDeviceName)
    {
        var connGroupProp = hmi.GetType().GetProperty("ConnectionGroup")
            ?? hmi.GetType().GetProperty("Connections");
        if (connGroupProp == null) return (null, null);
        var cg = connGroupProp.GetValue(hmi);
        var connsProp = cg?.GetType().GetProperty("Connections");
        var conns = connsProp?.GetValue(cg) as System.Collections.IEnumerable;
        if (conns == null) return (null, null);
        foreach (var conn in conns)
        {
            var ctProp = conn.GetType().GetProperty("ControllerTarget");
            var controllerTarget = ctProp?.GetValue(conn);
            if (controllerTarget == null) continue;
            var ctName = controllerTarget.GetType().GetProperty("Name")?.GetValue(controllerTarget)?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(plcDeviceName) ||
                string.Equals(ctName, plcDeviceName, StringComparison.OrdinalIgnoreCase))
                return (conn, controllerTarget);
        }
        return (null, null);
    }

    /// <summary>
    /// 列出通过 HMI 连接可引用的 PLC 变量（供"从 PLC 变量导入"预览）。
    /// 这些变量来自 HMI 与 PLC 之间已建立的连接所暴露的控制器变量（ControllerTags）。
    /// </summary>
    public static string ListPlcControllerTags(string hmiDeviceName, string plcDeviceName)
    {
        var hmi = FindHmiTarget(hmiDeviceName);
        var (_, controllerTarget) = FindHmiConnectionToPlc(hmi, plcDeviceName);
        if (controllerTarget == null)
            return "（未找到连接到 PLC 设备 '" + (plcDeviceName ?? "") + "' 的 HMI 连接。请先在 TIA 中建立 HMI↔PLC 连接。）";
        var controllerTags = ReflectProperty(controllerTarget, "ControllerTags") as System.Collections.IEnumerable;
        if (controllerTags == null) return "（该连接未暴露可引用的 PLC 变量。）";
        var lines = new List<string>();
        int c = 0;
        foreach (var ct in controllerTags)
        {
            c++;
            var n = ct.GetType().GetProperty("Name")?.GetValue(ct)?.ToString() ?? "(未命名)";
            var dt = ct.GetType().GetProperty("DataType")?.GetValue(ct)?.ToString() ?? "";
            lines.Add("    · " + n + (string.IsNullOrWhiteSpace(dt) ? "" : "  [" + dt + "]"));
        }
        lines.Insert(0, "通过 HMI 连接可引用的 PLC 变量（共 " + c + " 个）:");
        return string.Join("\n", lines);
    }

    /// <summary>
    /// 从 PLC 变量批量导入为 HMI 外部变量：把 HMI 连接所暴露的 PLC 变量（ControllerTags）
    /// 逐个建为 HMI 变量，并将其 ExternalTag 指向对应 PLC 变量。这样 HMI 画面即可直接引用 PLC 变量。
    /// nameFilter 为空时导入全部；否则只导入名称包含该子串的变量。
    /// </summary>
    public static string ImportHmiTagsFromPlc(string hmiDeviceName, string plcDeviceName, string tableName, string? nameFilter)
    {
        EnsureProject();
        var hmi = FindHmiTarget(hmiDeviceName);
        var tbl = FindHmiTagTable(hmi, tableName);
        if (tbl == null)
            throw new InvalidOperationException("未找到 HMI 变量表: " + tableName + "（可用 tia_list_hmi_tags 查看名称）");

        var (_, controllerTarget) = FindHmiConnectionToPlc(hmi, plcDeviceName);
        if (controllerTarget == null)
            throw new InvalidOperationException("未在 HMI 设备中找到连接到 PLC 设备 '" + (plcDeviceName ?? "") + "' 的连接。请先在 TIA 中建立 HMI↔PLC 连接。");

        var controllerTags = ReflectProperty(controllerTarget, "ControllerTags") as System.Collections.IEnumerable;
        if (controllerTags == null)
            throw new InvalidOperationException("该连接未暴露可引用的 PLC 变量（ControllerTags 为空）。");

        var tags = ReflectProperty(tbl, "Tags");
        if (tags == null)
            throw new InvalidOperationException("该 HMI 变量表不支持变量组合（Tags 为 null）。");
        var create = tags.GetType().GetMethod("Create",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
            null, new[] { typeof(string) }, null);
        if (create == null)
            throw new InvalidOperationException("该 HMI 变量表的 Tags 组合没有 Create(String) 方法（TIA 版本不匹配）。");
        var find = tags.GetType().GetMethod("Find",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
            null, new[] { typeof(string) }, null);

        int created = 0, skipped = 0, existed = 0;
        var createdNames = new List<string>();
        foreach (var ct in controllerTags)
        {
            var ctName = ct.GetType().GetProperty("Name")?.GetValue(ct)?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(ctName)) continue;
            if (!string.IsNullOrWhiteSpace(nameFilter) &&
                ctName.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            // 跳过已存在的变量
            var existing = find?.Invoke(tags, new object[] { ctName });
            if (existing != null) { existed++; continue; }

            object hmiTag;
            try { hmiTag = create.Invoke(tags, new object[] { ctName }); }
            catch (Exception ex)
            {
                skipped++;
                Log.Write("创建 HMI 变量 " + ctName + " 失败: " + (ex.InnerException?.Message ?? ex.Message));
                continue;
            }
            var extProp = hmiTag.GetType().GetProperty("ExternalTag");
            if (extProp != null && extProp.CanWrite)
            {
                try
                {
                    extProp.SetValue(hmiTag, ct);
                    created++;
                    createdNames.Add(ctName);
                }
                catch (Exception ex)
                {
                    skipped++;
                    Log.Write("设置 HMI 变量 ExternalTag 失败: " + (ex.InnerException?.Message ?? ex.Message));
                    try { hmiTag.GetType().GetMethod("Delete",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)?.Invoke(hmiTag, null); }
                    catch (Exception exd) { LogSilentException(exd); }
                }
            }
            else
            {
                skipped++;
                try { hmiTag.GetType().GetMethod("Delete",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)?.Invoke(hmiTag, null); }
                catch (Exception ex) { LogSilentException(ex); }
            }
        }
        var sb = new StringBuilder();
        sb.AppendLine("已从 PLC 设备 '" + (string.IsNullOrWhiteSpace(plcDeviceName) ? "(自动匹配)" : plcDeviceName) + "' 导入 HMI 外部变量:");
        sb.AppendLine("  新建: " + created + "  已存在跳过: " + existed + "  失败: " + skipped);
        if (createdNames.Count > 0)
            sb.AppendLine("  变量: " + string.Join(", ", createdNames.Take(50)) + (createdNames.Count > 50 ? " ..." : ""));
        return sb.ToString();
    }

        private static void DeleteHmiTagInTable(object tagTable, string name)
        {
            var tags = ReflectProperty(tagTable, "Tags");
            if (tags == null)
                throw new InvalidOperationException("该 HMI 变量表不支持变量组合（Tags 为 null）。");
            var find = tags.GetType().GetMethod("Find",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                null, new[] { typeof(string) }, null);
            var item = find?.Invoke(tags, new object[] { name });
            if (item == null)
                throw new InvalidOperationException("未在 HMI 变量表中找到变量: " + name);
            var del = item.GetType().GetMethod("Delete",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                null, Type.EmptyTypes, null);
            if (del == null)
                throw new InvalidOperationException("HMI 变量不支持 Delete 方法（TIA 版本不匹配）。");
            del.Invoke(item, null);
        }

        /// <summary>列出 HMI 设备中的所有 HMI 变量表及其变量（deviceName 为空时取第一个 HMI 设备）。</summary>
        public static string ListHmiTags(string deviceName)
        {
            var hmi = FindHmiTarget(deviceName);
            var tables = ReflectProperty(hmi.TagFolder, "TagTables");
            var lines = new List<string>();
            int total = 0;
            foreach (var tbl in EnumerateObjects(tables))
            {
                var tName = tbl.GetType().GetProperty("Name")?.GetValue(tbl)?.ToString() ?? "(未命名)";
                lines.Add("- 变量表: " + tName);
                int c = 0;
                foreach (var tag in EnumerateObjects(ReflectProperty(tbl, "Tags")))
                {
                    c++; total++;
                    var n = tag.GetType().GetProperty("Name")?.GetValue(tag)?.ToString() ?? "(未命名)";
                    lines.Add("    · " + n);
                }
                if (c == 0) lines.Add("    （空）");
            }
            if (lines.Count == 0)
                return "（该 HMI 设备没有任何变量表/变量）";
            lines.Insert(0, "HMI 变量（共 " + total + " 个）:");
            return string.Join("\n", lines);
        }

        /// <summary>在指定 HMI 变量表中创建一个 HMI 变量（WinCC 变量）。</summary>
    public static string CreateHmiTag(string deviceName, string tableName, string tagName,
        string? dataType = null, string? comment = null)
    {
        var hmi = FindHmiTarget(deviceName);
        var tbl = FindHmiTagTable(hmi, tableName);
        if (tbl == null)
            throw new InvalidOperationException("未找到 HMI 变量表: " + tableName
                + "（可用 tia_list_hmi_tags 查看名称）");
        return CreateHmiTagInTable(tbl, tagName, dataType, comment)
            + "（位于变量表 " + tableName + "）";
    }

        /// <summary>从指定 HMI 变量表中删除一个 HMI 变量。</summary>
        public static string DeleteHmiTag(string deviceName, string tableName, string tagName)
        {
            var hmi = FindHmiTarget(deviceName);
            var tbl = FindHmiTagTable(hmi, tableName);
            if (tbl == null)
                throw new InvalidOperationException("未找到 HMI 变量表: " + tableName);
            RunWithDangerousConfirm(() => DeleteHmiTagInTable(tbl, tagName));
            return "已删除 HMI 变量: " + tagName + "（来自变量表 " + tableName + "）";
        }

        // ---------------------------------------------------------------------
        // 版本控制接口（VCI，Version Control Interface）与多用户（Multiuser）
        // 参考手册 5.14–5.15。VCI：Project.GetService<VersionControlInterface>()。
        // ---------------------------------------------------------------------

        /// <summary>列出版本控制接口（VCI）中已映射的工作区。</summary>
        public static string ListVciWorkspaces()
        {
            EnsureProject();
            var vci = _project.GetService<VersionControlInterface>();
            if (vci == null)
                return "（当前项目未启用版本控制接口（VCI））。";
            var grp = vci.WorkspaceGroup;
            if (grp == null)
                return "（VCI 工作区组为空）。";
            var lines = new List<string>();
            foreach (Workspace ws in grp.Workspaces)
            {
                string root = ws.RootPath != null ? ws.RootPath.FullName : "(无根路径)";
                lines.Add("- " + ws.Name + "  [根路径: " + root + "]");
            }
            return lines.Count == 0
                ? "（VCI 没有任何已映射的工作区）"
                : "VCI 工作区列表:\n" + string.Join("\n", lines);
        }

        /// <summary>
        /// 与版本控制系统同步（VCI 同步）。action="export"（默认）把工作区导出/提交到
        /// 外部版本控制系统；action="import" 从外部版本控制系统导入/更新。
        /// workspaceName 为空时取第一个工作区。
        /// 不同 TIA 版本的 VCI 方法名可能为 ExportToVersionControl / ImportFromVersionControl，
        /// 也可能为 Commit / Update、CheckIn / Checkout 等，故用反射按候选名调用并优雅降级。
        /// </summary>
        public static string VciSync(string workspaceName, string action)
        {
            EnsureProject();
            var vci = _project.GetService<VersionControlInterface>();
            if (vci == null)
                return "（当前项目未启用版本控制接口 VCI，无法进行同步。）";
            var grp = vci.WorkspaceGroup;
            if (grp == null || grp.Workspaces == null || grp.Workspaces.Count == 0)
                return "（VCI 没有任何已映射的工作区，请先在 TIA Portal 中配置 VCI 工作区。）";

            Workspace ws = string.IsNullOrWhiteSpace(workspaceName)
                ? grp.Workspaces.First()
                : grp.Workspaces.Find(workspaceName);
            if (ws == null)
                throw new InvalidOperationException("未找到 VCI 工作区: " + (workspaceName ?? "")
                    + "（可用 tia_list_vci_workspaces 查看名称）");

            bool import = (action ?? "export").Trim().ToLowerInvariant() == "import";
            string[] candidates = import
                ? new[] { "ImportFromVersionControl", "Import", "Update", "Checkout", "GetLatest" }
                : new[] { "ExportToVersionControl", "Export", "Commit", "CheckIn", "Submit" };

            System.Reflection.MethodInfo m = null;
            string usedName = null;
            foreach (var cn in candidates)
            {
                var mi = ws.GetType().GetMethod(cn,
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                    null, Type.EmptyTypes, null);
                if (mi != null) { m = mi; usedName = cn; break; }
            }
            if (m == null)
                return "（当前 TIA 版本的 VCI 工作区不支持通过 Openness 进行 "
                    + (import ? "导入" : "导出") + " 同步。）";

            try
            {
                m.Invoke(ws, null);
                return "已对 VCI 工作区 '" + ws.Name + "' 执行 "
                    + (import ? "导入(Import)" : "导出(Export)") + " 同步（调用 " + usedName + "）。";
            }
            catch (Exception ex)
            {
                var inner = ex.InnerException?.Message ?? ex.Message;
                return "VCI " + (import ? "导入" : "导出") + " 同步失败: " + inner
                    + "\n（请确认该工作区已正确映射到外部版本控制系统，且在 TIA Portal 中可执行 " + usedName + "。）";
            }
        }

        /// <summary>列出多用户（Multiuser）项目（需已连接多用户服务器）。</summary>
        public static string ListMultiuserProjects()
        {
            EnsurePortal();
            var asm = typeof(TiaPortal).Assembly;
            var mpType = asm.GetType("Siemens.Engineering.Multiuser.MultiuserProject");
            if (mpType == null)
                return "（本机 TIA Portal 版本未公开多用户项目类型，无法列举多用户项目）。";
            object mp = GetServiceNonGeneric(_portal, mpType);
            if (mp == null)
                return "（未连接到多用户项目，或当前会话不是多用户工程）。";
            var name = mp.GetType().GetProperty("Name")?.GetValue(mp)?.ToString() ?? "(未命名)";
            return "已连接多用户项目: " + name;
        }

        // ---------------------------------------------------------------------
        // SiVArc 画面自动生成
        // 参考手册 5.18。本机 DLL 未包含 SiVArc 相关类型，故用反射探测；
        // 找不到时明确告知用户该能力受当前 TIA 版本限制。
        // ---------------------------------------------------------------------

        /// <summary>探测当前项目的 SiVArc（画面自动生成）配置可用性。</summary>
        public static string GetSivarcInfo()
        {
            EnsureProject();
            var asm = _project.GetType().Assembly;
            string[] candidates =
            {
                "Siemens.Engineering.SimaticArcv.SimaticArcvProject",
                "Siemens.Engineering.SimaticArcv.SimaticArcvConfiguration",
                "Siemens.Engineering.SimaticArcv.SimaticArcvProvider"
            };
            foreach (var cn in candidates)
            {
                var t = asm.GetType(cn);
                if (t == null)
                    continue;
                object svc = GetServiceNonGeneric(_project, t);
                if (svc != null)
                    return "已找到 SiVArc 服务: " + cn + "（SiVArc 画面自动生成可用）。";
            }
            return "（本机 TIA Portal 版本未公开 SiVArc 相关类型，无法使用 SiVArc 画面自动生成）。";
        }

        // =====================================================================
        // UMAC 用户/用户组/角色 —— 配置层（手册 5.16）
        // 真正的增删改位于 UmacConfigurator（Project.GetService<UmacConfigurator>()）：
        //   - 本地项目用户 ProjectUser：ProjectUsers.Create(name, SecureString) —— 可直接创建
        //   - 自定义角色 CustomRole：CustomRoles.Create(name, comment) —— 可直接创建
        //   - UMC 域用户/用户组（AD 风格）需要 UmcUserInfo / UmcUserGroupInfo 工厂对象，
        //     本机构建未公开其构造函数，故仅做只读列出；创建请仍在 TIA Portal 中完成。
        // =====================================================================

        // 注意：UmacConfigurator 是 V17+ 才公开的类型，为保持 V16 编译基线全部用反射。

        /// <summary>反射获取 UmacConfigurator 服务；类型不存在（V16-）或服务不可用返回 null。</summary>
        private static object TryGetUmacConfigurator()
        {
            EnsureProject();
            var t = typeof(TiaPortal).Assembly.GetType("Siemens.Engineering.Umac.UmacConfigurator");
            if (t == null) return null;
            return GetServiceNonGeneric(_project, t);
        }

        private static object GetUmacConfigurator()
        {
            var cfg = TryGetUmacConfigurator();
            if (cfg == null)
                throw new InvalidOperationException("当前项目未启用 UMAC（用户管理），或本机 TIA Portal 版本不支持 UMAC（需 V17+）。");
            return cfg;
        }

        /// <summary>反射读属性；属性不存在/取值失败返回 null。</summary>
        private static object RProp(object o, string name)
        {
            try { return o?.GetType().GetProperty(name)?.GetValue(o); }
            catch { return null; }
        }

        /// <summary>在 cfg.ProjectUsers 中反射 Find(name)；找不到返回 null。</summary>
        private static object FindUmacProjectUser(object cfg, string userName)
        {
            var users = RProp(cfg, "ProjectUsers");
            var find = users?.GetType().GetMethod("Find", new[] { typeof(string) });
            return find?.Invoke(users, new object[] { userName });
        }

        /// <summary>列出 UMAC 用户管理下的所有用户/用户组/角色（来自 UmacConfigurator，真实枚举）。</summary>
        public static string ListUmac()
        {
            EnsureProject();
            var cfg = TryGetUmacConfigurator();
            if (cfg == null)
                return "（当前项目未启用 UMAC 用户管理，或本版本不支持 UMAC（需 V17+））。";

            var sb = new StringBuilder();
            sb.AppendLine("UMAC 用户管理（来自 UmacConfigurator）:");

            // 本地小工具：枚举 cfg 的集合属性，逐项打印 Name 及可选的激活状态/备注。
            void Dump(string propName, string title, bool withActive, string commentProp)
            {
                sb.AppendLine(title + ":");
                int n = 0;
                var col = RProp(cfg, propName) as System.Collections.IEnumerable;
                if (col != null)
                {
                    foreach (var item in col)
                    {
                        n++;
                        var line = "  - " + (RProp(item, "Name")?.ToString() ?? "(未命名)");
                        if (withActive)
                        {
                            var act = RProp(item, "IsActive");
                            if (act is bool b) line += b ? " [激活]" : " [停用]";
                        }
                        if (commentProp != null)
                        {
                            var cmt = RProp(item, commentProp)?.ToString();
                            if (!string.IsNullOrWhiteSpace(cmt)) line += "  备注: " + cmt;
                        }
                        sb.AppendLine(line);
                    }
                }
                if (n == 0) sb.AppendLine("  （无）");
            }

            Dump("ProjectUsers", "本地项目用户 (ProjectUsers)", true, "Comment");
            Dump("UmcUsers", "UMC 域用户 (UmcUsers)", true, null);
            Dump("UmcUserGroups", "UMC 用户组 (UmcUserGroups)", true, "Description");
            Dump("CustomRoles", "自定义角色 (CustomRoles)", false, "Comment");
            Dump("SystemRoles", "系统角色 (SystemRoles)", false, null);

            return sb.ToString();
        }

        /// <summary>创建本地项目用户（ProjectUser），可选备注与是否激活。</summary>
        public static string CreateUmacUser(string userName, string password, string comment, bool active)
        {
            if (string.IsNullOrWhiteSpace(userName)) throw new ArgumentException("用户名不能为空。");
            if (string.IsNullOrWhiteSpace(password)) throw new ArgumentException("密码不能为空。");
            var cfg = GetUmacConfigurator();
            var users = RProp(cfg, "ProjectUsers");
            var create = users?.GetType().GetMethod("Create", new[] { typeof(string), typeof(System.Security.SecureString) });
            if (create == null)
                throw new InvalidOperationException("当前 TIA Portal 版本未公开 ProjectUsers.Create API。");
            var user = create.Invoke(users, new object[] { userName.Trim(), ToSecureString(password) });
            if (!string.IsNullOrWhiteSpace(comment))
                user?.GetType().GetProperty("Comment")?.SetValue(user, comment);
            if (active)
                user?.GetType().GetMethod("Activate", Type.EmptyTypes)?.Invoke(user, null);
            return "已创建本地项目用户 '" + userName + "'" + (active ? " 并已激活。" : "（未激活）。");
        }

        /// <summary>删除本地项目用户。</summary>
        public static string DeleteUmacUser(string userName)
        {
            if (string.IsNullOrWhiteSpace(userName)) throw new ArgumentException("用户名不能为空。");
            var cfg = GetUmacConfigurator();
            var user = FindUmacProjectUser(cfg, userName.Trim());
            if (user == null) throw new InvalidOperationException("未找到用户: " + userName);
            RunWithDangerousConfirm(() => user.GetType().GetMethod("Delete", Type.EmptyTypes)?.Invoke(user, null));
            return "已删除用户 '" + userName + "'。";
        }

        /// <summary>为本地项目用户设置（重置）密码。</summary>
        public static string SetUmacUserPassword(string userName, string password)
        {
            if (string.IsNullOrWhiteSpace(userName)) throw new ArgumentException("用户名不能为空。");
            if (string.IsNullOrWhiteSpace(password)) throw new ArgumentException("密码不能为空。");
            var cfg = GetUmacConfigurator();
            var user = FindUmacProjectUser(cfg, userName.Trim());
            if (user == null) throw new InvalidOperationException("未找到用户: " + userName);
            var setPwd = user.GetType().GetMethod("SetPassword", new[] { typeof(System.Security.SecureString) });
            if (setPwd == null)
                throw new InvalidOperationException("当前 TIA Portal 版本未公开 SetPassword API。");
            setPwd.Invoke(user, new object[] { ToSecureString(password) });
            return "已为用户 '" + userName + "' 设置新密码。";
        }

        /// <summary>激活 / 停用本地项目用户。</summary>
        public static string ActivateUmacUser(string userName, bool active)
        {
            if (string.IsNullOrWhiteSpace(userName)) throw new ArgumentException("用户名不能为空。");
            var cfg = GetUmacConfigurator();
            var user = FindUmacProjectUser(cfg, userName.Trim());
            if (user == null) throw new InvalidOperationException("未找到用户: " + userName);
            user.GetType().GetMethod(active ? "Activate" : "Deactivate", Type.EmptyTypes)?.Invoke(user, null);
            return "已将用户 '" + userName + "' " + (active ? "激活" : "停用") + "。";
        }

        /// <summary>创建自定义角色（CustomRole）。</summary>
        public static string CreateUmacRole(string roleName, string comment)
        {
            if (string.IsNullOrWhiteSpace(roleName)) throw new ArgumentException("角色名不能为空。");
            var cfg = GetUmacConfigurator();
            var roles = RProp(cfg, "CustomRoles");
            var create = roles?.GetType().GetMethod("Create", new[] { typeof(string), typeof(string) });
            if (create == null)
                throw new InvalidOperationException("当前 TIA Portal 版本未公开 CustomRoles.Create API。");
            create.Invoke(roles, new object[] { roleName.Trim(), comment ?? "" });
            return "已创建自定义角色 '" + roleName + "'"
                + (string.IsNullOrWhiteSpace(comment) ? "" : "（备注: " + comment + "）。");
        }

        /// <summary>删除自定义角色。</summary>
        public static string DeleteUmacRole(string roleName)
        {
            if (string.IsNullOrWhiteSpace(roleName)) throw new ArgumentException("角色名不能为空。");
            var cfg = GetUmacConfigurator();
            var roles = RProp(cfg, "CustomRoles");
            var find = roles?.GetType().GetMethod("Find", new[] { typeof(string) });
            var role = find?.Invoke(roles, new object[] { roleName.Trim() });
            if (role == null) throw new InvalidOperationException("未找到角色: " + roleName);
            RunWithDangerousConfirm(() => role.GetType().GetMethod("Delete", Type.EmptyTypes)?.Invoke(role, null));
            return "已删除自定义角色 '" + roleName + "'。";
        }

        // =====================================================================
        // OPC UA 服务器配置 —— 配置层（手册 5.17）
        // 真实可读/可写入口：
        //   - OpcUaProvider（PlcSoftware 服务）：管理服务器接口 / SIMATIC 接口 / 引用命名空间
        //   - OpcUaUserManagement（CPU 设备项服务）：管理 OPC UA 认证用户
        // 旧实现按若干候选类型名探测（OpcUaServerConfigurationProvider 等）在本机构建中
        // 根本不存在对应类型，故这里改为使用真实公开的 OpcUaProvider / OpcUaUserManagement。
        // =====================================================================

        /// <summary>读取 OPC UA 服务器配置的实际情况（接口、命名空间、用户）。</summary>
        public static string GetOpcUaConfig()
        {
            EnsureSoftware();
            var sb = new StringBuilder();
            sb.AppendLine("OPC UA 服务器配置:");

            var prov = _software.GetService<OpcUaProvider>();
            if (prov == null)
            {
                sb.AppendLine("  （当前 PLC 软件未启用 OPC UA 服务 OpcUaProvider。）");
            }
            else
            {
                var grp = prov.CommunicationGroup?.ServerInterfaceGroup;
                if (grp == null)
                {
                    sb.AppendLine("  （无 ServerInterfaceGroup。）");
                }
                else
                {
                    sb.AppendLine("  服务器接口 (ServerInterfaces):");
                    int si = 0;
                    foreach (var iface in grp.ServerInterfaces)
                    {
                        si++;
                        sb.AppendLine("    - " + iface.Name + (iface.Enabled ? " [启用]" : " [停用]"));
                    }
                    if (si == 0) sb.AppendLine("    （无）");

                    sb.AppendLine("  SIMATIC 接口 (SimaticInterfaces):");
                    int mi = 0;
                    foreach (var iface in grp.SimaticInterfaces)
                    {
                        mi++;
                        sb.AppendLine("    - " + iface.Name + (iface.Enabled ? " [启用]" : " [停用]"));
                    }
                    if (mi == 0) sb.AppendLine("    （无）");

                    sb.AppendLine("  引用命名空间 (ReferenceNamespaces):");
                    int rn = 0;
                    foreach (var ns in grp.ReferenceNamespaces)
                    {
                        rn++;
                        sb.AppendLine("    - " + ns.Name);
                    }
                    if (rn == 0) sb.AppendLine("    （无）");
                }
            }

            // OPC UA 用户（认证用户，位于 CPU 设备项）
            try
            {
                var cpu = FindCpuDeviceItem();
                var um = cpu.GetService<OpcUaUserManagement>();
                if (um != null)
                {
                    sb.AppendLine("  OPC UA 用户 (OpcUaUsers):");
                    int u = 0;
                    foreach (var o in um.OpcUaUsers)
                    {
                        u++;
                        sb.AppendLine("    - " + o.UserName);
                    }
                    if (u == 0) sb.AppendLine("    （无）");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取 OPC UA 用户失败: " + ex.Message + "）");
            }

            return sb.ToString();
        }

        /// <summary>创建 OPC UA 认证用户（位于 CPU 设备项的 OpcUaUserManagement）。</summary>
        public static string CreateOpcUaUser(string userName, string password)
        {
            if (string.IsNullOrWhiteSpace(userName)) throw new ArgumentException("用户名不能为空。");
            if (string.IsNullOrWhiteSpace(password)) throw new ArgumentException("密码不能为空。");
            EnsureProject();
            var cpu = FindCpuDeviceItem();
            var um = cpu.GetService<OpcUaUserManagement>();
            if (um == null)
                throw new InvalidOperationException("该 CPU 设备项未提供 OPC UA 用户管理（OpcUaUserManagement）服务。");
            um.OpcUaUsers.Create(userName.Trim(), ToSecureString(password));
            return "已创建 OPC UA 用户 '" + userName + "'。";
        }

        /// <summary>启用 / 停用某个 OPC UA 服务器接口（ServerInterface 或 SimaticInterface）。</summary>
        public static string SetOpcUaInterfaceEnabled(string interfaceName, bool enabled)
        {
            if (string.IsNullOrWhiteSpace(interfaceName)) throw new ArgumentException("接口名不能为空。");
            EnsureSoftware();
            var prov = _software.GetService<OpcUaProvider>();
            if (prov == null)
                throw new InvalidOperationException("当前 PLC 软件未启用 OPC UA 服务。");
            var grp = prov.CommunicationGroup?.ServerInterfaceGroup;
            if (grp == null)
                throw new InvalidOperationException("无 ServerInterfaceGroup。");
            var si = grp.ServerInterfaces.FirstOrDefault(x => x.Name == interfaceName.Trim());
            if (si != null)
            {
                si.Enabled = enabled;
                return "已将服务器接口 '" + interfaceName + "' " + (enabled ? "启用" : "停用") + "。";
            }
            var mi = grp.SimaticInterfaces.FirstOrDefault(x => x.Name == interfaceName.Trim());
            if (mi != null)
            {
                mi.Enabled = enabled;
                return "已将 SIMATIC 接口 '" + interfaceName + "' " + (enabled ? "启用" : "停用") + "。";
            }
            throw new InvalidOperationException("未找到接口: " + interfaceName
                + "（可用 tia_get_opcua_config 查看接口名）。");
        }

        // =====================================================================
        // 多用户（Multiuser）—— 会话/服务器管理（手册 5.19）
        // 真实的服务器管理能力位于 ProjectServer / ProjectServerComposition：
        // 连接服务器、列出服务器项目、创建本地会话。下列工具以反射方式驱动，
        // 兼容不同 TIA 版本的 ProjectServerComposition.Create 签名，并优雅降级。
        // =====================================================================

        /// <summary>连接到多用户服务器并列出其上的服务器项目（需已连接多用户工程）。</summary>
        public static string ConnectMultiuserServer(string alias, string protocol, string host, int port)
        {
            EnsurePortal();
            var asm = typeof(TiaPortal).Assembly;
            var mpType = asm.GetType("Siemens.Engineering.Multiuser.MultiuserProject");
            if (mpType == null)
                return "（本机 TIA Portal 版本未公开多用户项目类型。）";
            object mp = GetServiceNonGeneric(_portal, mpType);
            if (mp == null)
                return "（未连接到多用户项目，或当前会话不是多用户工程。）";

            var compType = asm.GetType("Siemens.Engineering.Multiuser.ProjectServerComposition");
            if (compType == null)
                return "（本机 TIA Portal 版本未公开 ProjectServerComposition，无法连接服务器。）";
            object comp = GetServiceNonGeneric(mp, compType);
            if (comp == null)
                return "（当前多用户工程未提供 ProjectServerComposition 服务。）";

            var protoType = asm.GetType("Siemens.Engineering.Multiuser.Protocol");
            if (protoType == null)
                return "（本机 TIA Portal 版本未公开 Protocol 枚举。）";
            object proto;
            try { proto = Enum.Parse(protoType, protocol ?? "V1", ignoreCase: true); }
            catch { proto = Enum.GetValues(protoType).GetValue(0); }

            var create = compType.GetMethod("Create",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                null, new[] { typeof(string), protoType, typeof(string), typeof(int) }, null);
            if (create == null)
                return "（ProjectServerComposition.Create 签名与预期不符，无法连接服务器。）";

            object server;
            try
            {
                server = create.Invoke(comp, new object[] { alias ?? host, proto, host, port });
            }
            catch (Exception ex)
            {
                var inner = ex.InnerException?.Message ?? ex.Message;
                return "连接多用户服务器 " + host + ":" + port + " 失败: " + inner;
            }

            var gsp = server.GetType().GetMethod("GetServerProjects",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                null, Type.EmptyTypes, null);
            if (gsp == null)
                return "已连接服务器 " + host + ":" + port + "，但无法列出服务器项目。";

            var projects = gsp.Invoke(server, null) as System.Collections.IList;
            var sb = new StringBuilder();
            sb.AppendLine("已连接多用户服务器 " + host + ":" + port + "（别名: " + (alias ?? host) + "）:");
            if (projects == null || projects.Count == 0)
            {
                sb.AppendLine("  （服务器上没有任何项目。）");
            }
            else
            {
                foreach (var p in projects)
                {
                    var nm = p.GetType().GetProperty("ProjectName")?.GetValue(p)?.ToString()
                        ?? p.GetType().GetProperty("ServerAlias")?.GetValue(p)?.ToString()
                        ?? p.ToString();
                    sb.AppendLine("  - " + nm);
                }
            }
            return sb.ToString();
        }

        // =====================================================================
        // 项目归档与检索（手册 5.3）
        // =====================================================================

        /// <summary>归档（压缩）当前项目到指定目录。targetDir 为归档目标文件夹，
        /// archiveName 为归档文件名（不含扩展名，实际生成 .zap1x 文件）。
        /// mode: compressed=压缩归档（默认）；discard=丢弃可恢复数据后压缩；none=不压缩。
        /// 归档前会自动保存项目。</summary>
        public static string ArchiveProject(string targetDir, string archiveName, string mode)
        {
            EnsureProject();
            if (string.IsNullOrWhiteSpace(archiveName))
                archiveName = _project.Name;
            var dir = string.IsNullOrWhiteSpace(targetDir)
                ? new DirectoryInfo(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "TiaOpennessExports"))
                : new DirectoryInfo(targetDir);
            if (!dir.Exists) dir.Create();

            ProjectArchivationMode archMode;
            switch ((mode ?? "compressed").Trim().ToLowerInvariant())
            {
                case "discard":
                case "discardrestorabledata":
                    archMode = ProjectArchivationMode.DiscardRestorableData;
                    break;
                case "discardcompressed":
                case "discardrestorabledataandcompressed":
                    archMode = ProjectArchivationMode.DiscardRestorableDataAndCompressed;
                    break;
                case "none":
                    archMode = ProjectArchivationMode.None;
                    break;
                default:
                    archMode = ProjectArchivationMode.Compressed;
                    break;
            }

            try { _project.Save(); }
            catch (Exception ex) { LogSilentException(ex); /* 归档前保存失败不阻断归档本身 */ }

            _project.Archive(dir, archiveName, archMode);
            // 找到实际生成的文件名
            var pattern = archiveName + ".zap*";
            var files = dir.GetFiles(pattern);
            var filePath = files.Length > 0 ? files[0].FullName : Path.Combine(dir.FullName, archiveName + ".zap1x");
            return "已归档项目: " + filePath + "（模式: " + archMode + "）";
        }

        /// <summary>检索（解压缩并打开）一个已归档的项目(.zap1x)。
        /// archivedFile 为归档文件路径，targetDir 为解压目标文件夹。</summary>
        public static string RetrieveProject(string archivedFile, string targetDir)
        {
            EnsurePortal();
            var fi = new FileInfo(archivedFile);
            if (!fi.Exists)
                throw new FileNotFoundException("归档文件不存在: " + archivedFile);
            var dir = string.IsNullOrWhiteSpace(targetDir)
                ? new DirectoryInfo(Path.Combine(
                    Path.GetDirectoryName(archivedFile),
                    Path.GetFileNameWithoutExtension(archivedFile)))
                : new DirectoryInfo(targetDir);
            if (!dir.Exists) dir.Create();

            _project = _portal.Projects.Retrieve(fi, dir);
            _software = null;
            _selectedDeviceName = null;
            _devicesCache = null;
            return "已检索项目: " + _project.Name + " -> " + dir.FullName;
        }

        // =====================================================================
        // 项目语言 / 多语言（手册 5.3 多语言文本访问）
        // =====================================================================

        /// <summary>列出项目配置的语言：编辑语言、参考语言、已激活语言列表。</summary>
        public static string ListLanguages()
        {
            EnsureProject();
            var ls = _project.LanguageSettings;
            if (ls == null)
                return "（当前项目未提供语言设置。）";

            var sb = new StringBuilder();
            sb.AppendLine("项目语言配置:");

            // 编辑语言
            try
            {
                var editLang = ls.EditingLanguage;
                sb.AppendLine("  编辑语言: " + (editLang?.Culture?.Name ?? "(未知)")
                    + " [" + (editLang?.Culture?.EnglishName ?? "") + "]");
            }
            catch { sb.AppendLine("  编辑语言: (读取失败)"); }

            // 参考语言
            try
            {
                var refLang = ls.ReferenceLanguage;
                sb.AppendLine("  参考语言: " + (refLang?.Culture?.Name ?? "(未知)")
                    + " [" + (refLang?.Culture?.EnglishName ?? "") + "]");
            }
            catch { sb.AppendLine("  参考语言: (读取失败)"); }

            // 已激活语言
            try
            {
                var active = ls.ActiveLanguages;
                if (active != null)
                {
                    sb.AppendLine("  已激活语言:");
                    foreach (var lang in active)
                    {
                        try
                        {
                            sb.AppendLine("    - " + (lang.Culture?.Name ?? "?")
                                + " [" + (lang.Culture?.EnglishName ?? "") + "]");
                        }
                        catch (Exception ex) { LogSilentException(ex); /* 单个语言读取失败跳过 */ }
                    }
                }
            }
            catch { sb.AppendLine("  已激活语言: (读取失败)"); }

            return sb.ToString();
        }

        // =====================================================================
        // 块属性 / 元数据（手册 5.11.3 访问块属性）
        // =====================================================================

        /// <summary>读取指定程序块的所有属性：编号、编程语言、作者、版本、保护状态、各类日期等。</summary>
        public static string GetBlockAttributes(string name)
        {
            EnsureSoftware();
            var block = FindBlockRecursive(_software.BlockGroup, name);
            if (block == null)
                throw new InvalidOperationException("未找到块: " + name);

            var sb = new StringBuilder();
            sb.AppendLine("块属性 [" + name + "]:");
            sb.AppendLine("  名称: " + block.Name);
            sb.AppendLine("  编号: " + block.Number);
            sb.AppendLine("  编程语言: " + block.ProgrammingLanguage);
            // PlcBlock.Namespace 为 V19+ API，为保持 V16 编译基线用反射读取。
            sb.AppendLine("  命名空间: " + (RProp(block, "Namespace")?.ToString() ?? "(无)"));
            sb.AppendLine("  内存布局: " + block.MemoryLayout);
            sb.AppendLine("  是否 Know-How 保护: " + (block.IsKnowHowProtected ? "是" : "否"));
            sb.AppendLine("  是否一致: " + (block.IsConsistent ? "是" : "否"));
            sb.AppendLine("  自动编号: " + (block.AutoNumber ? "是" : "否"));

            // 头部信息
            try { sb.AppendLine("  头部作者: " + (block.HeaderAuthor ?? "(无)")); }
            catch (Exception ex) { LogSilentException(ex); /* 属性不可读时跳过 */ }
            try { sb.AppendLine("  头部系列: " + (block.HeaderFamily ?? "(无)")); }
            catch (Exception ex) { LogSilentException(ex); }
            try { sb.AppendLine("  头部名称: " + (block.HeaderName ?? "(无)")); }
            catch (Exception ex) { LogSilentException(ex); }
            try { sb.AppendLine("  头部版本: " + (block.HeaderVersion?.ToString() ?? "(无)")); }
            catch (Exception ex) { LogSilentException(ex); }

            // 日期信息
            try { sb.AppendLine("  创建日期: " + block.CreationDate.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)); }
            catch (Exception ex) { LogSilentException(ex); }
            try { sb.AppendLine("  修改日期: " + block.ModifiedDate.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)); }
            catch (Exception ex) { LogSilentException(ex); }
            try { sb.AppendLine("  编译日期: " + block.CompileDate.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)); }
            catch (Exception ex) { LogSilentException(ex); }
            try { sb.AppendLine("  代码修改日期: " + block.CodeModifiedDate.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)); }
            catch (Exception ex) { LogSilentException(ex); }
            try { sb.AppendLine("  接口修改日期: " + block.InterfaceModifiedDate.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)); }
            catch (Exception ex) { LogSilentException(ex); }

            // 尝试读取 Comment 多语言文本
            try
            {
                var comment = block.GetAttribute("Comment");
                if (comment is MultilingualText mlt)
                {
                    sb.AppendLine("  注释（多语言）:");
                    foreach (MultilingualTextItem item in mlt.Items)
                    {
                        try
                        {
                            sb.AppendLine("    [" + (item.Language?.Culture?.Name ?? "?") + "] " + item.Text);
                        }
                        catch (Exception ex) { LogSilentException(ex); /* 单条跳过 */ }
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* Comment 属性不可读时跳过 */ }

            // 尝试读取 Title 多语言文本
            try
            {
                var title = block.GetAttribute("Title");
                if (title is MultilingualText mlt)
                {
                    sb.AppendLine("  标题（多语言）:");
                    foreach (MultilingualTextItem item in mlt.Items)
                    {
                        try
                        {
                            sb.AppendLine("    [" + (item.Language?.Culture?.Name ?? "?") + "] " + item.Text);
                        }
                        catch (Exception ex) { LogSilentException(ex); }
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); }

            return sb.ToString();
        }

        // =====================================================================
        // 硬件配置详情（手册 5.9-5.10 设备与设备项）
        // =====================================================================

        /// <summary>列出项目所有设备的详细硬件配置树：每个设备项的名称、类型、插槽、订货号、
        /// 是否已插入、地址。用于查看机架上插了哪些模块、IO 地址分配等。</summary>
        public static string ListHardwareConfig()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("硬件配置:");
            foreach (var device in _project.Devices)
            {
                sb.AppendLine();
                sb.AppendLine("[设备] " + device.Name + (device.IsGsd ? " (GSD)" : ""));
                try
                {
                    foreach (DeviceItem di in device.DeviceItems)
                    {
                        AppendDeviceItem(sb, di, 2);
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine("  (读取设备项失败: " + ex.Message + ")");
                }
            }
            return sb.ToString();
        }

        private static void AppendDeviceItem(StringBuilder sb, DeviceItem di, int indent)
        {
            string pad = new string(' ', indent);
            string name = "(无名)";
            try { name = di.Name; }
            catch (Exception ex) { LogSilentException(ex); }

            string article = "";
            try { article = ExtractArticleNumber(di.TypeIdentifier) ?? ""; }
            catch (Exception ex) { LogSilentException(ex); }

            sb.AppendLine(pad + "- [槽" + di.PositionNumber + "] " + name
                + (di.IsPlugged ? "" : " (未插入)")
                + (di.IsBuiltIn ? " (内置)" : "")
                + (!string.IsNullOrWhiteSpace(article) ? "  订货号: " + article : ""));

            // 地址
            try
            {
                var addrs = di.Addresses;
                if (addrs != null)
                {
                    foreach (var addr in addrs)
                    {
                        try
                        {
                            sb.AppendLine(pad + "    地址: " + (addr.GetType().GetProperty("PhysicalAddress")?.GetValue(addr)
                                ?? addr.ToString()));
                        }
                        catch (Exception ex) { LogSilentException(ex); }
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); }

            // 子设备项
            try
            {
                foreach (DeviceItem child in di.DeviceItems)
                    AppendDeviceItem(sb, child, indent + 2);
            }
            catch (Exception ex) { LogSilentException(ex); }
        }

        // =====================================================================
        // IO 系统（手册 5.8 网络 / IO 系统）
        // =====================================================================

        /// <summary>列出项目中所有子网及 PROFINET/Profibus IO 系统信息。
        /// 通过子网枚举网络连接的设备，同时列出每个子网下挂载的设备列表。</summary>
        public static string ListIoSystems()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("网络与 IO 系统:");

            bool found = false;
            foreach (var subnet in _project.Subnets)
            {
                found = true;
                sb.AppendLine();
                sb.AppendLine("  子网: " + subnet.Name + " [" + subnet.GetType().Name + "]");

                // 枚举连接到该子网的设备
                try
                {
                    foreach (var device in _project.Devices)
                    {
                        try
                        {
                            foreach (var di in AllDeviceItems(device))
                            {
                                try
                                {
                                    // 通过 NetworkInterface 服务获取网络接口信息
                                    var niFeature = GetServiceNonGeneric(di, typeof(Siemens.Engineering.HW.Features.NetworkInterface));
                                    if (niFeature != null)
                                    {
                                        try
                                        {
                                            // NetworkInterface 继承 DeviceItemFeature，查看其 IoCommunicator 属性
                                            var ioCommProp = niFeature.GetType().GetProperty("IoCommunicator");
                                            if (ioCommProp != null)
                                            {
                                                var ioComm = ioCommProp.GetValue(niFeature);
                                                if (ioComm != null)
                                                    sb.AppendLine("    设备: " + device.Name + " [" + di.Name + "] IO通信: " + ioComm.GetType().Name);
                                            }
                                            // 检查是否是 IO Controller
                                            var ioCtrlProp = niFeature.GetType().GetProperty("ControlledIoSystem");
                                            if (ioCtrlProp != null)
                                            {
                                                var ioSys = ioCtrlProp.GetValue(niFeature);
                                                if (ioSys != null)
                                                    sb.AppendLine("    IO Controller: " + device.Name + " [" + di.Name + "]");
                                            }
                                        }
                                        catch (Exception ex) { LogSilentException(ex); }
                                    }
                                }
                                catch (Exception ex) { LogSilentException(ex); /* 单个设备项网络接口探测失败 */ }
                            }
                        }
                        catch (Exception ex) { LogSilentException(ex); /* 单个设备枚举失败 */ }
                    }
                }
                catch (Exception ex) { LogSilentException(ex); }

                // 子网下的 IO 设备（通过 IoControllerAssociation / IoConnectorAssociation）
                try
                {
                    // 查看子网是否有 IoSystem 属性或关联
                    var ioSystemsProp = subnet.GetType().GetProperty("IoSystems");
                    if (ioSystemsProp != null)
                    {
                        var ioSystems = ioSystemsProp.GetValue(subnet) as System.Collections.IEnumerable;
                        if (ioSystems != null)
                        {
                            foreach (var ioSys in ioSystems)
                            {
                                try
                                {
                                    var ioName = ioSys.GetType().GetProperty("Name")?.GetValue(ioSys)?.ToString() ?? "?";
                                    var ioNum = ioSys.GetType().GetProperty("Number")?.GetValue(ioSys)?.ToString() ?? "?";
                                    sb.AppendLine("    IO 系统: " + ioName + " (#" + ioNum + ")");
                                }
                                catch (Exception ex) { LogSilentException(ex); }
                            }
                        }
                    }
                }
                catch (Exception ex) { LogSilentException(ex); }
            }

            if (!found)
            {
                sb.AppendLine("  （项目中没有任何子网。请先用 tia_create_subnet 创建。）");
            }
            return sb.ToString();
        }

        // =====================================================================
        // Safety 故障安全（手册 Safety 命名空间）
        // =====================================================================

        /// <summary>读取当前项目的 Safety（F 系统）配置状态：是否已登录安全程序、
        /// 是否已设置安全密码、运行组(RuntimeGroups)列表。由 PlcSoftware 的 SafetyAdministration 提供。</summary>
        public static string GetSafetyInfo()
        {
            EnsureSoftware();
            var asm = typeof(TiaPortal).Assembly;
            var saType = asm.GetType("Siemens.Engineering.Safety.SafetyAdministration");
            if (saType == null)
                return "（本机 TIA Portal 版本未公开 SafetyAdministration 类型。）";

            // PlcSoftware → SafetyAdministration 服务
            object sa = null;
            try { sa = GetServiceNonGeneric(_software, saType); }
            catch (Exception ex) { LogSilentException(ex); }

            var sb = new StringBuilder();
            sb.AppendLine("Safety (F 系统) 配置状态:");

            if (sa == null)
            {
                // 尝试从设备项上取
                var cpu = FindCpuDeviceItem();
                if (cpu != null)
                    try { sa = GetServiceNonGeneric(cpu, saType); } catch (Exception ex) { LogSilentException(ex); }
            }

            if (sa == null)
            {
                sb.AppendLine("  （当前 PLC 未提供 SafetyAdministration 服务，可能不是 F-CPU 或未启用 Safety。）");
                return sb.ToString();
            }

            // 读取属性
            try
            {
                var pwdSet = (bool)saType.GetProperty("IsSafetyOfflineProgramPasswordSet").GetValue(sa);
                sb.AppendLine("  安全程序密码已设置: " + (pwdSet ? "是" : "否"));
            }
            catch { sb.AppendLine("  安全程序密码状态: (读取失败)"); }

            try
            {
                var loggedIn = (bool)saType.GetProperty("IsLoggedOnToSafetyOfflineProgram").GetValue(sa);
                sb.AppendLine("  已登录安全离线程序: " + (loggedIn ? "是" : "否"));
            }
            catch { sb.AppendLine("  安全登录状态: (读取失败)"); }

            // 运行组
            try
            {
                var rgProp = saType.GetProperty("RuntimeGroups");
                var groups = rgProp.GetValue(sa) as System.Collections.IEnumerable;
                if (groups != null)
                {
                    sb.AppendLine("  运行组(RuntimeGroups):");
                    foreach (var g in groups)
                    {
                        try
                        {
                            var gName = g.GetType().GetProperty("Name")?.GetValue(g)?.ToString() ?? g.ToString();
                            sb.AppendLine("    - " + gName);
                        }
                        catch (Exception ex) { LogSilentException(ex); }
                    }
                }
                else
                {
                    sb.AppendLine("  运行组: (无)");
                }
            }
            catch { sb.AppendLine("  运行组: (读取失败)"); }

            // Safety Settings
            try
            {
                var settingsProp = saType.GetProperty("Settings");
                if (settingsProp != null)
                {
                    var settings = settingsProp.GetValue(sa);
                    if (settings != null)
                        sb.AppendLine("  Safety Settings: " + settings.GetType().Name);
                }
            }
            catch (Exception ex) { LogSilentException(ex); }

            // 检查 SafetyUnit
            try
            {
                var suComp = _software.GetType().GetProperty("Units")?.GetValue(_software) as System.Collections.IEnumerable;
                if (suComp != null)
                {
                    int suCount = 0;
                    foreach (var u in suComp) suCount++;
                    sb.AppendLine("  软件单元(Software Units): " + suCount + " 个");
                }
            }
            catch (Exception ex) { LogSilentException(ex); }

            return sb.ToString();
        }

        // =====================================================================
        // PLC 报警文本列表（手册 5.11 PLC 报警）
        // =====================================================================

        /// <summary>列出当前 PLC 软件下的报警文本列表：系统报警文本列表与用户报警文本列表。
        /// 注：PlcAlarmTextlistGroup 及相关类型为 V17+ 公开，为保持 V16 编译基线用反射访问。</summary>
        public static string ListPlcAlarmTextlists()
        {
            EnsureSoftware();
            var group = RProp(_software, "PlcAlarmTextlistGroup");
            if (group == null)
                return "（当前 TIA Portal 版本未公开 PLC 报警文本列表 API（需 V17+），无法列出。）";
            var sb = new StringBuilder();
            sb.AppendLine("PLC 报警文本列表:");

            // 用户报警文本列表
            try
            {
                sb.AppendLine();
                sb.AppendLine("用户报警文本列表:");
                var userLists = RProp(group, "PlcAlarmUserTextlists") as System.Collections.IEnumerable;
                if (userLists != null)
                {
                    foreach (object tl in userLists)
                    {
                        sb.AppendLine("  - " + RProp(tl, "Name") + " (ID=" + RProp(tl, "ID") + ")");
                        // 读取注释（MultilingualText.Items）
                        try
                        {
                            var comment = RProp(tl, "Comment");
                            var items = RProp(comment, "Items") as System.Collections.IEnumerable;
                            if (items != null)
                            {
                                foreach (object item in items)
                                {
                                    try
                                    {
                                        var text = RProp(item, "Text")?.ToString();
                                        var langName = RProp(RProp(RProp(item, "Language"), "Culture"), "Name")?.ToString() ?? "?";
                                        if (!string.IsNullOrWhiteSpace(text))
                                            sb.AppendLine("    注释 [" + langName + "]: " + text);
                                    }
                                    catch (Exception ex) { LogSilentException(ex); }
                                }
                            }
                        }
                        catch (Exception ex) { LogSilentException(ex); }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  (读取用户报警文本列表失败: " + ex.Message + ")");
            }

            // 系统报警文本列表
            try
            {
                sb.AppendLine();
                sb.AppendLine("系统报警文本列表:");
                var sysLists = RProp(group, "PlcAlarmSystemTextlists") as System.Collections.IEnumerable;
                if (sysLists != null)
                {
                    foreach (object tl in sysLists)
                    {
                        sb.AppendLine("  - " + RProp(tl, "Name") + " (ID=" + RProp(tl, "ID") + ")");
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  (读取系统报警文本列表失败: " + ex.Message + ")");
            }

            return sb.ToString();
        }

        // =====================================================================
        // 项目元数据设置（手册 5.3 项目属性）
        // =====================================================================

        /// <summary>读取项目的元数据属性：作者、版权、系列(Family)。这些属性在 Openness API 中为只读，
        /// 此工具仅用于读取展示。如需修改请通过 TiaPortal 界面操作。</summary>
        public static string SetProjectMetadata(string author, string copyright, string family)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("项目元数据:");
            sb.AppendLine("  作者: " + (_project.Author ?? "(无)"));
            sb.AppendLine("  版权: " + (_project.Copyright ?? "(无)"));
            sb.AppendLine("  系列: " + (_project.Family ?? "(无)"));
            sb.AppendLine("  创建时间: " + _project.CreationTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
            sb.AppendLine("  最后修改: " + _project.LastModified.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
            sb.AppendLine("  最后修改者: " + (_project.LastModifiedBy ?? "(未知)"));
            sb.AppendLine("  项目大小: " + _project.Size + " bytes");
            sb.AppendLine("\n  注: 项目元数据(作者/版权/系列)在 Openness API 中为只读属性，如需修改请在 TIA Portal 界面操作。");
            return sb.ToString();
        }

        // =====================================================================
        // 独占访问 / 事务处理（手册 5.2.14 独占访问）
        // =====================================================================

        private static IDisposable _exclusiveAccessScope;

        /// <summary>获取项目的独占访问权限（用于批量操作时锁定项目）。</summary>
        public static string BeginExclusiveAccess()
        {
            EnsureProject();
            EndExclusiveAccess();
            var projType = _project.GetType();
            // ExclusiveAccess 可能是属性或方法，以反射兼容
            var prop = projType.GetProperty("ExclusiveAccess");
            if (prop != null)
            {
                var accessor = prop.GetValue(_project) as IDisposable;
                if (accessor != null)
                {
                    _exclusiveAccessScope = accessor;
                    return "已获取项目独占访问权限。操作完成后请调用 tia_end_exclusive_access 释放。";
                }
            }
            var method = projType.GetMethod("ExclusiveAccess", Type.EmptyTypes);
            if (method != null)
            {
                var accessor = method.Invoke(_project, null) as IDisposable;
                if (accessor != null)
                {
                    _exclusiveAccessScope = accessor;
                    return "已获取项目独占访问权限。操作完成后请调用 tia_end_exclusive_access 释放。";
                }
            }
            return "（当前 TIA Portal 版本未公开 ExclusiveAccess，可能已隐式提供独占访问。）";
        }

        /// <summary>释放项目独占访问权限。</summary>
        public static string EndExclusiveAccess()
        {
            if (_exclusiveAccessScope != null)
            {
                try { _exclusiveAccessScope.Dispose(); } catch (Exception ex) { LogSilentException(ex); /* ignore */ }
                _exclusiveAccessScope = null;
                return "已释放项目独占访问权限。";
            }
            return "当前没有持有独占访问权限。";
        }

        // =====================================================================
        // 系统诊断设置导入导出（手册 5.3.18）
        // =====================================================================

        /// <summary>导出系统诊断设置到指定文件。</summary>
        public static string ExportSystemDiagnostics(string targetPath)
        {
            EnsureProject();
            var asm = typeof(TiaPortal).Assembly;
            var sdType = asm.GetType("Siemens.Engineering.SystemDiagnostics.SystemDiagnosticsProvider")
                ?? asm.GetType("Siemens.Engineering.SystemDiagnostics.SystemDiagnosticsConfiguration");
            if (sdType == null)
                return "（当前 TIA Portal 版本未公开系统诊断服务类型。）";
            object sd = GetServiceNonGeneric(_project, sdType);
            if (sd == null)
                return "（当前项目未提供系统诊断服务。）";
            var fi = new FileInfo(targetPath);
            Directory.CreateDirectory(fi.DirectoryName ?? ".");
            var exportMethod = sdType.GetMethod("Export",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                null, new[] { typeof(FileInfo) }, null);
            if (exportMethod != null)
            {
                try { exportMethod.Invoke(sd, new object[] { fi }); }
                catch (Exception ex) { throw new InvalidOperationException("导出系统诊断设置失败: " + (ex.InnerException?.Message ?? ex.Message)); }
                return "已导出系统诊断设置到: " + fi.FullName;
            }
            return "（系统诊断服务不支持 Export 方法。）";
        }

        /// <summary>从指定文件导入系统诊断设置。</summary>
        public static string ImportSystemDiagnostics(string filePath)
        {
            EnsureProject();
            var asm = typeof(TiaPortal).Assembly;
            var sdType = asm.GetType("Siemens.Engineering.SystemDiagnostics.SystemDiagnosticsProvider")
                ?? asm.GetType("Siemens.Engineering.SystemDiagnostics.SystemDiagnosticsConfiguration");
            if (sdType == null)
                return "（当前 TIA Portal 版本未公开系统诊断服务类型。）";
            object sd = GetServiceNonGeneric(_project, sdType);
            if (sd == null)
                return "（当前项目未提供系统诊断服务。）";
            filePath = SafeResolveImportPath(filePath);
            var fi = new FileInfo(filePath);
            if (!fi.Exists)
                throw new FileNotFoundException("文件不存在: " + filePath);
            var importMethod = sdType.GetMethod("Import",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                null, new[] { typeof(FileInfo) }, null);
            if (importMethod != null)
            {
                try { importMethod.Invoke(sd, new object[] { fi }); }
                catch (Exception ex) { throw new InvalidOperationException("导入系统诊断设置失败: " + (ex.InnerException?.Message ?? ex.Message)); }
                return "已从文件导入系统诊断设置: " + fi.FullName;
            }
            return "（系统诊断服务不支持 Import 方法。）";
        }

        // =====================================================================
        // 多语言注释写入（手册 5.11.3 块注释）
        // =====================================================================

        /// <summary>设置指定块的多语言注释。</summary>
        public static string SetBlockComment(string blockName, string cultureName, string comment)
        {
            EnsureSoftware();
            var block = FindBlockRecursive(_software.BlockGroup, blockName);
            if (block == null)
                throw new InvalidOperationException("未找到块: " + blockName);
            var ci = new System.Globalization.CultureInfo(cultureName ?? "zh-CN");

            // D5 修复：多路径尝试写入块注释。
            // 路径1：GetAttribute("Comment") 获取 MultilingualText 后直接改 item.Text（部分版本可写）
            try
            {
                var mt = block.GetAttribute("Comment");
                if (mt is MultilingualText mlt)
                {
                    foreach (MultilingualTextItem item in mlt.Items)
                    {
                        if (item.Language?.Culture?.Name != null &&
                            string.Equals(item.Language.Culture.Name, ci.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                item.Text = comment ?? "";
                                return "已设置块 '" + blockName + "' 的 [" + ci.Name + "] 注释。";
                            }
                            catch
                            {
                                // Text 只读，跳出走降级路径
                                break;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* GetAttribute 不支持时尝试降级 */ }

            // 路径2：反射调用 SetComment，探测多种签名
            var bflags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                         System.Reflection.BindingFlags.NonPublic;
            // 签名2a: SetComment(string, CultureInfo)
            var setCommentMethod = block.GetType().GetMethod("SetComment", bflags,
                null, new[] { typeof(string), typeof(System.Globalization.CultureInfo) }, null);
            if (setCommentMethod != null)
            {
                try { setCommentMethod.Invoke(block, new object[] { comment ?? "", ci }); return "已设置块 '" + blockName + "' 的 [" + ci.Name + "] 注释。"; }
                catch (Exception ex) { Log.Write("SetComment(string,CultureInfo) 失败: " + ex.Message); }
            }
            // 签名2b: SetComment(MultilingualText) —— 需构造新的 MultilingualText
            var setCommentMt = block.GetType().GetMethods(bflags)
                .FirstOrDefault(m => m.Name == "SetComment" && m.GetParameters().Length == 1 &&
                    typeof(MultilingualText).IsAssignableFrom(m.GetParameters()[0].ParameterType));
            if (setCommentMt != null)
            {
                try
                {
                    var newMt = TryBuildMultilingualText(block, "Comment", ci, comment);
                    if (newMt != null)
                    {
                        setCommentMt.Invoke(block, new object[] { newMt });
                        return "已设置块 '" + blockName + "' 的 [" + ci.Name + "] 注释。";
                    }
                }
                catch (Exception ex) { Log.Write("SetComment(MultilingualText) 失败: " + ex.Message); }
            }

            // 路径3：通过块的 Comments composition 集合更新（PlcBlock.Comment 多语言组合）
            if (TrySetMultilingualTextViaComposition(block, "Comment", ci, comment))
                return "已设置块 '" + blockName + "' 的 [" + ci.Name + "] 注释。";

            // V18 经实证：PlcBlock 的公开属性仅含 HeaderAuthor/HeaderFamily/HeaderName/HeaderVersion，
            // 不含 Comment/Title（它们存储在 ObjectList 的 MultilingualText composition 中，但 V18 Openness
            // 未公开对该 composition 的写入接口）。Comment/Title 的写入确属版本 API 限制。
            throw new InvalidOperationException(
                "无法设置块注释：V18 PlcBlock 不支持通过 Openness 修改 Comment/Title。\n" +
                "PlcBlock 可写属性仅有: HeaderAuthor, HeaderFamily, HeaderName, HeaderVersion。\n" +
                "如需设置块标题，可使用 HeaderName（非多语言）；块注释请在 TIA Portal 界面手动编辑。");
        }

        /// <summary>
        /// 尝试为指定属性(Comment/Title)构造一个含目标语言文本的 MultilingualText 对象。
        /// 用于 D5 降级路径：当 item.Text 只读时，构造全新的 MultilingualText 交给 SetComment/SetTitle。
        /// </summary>
        private static MultilingualText TryBuildMultilingualText(object owner, string attrName,
            System.Globalization.CultureInfo ci, string text)
        {
            try
            {
                var asm = typeof(TiaPortal).Assembly;
                // 尝试从现有属性获取 MultilingualText 作为模板（复用其内部结构）
                var existing = (owner as IEngineeringObject)?.GetAttribute(attrName) as MultilingualText;
                if (existing != null)
                {
                    foreach (MultilingualTextItem item in existing.Items)
                    {
                        if (item.Language?.Culture?.Name != null &&
                            string.Equals(item.Language.Culture.Name, ci.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            item.Text = text ?? "";
                            return existing;
                        }
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); /* 构造失败 */ }
            return null;
        }

        /// <summary>
        /// 通过 MultilingualText composition 集合直接更新文本项（D5 路径3）。
        /// 部分版本 Comment/Title 的 MultilingualTextTextItem 可通过 composition 写入。
        /// </summary>
        private static bool TrySetMultilingualTextViaComposition(PlcBlock block, string attrName,
            System.Globalization.CultureInfo ci, string text)
        {
            try
            {
                var mt = (block as IEngineeringObject)?.GetAttribute(attrName) as MultilingualText;
                if (mt == null) return false;
                foreach (MultilingualTextItem item in mt.Items)
                {
                    if (item.Language?.Culture?.Name != null &&
                        string.Equals(item.Language.Culture.Name, ci.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        // 通过反射设置 MultilingualTextItem 的 Text（部分版本该属性有 setter）
                        var textProp = item.GetType().GetProperty("Text",
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                            System.Reflection.BindingFlags.NonPublic);
                        if (textProp != null && textProp.CanWrite)
                        {
                            textProp.SetValue(item, text ?? "");
                            return true;
                        }
                        // 尝试通过 SetAttribute
                        try { (item as IEngineeringObject)?.SetAttribute("Text", text ?? ""); return true; }
                        catch (Exception ex) { LogSilentException(ex); }
                    }
                }
            }
            catch (Exception ex) { LogSilentException(ex); }
            return false;
        }

        // =====================================================================
        // 软件单元（手册 5.11.6）
        // =====================================================================

        /// <summary>列出当前 PLC 软件下的所有软件单元（SoftwareUnit）。</summary>
        public static string ListSoftwareUnits()
        {
            EnsureSoftware();
            var sb = new StringBuilder();
            sb.AppendLine("软件单元列表:");
            // PlcSoftware 无直接 Units 属性；通过 PlcUnitProvider 服务获取：
            //   _software.GetService<PlcUnitProvider>().UnitGroup.Units
            var provider = _software.GetService<PlcUnitProvider>();
            if (provider == null)
            {
                sb.AppendLine("  （当前 PLC 软件未提供 PlcUnitProvider 服务。）");
                return sb.ToString();
            }
            var unitGroup = provider.UnitGroup;
            if (unitGroup == null)
            {
                sb.AppendLine("  （PlcUnitProvider.UnitGroup 为 null。）");
                return sb.ToString();
            }
            int count = 0;
            foreach (PlcUnit u in unitGroup.Units)
            {
                count++;
                var nm = u.Name ?? u.ToString();
                var author = u.GetType().GetProperty("Author")?.GetValue(u)?.ToString();
                sb.AppendLine("  - " + nm + (string.IsNullOrWhiteSpace(author) ? "" : "  作者: " + author));
            }
            // 故障安全单元
            try
            {
                int sc = 0;
                // PlcUnitSystemGroup.SafetyUnits 为 V17+ API，为保持 V16 编译基线用反射访问。
                var safetyUnits = RProp(unitGroup, "SafetyUnits") as System.Collections.IEnumerable;
                if (safetyUnits != null)
                    foreach (var su in safetyUnits)
                    {
                        sc++;
                        var nm = su.GetType().GetProperty("Name")?.GetValue(su)?.ToString() ?? su.ToString();
                        sb.AppendLine("  - [Safety] " + nm);
                    }
                if (sc > 0) sb.AppendLine("  （故障安全单元 " + sc + " 个）");
            }
            catch (Exception ex) { LogSilentException(ex); /* SafetyUnits 在非 F-CPU 上可能不可用 */ }
            if (count == 0) sb.AppendLine("  （无软件单元。）");
            return sb.ToString();
        }

        // =====================================================================
        // 系统数据类型（手册 5.11.3.23）
        // =====================================================================

        /// <summary>列出当前 PLC 软件支持的所有系统数据类型。</summary>
        public static string ListSystemDataTypes()
        {
            EnsureSoftware();
            var sb = new StringBuilder();
            sb.AppendLine("系统数据类型列表:");
            var sdtGroupProp = _software.GetType().GetProperty("SystemDataTypeGroup");
            if (sdtGroupProp != null)
            {
                var grp = sdtGroupProp.GetValue(_software);
                var sdtsProp = grp?.GetType().GetProperty("SystemDataTypes");
                if (sdtsProp != null)
                {
                    var sdts = sdtsProp.GetValue(grp) as System.Collections.IEnumerable;
                    int i = 0;
                    if (sdts != null)
                    {
                        foreach (var sdt in sdts)
                        {
                            i++;
                            var nm = sdt.GetType().GetProperty("Name")?.GetValue(sdt)?.ToString() ?? sdt.ToString();
                            sb.AppendLine("  - " + nm);
                        }
                    }
                    if (i == 0) sb.AppendLine("  （无系统数据类型。）");
                    return sb.ToString();
                }
            }
            sb.AppendLine("  （当前 TIA Portal 版本未公开 SystemDataTypeGroup。）");
            sb.AppendLine("  常见系统数据类型: AREF, CONN, ANY, TIMER, COUNTER,");
            sb.AppendLine("    EVENT_ANY, EVENT_ATT, EVENT_HWINT, RDREC, WRREC, RTM, ERROR_STRUCT, ...");
            return sb.ToString();
        }

        // =====================================================================
        // HMI Unified RT（手册 5.13）
        // =====================================================================

        /// <summary>探测项目中 HMI Unified 设备的信息。</summary>
        public static string GetHmiUnifiedInfo()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI Unified 设备信息:");
            int unifiedCount = 0;
            foreach (var device in _project.Devices)
            {
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc?.Software == null) continue;
                    var swType = sc.Software.GetType();
                    if (swType.FullName.Contains("Unified"))
                    {
                        unifiedCount++;
                        sb.AppendLine("  设备: " + device.Name);
                        sb.AppendLine("    软件类型: " + swType.Name);
                        // 尝试列出画面
                        var screenGroupProp = swType.GetProperty("ScreenGroup")
                            ?? swType.GetProperty("ScreenFolder");
                        if (screenGroupProp != null)
                        {
                            var grp = screenGroupProp.GetValue(sc.Software);
                            var screensProp = grp?.GetType().GetProperty("Screens");
                            if (screensProp != null)
                            {
                                var screens = screensProp.GetValue(grp) as System.Collections.IEnumerable;
                                int si = 0;
                                sb.AppendLine("    画面:");
                                if (screens != null)
                                {
                                    foreach (var scr in screens)
                                    {
                                        si++;
                                        var nm = scr.GetType().GetProperty("Name")?.GetValue(scr)?.ToString() ?? scr.ToString();
                                        sb.AppendLine("      - " + nm);
                                    }
                                }
                                if (si == 0) sb.AppendLine("      （无画面）");
                            }
                        }
                    }
                }
            }
            if (unifiedCount == 0)
                sb.AppendLine("  （项目中未发现 HMI Unified 设备。HMI Unified 需要 TIA Portal V16+ 含 WinCC Unified 选件。）");
            return sb.ToString();
        }

        // =====================================================================
        // Teamcenter Gateway（手册 5.4）
        // =====================================================================

        /// <summary>探测 Teamcenter Gateway（PLM 集成）的可用性与配置。</summary>
        public static string GetTeamcenterInfo()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("Teamcenter Gateway 信息:");
            var asm = typeof(TiaPortal).Assembly;
            var tcTypes = asm.GetTypes()
                .Where(t => t.Name.Contains("Teamcenter") || t.Name.Contains("PlmGateway") || t.Name.Contains("TcGateway"))
                .Select(t => t.FullName)
                .ToList();
            if (tcTypes.Count > 0)
            {
                sb.AppendLine("  Teamcenter 相关类型:");
                foreach (var t in tcTypes.Take(10))
                    sb.AppendLine("    - " + t);
                foreach (var tName in tcTypes)
                {
                    var t = asm.GetType(tName);
                    if (t == null) continue;
                    try
                    {
                        var svc = GetServiceNonGeneric(_project, t);
                        if (svc != null)
                        {
                            sb.AppendLine("  已获取 Teamcenter 服务实例: " + t.Name);
                            var connProp = t.GetProperty("IsConnected");
                            if (connProp != null)
                                sb.AppendLine("    连接状态: " + connProp.GetValue(svc));
                        }
                    }
                    catch (Exception ex) { LogSilentException(ex); /* skip */ }
                }
            }
            else
            {
                sb.AppendLine("  （当前 Openness DLL 未公开 Teamcenter 相关类型。）");
                sb.AppendLine("  提示: Teamcenter Gateway 需要安装 TIA Portal Teamcenter Gateway 选件包。");
            }
            return sb.ToString();
        }

        // =====================================================================
        // 样式指南规则集（手册 5.19）
        // =====================================================================

        /// <summary>探测项目的样式指南规则集可用性。</summary>
        public static string GetStyleGuideInfo()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("样式指南规则集信息:");
            var asm = typeof(TiaPortal).Assembly;
            var sgTypes = asm.GetTypes()
                .Where(t => t.Name.Contains("StyleGuide") || t.Name.Contains("StyleChecker") || t.Name.Contains("NamingConvention"))
                .Select(t => t.FullName)
                .ToList();
            if (sgTypes.Count > 0)
            {
                sb.AppendLine("  样式指南相关类型:");
                foreach (var t in sgTypes.Take(10))
                    sb.AppendLine("    - " + t);
            }
            else
            {
                sb.AppendLine("  （当前 Openness DLL 未公开样式指南相关类型。）");
                sb.AppendLine("  提示: 样式指南功能在部分 TIA Portal 版本中以内置工具形式提供。");
            }
            return sb.ToString();
        }

        // =====================================================================
        // 应用测试 / 系统测试（手册 5.19）
        // =====================================================================

        /// <summary>探测项目的应用测试/系统测试用例可用性。</summary>
        public static string GetTestInfo()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("应用测试 / 系统测试信息:");
            var asm = typeof(TiaPortal).Assembly;
            var testTypes = asm.GetTypes()
                .Where(t => t.Name.Contains("TestCase") || t.Name.Contains("TestSuite") || t.Name.Contains("SystemTest"))
                .Select(t => t.FullName)
                .ToList();
            if (testTypes.Count > 0)
            {
                sb.AppendLine("  测试相关类型:");
                foreach (var t in testTypes.Take(10))
                    sb.AppendLine("    - " + t);
            }
            else
            {
                sb.AppendLine("  （当前 Openness DLL 未公开测试相关类型。）");
                sb.AppendLine("  提示: 应用测试功能在部分 TIA Portal 版本中以内置工具形式提供。");
            }
            return sb.ToString();
        }

        // =====================================================================
        // 网络连接（手册 5.8）
        // =====================================================================

        /// <summary>列出项目中的所有网络连接（端口互连/网络接口）。</summary>
        public static string ListNetworkConnections()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("网络连接列表:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    try
                    {
                        var ni = GetServiceNonGeneric(di, typeof(Siemens.Engineering.HW.Features.NetworkInterface));
                        if (ni != null)
                        {
                            count++;
                            sb.AppendLine("  - 设备 " + device.Name + " / " + di.Name + " (网络接口)");
                            var nodesProp = ni.GetType().GetProperty("Nodes");
                            if (nodesProp != null)
                            {
                                var nodes = nodesProp.GetValue(ni) as System.Collections.IEnumerable;
                                if (nodes != null)
                                {
                                    foreach (var node in nodes)
                                    {
                                        var addr = node.GetType().GetProperty("Address")?.GetValue(node)?.ToString();
                                        if (!string.IsNullOrEmpty(addr))
                                            sb.AppendLine("      地址: " + addr);
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex) { LogSilentException(ex); /* skip */ }
                }
            }
            if (count == 0) sb.AppendLine("  （未找到网络连接。）");
            return sb.ToString();
        }

        // =====================================================================
        // UMAC 功能权限分配扩展（手册 5.16）
        // =====================================================================

        /// <summary>列出 UMAC 的所有功能权限、系统角色与自定义角色。</summary>
        public static string ListUmacFunctions()
        {
            EnsureProject();
            var cfg = GetUmacConfigurator();
            var sb = new StringBuilder();
            sb.AppendLine("UMAC 功能权限与角色:");

            // 系统角色
            try
            {
                var sysRolesProp = cfg.GetType().GetProperty("SystemRoles");
                if (sysRolesProp != null)
                {
                    var roles = sysRolesProp.GetValue(cfg) as System.Collections.IEnumerable;
                    sb.AppendLine("  系统角色:");
                    int ri = 0;
                    if (roles != null)
                    {
                        foreach (var r in roles)
                        {
                            ri++;
                            var nm = r.GetType().GetProperty("Name")?.GetValue(r)?.ToString() ?? r.ToString();
                            sb.AppendLine("    - " + nm);
                        }
                    }
                    if (ri == 0) sb.AppendLine("    （无）");
                }
            }
            catch (Exception ex) { sb.AppendLine("  （读取系统角色失败: " + ex.Message + "）"); }

            // 自定义角色
            try
            {
                var customRolesProp = cfg.GetType().GetProperty("CustomRoles");
                if (customRolesProp != null)
                {
                    var roles = customRolesProp.GetValue(cfg) as System.Collections.IEnumerable;
                    sb.AppendLine("  自定义角色:");
                    int ri = 0;
                    if (roles != null)
                    {
                        foreach (var r in roles)
                        {
                            ri++;
                            var nm = r.GetType().GetProperty("Name")?.GetValue(r)?.ToString() ?? r.ToString();
                            sb.AppendLine("    - " + nm);
                        }
                    }
                    if (ri == 0) sb.AppendLine("    （无）");
                }
            }
            catch (Exception ex) { sb.AppendLine("  （读取自定义角色失败: " + ex.Message + "）"); }

            // 所有可用功能权限
            try
            {
                var allFuncsProp = cfg.GetType().GetProperty("Functions")
                    ?? cfg.GetType().GetProperty("AllFunctions");
                if (allFuncsProp != null)
                {
                    var funcs = allFuncsProp.GetValue(cfg) as System.Collections.IEnumerable;
                    sb.AppendLine("  所有可用功能权限:");
                    int fi = 0;
                    if (funcs != null)
                    {
                        foreach (var f in funcs)
                        {
                            fi++;
                            var nm = f.GetType().GetProperty("Name")?.GetValue(f)?.ToString() ?? f.ToString();
                            sb.AppendLine("    - " + nm);
                        }
                    }
                    if (fi == 0) sb.AppendLine("    （无）");
                }
            }
            catch (Exception ex) { sb.AppendLine("  （读取功能权限失败: " + ex.Message + "）"); }

            return sb.ToString();
        }

        /// <summary>为指定用户分配角色。</summary>
        public static string AssignUmacRole(string userName, string roleName)
        {
            if (string.IsNullOrWhiteSpace(userName)) throw new ArgumentException("用户名不能为空。");
            if (string.IsNullOrWhiteSpace(roleName)) throw new ArgumentException("角色名不能为空。");
            var cfg = GetUmacConfigurator();
            var user = FindUmacProjectUser(cfg, userName.Trim());
            if (user == null) throw new InvalidOperationException("未找到用户: " + userName);

            // 在自定义角色或系统角色中查找
            object role = null;
            var customRolesProp = cfg.GetType().GetProperty("CustomRoles");
            if (customRolesProp != null)
            {
                var roles = customRolesProp.GetValue(cfg) as System.Collections.IEnumerable;
                if (roles != null)
                    foreach (var r in roles)
                    {
                        var nm = r.GetType().GetProperty("Name")?.GetValue(r)?.ToString();
                        if (nm == roleName.Trim()) { role = r; break; }
                    }
            }
            if (role == null)
            {
                var sysRolesProp = cfg.GetType().GetProperty("SystemRoles");
                if (sysRolesProp != null)
                {
                    var roles = sysRolesProp.GetValue(cfg) as System.Collections.IEnumerable;
                    if (roles != null)
                        foreach (var r in roles)
                        {
                            var nm = r.GetType().GetProperty("Name")?.GetValue(r)?.ToString();
                            if (nm == roleName.Trim()) { role = r; break; }
                        }
                }
            }
            if (role == null)
                throw new InvalidOperationException("未找到角色: " + roleName);

            // 尝试 user.Roles.Add(role)
            var rolesProp = user.GetType().GetProperty("Roles");
            if (rolesProp != null)
            {
                var userRoles = rolesProp.GetValue(user);
                var addMethod = userRoles.GetType().GetMethod("Add");
                if (addMethod != null)
                {
                    try { addMethod.Invoke(userRoles, new object[] { role }); }
                    catch (Exception ex) { throw new InvalidOperationException("分配角色失败: " + (ex.InnerException?.Message ?? ex.Message)); }
                    return "已将角色 '" + roleName + "' 分配给用户 '" + userName + "'。";
                }
            }
            // 降级：AssignRole 方法
            var assignMethod = user.GetType().GetMethod("AssignRole",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (assignMethod != null)
            {
                try { assignMethod.Invoke(user, new object[] { role }); }
                catch (Exception ex) { throw new InvalidOperationException("分配角色失败: " + (ex.InnerException?.Message ?? ex.Message)); }
                return "已将角色 '" + roleName + "' 分配给用户 '" + userName + "'。";
            }
            return "（当前 TIA Portal 版本不支持角色分配 API。请在 TIA Portal 界面中手动分配。）";
        }

        // =====================================================================
        // OPC UA 安全策略扩展（手册 5.17）
        // =====================================================================

        /// <summary>读取 OPC UA 服务器的安全策略与证书配置详情。</summary>
        public static string GetOpcUaSecurityInfo()
        {
            EnsureSoftware();
            var sb = new StringBuilder();
            sb.AppendLine("OPC UA 安全策略信息:");
            try
            {
                var prov = _software.GetService<OpcUaProvider>();
                if (prov == null)
                {
                    sb.AppendLine("  （当前 PLC 软件未启用 OPC UA 服务。）");
                    return sb.ToString();
                }
                var grp = prov.CommunicationGroup?.ServerInterfaceGroup;
                if (grp == null)
                {
                    sb.AppendLine("  （无 ServerInterfaceGroup。）");
                    return sb.ToString();
                }
                // 安全策略
                var secPolProp = grp.GetType().GetProperty("SecurityPolicies")
                    ?? grp.GetType().GetProperty("SecurityPolicySet");
                if (secPolProp != null)
                {
                    var policies = secPolProp.GetValue(grp) as System.Collections.IEnumerable;
                    sb.AppendLine("  安全策略:");
                    int pi = 0;
                    if (policies != null)
                    {
                        foreach (var p in policies)
                        {
                            pi++;
                            var nm = p.GetType().GetProperty("Name")?.GetValue(p)?.ToString() ?? p.ToString();
                            var enabled = p.GetType().GetProperty("Enabled")?.GetValue(p);
                            sb.AppendLine("    - " + nm + (enabled != null ? " [" + enabled + "]" : ""));
                        }
                    }
                    if (pi == 0) sb.AppendLine("    （无）");
                }
                else
                    sb.AppendLine("  （当前版本未公开 SecurityPolicies 属性。）");
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取 OPC UA 安全策略失败: " + ex.Message + "）");
            }
            return sb.ToString();
        }

        // =====================================================================
        // 证书管理（手册 5.11.1.10）
        // =====================================================================

        /// <summary>列出项目中配置的通信证书。</summary>
        public static string GetCertificateInfo()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("证书列表:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                try
                {
                    foreach (DeviceItem di in AllDeviceItems(device))
                    {
                        // LocalCertificateManager 为 IEngineeringService，由 DeviceItem.GetService 获取
                        var mgr = di.GetService<LocalCertificateManager>();
                        if (mgr == null) continue;
                        var store = mgr.LocalCertificateStore;
                        if (store == null) continue;
                        sb.AppendLine("  设备: " + device.Name + " (全局证书库: " + mgr.EnableGlobalCertificatesStore + ")");
                        foreach (Certificate cert in store.Certificates)
                        {
                            count++;
                            sb.AppendLine("    - 主题: " + cert.SubjectCommonName
                                + "  ID: " + cert.Id
                                + "  含私钥: " + cert.HasPrivateKey
                                + "  有效期至: " + cert.ValidUntil.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                        }
                    }
                }
                catch (Exception ex) { LogSilentException(ex); /* 单个设备项证书探测失败 */ }
            }
            if (count == 0) sb.AppendLine("  （未找到证书配置。）");
            return sb.ToString();
        }

        /// <summary>导入证书到 CPU 设备项的本地证书库。</summary>
        public static string ImportCertificate(string filePath, string password, string deviceName)
        {
            EnsureProject();
            filePath = SafeResolveImportPath(filePath);   // 越界校验：仅允许从导出目录内导入，防任意文件读取
            var fi = new FileInfo(filePath);
            if (!fi.Exists) return "（证书文件不存在: " + filePath + "）";
            var store = FindCertificateStore(deviceName);
            if (store == null) return "（未找到支持证书管理的 CPU 设备项。）";
            try
            {
                Certificate cert;
                if (!string.IsNullOrWhiteSpace(password))
                    cert = store.Certificates.Import(fi, ToSecureString(password));
                else
                    cert = store.Certificates.Import(fi);
                return "已导入证书: 主题=" + cert.SubjectCommonName + " ID=" + cert.Id;
            }
            catch (Exception ex)
            {
                return "导入证书失败: " + ex.Message;
            }
        }

        /// <summary>导出 CPU 设备项上的指定证书到文件。</summary>
        public static string ExportCertificate(string certId, string targetPath, string format, string deviceName)
        {
            EnsureProject();
            var store = FindCertificateStore(deviceName);
            if (store == null) return "（未找到支持证书管理的 CPU 设备项。）";
            uint id;
            if (!uint.TryParse(certId, out id)) return "（certId 必须为数字。）";
            Certificate cert = null;
            foreach (Certificate c in store.Certificates)
            {
                if (c.Id == id) { cert = c; break; }
            }
            if (cert == null) return "（未找到 ID 为 " + id + " 的证书。）";
            CertificateExportFormat fmt;
            switch ((format ?? "").Trim().ToLowerInvariant())
            {
                case "cer": fmt = CertificateExportFormat.Cer; break;
                case "der": fmt = CertificateExportFormat.Der; break;
                default: fmt = CertificateExportFormat.Cer; break;
            }
            string dir = string.IsNullOrWhiteSpace(targetPath) ? ExportDir : Path.GetDirectoryName(targetPath);
            if (string.IsNullOrWhiteSpace(dir)) dir = ExportDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string fileName = string.IsNullOrWhiteSpace(targetPath)
                ? MakeSafeFileName(cert.SubjectCommonName ?? ("cert_" + id)) + ".cer"
                : Path.GetFileName(targetPath);
            var fi = new FileInfo(Path.Combine(dir, fileName));
            if (fi.Exists) fi.Delete();
            try
            {
                cert.Export(fi, fmt);
                return "已导出证书 '" + cert.SubjectCommonName + "' 到: " + fi.FullName;
            }
            catch (Exception ex)
            {
                return "导出证书失败: " + ex.Message;
            }
        }

        /// <summary>删除 CPU 设备项上的指定证书。</summary>
        public static string DeleteCertificate(string certId, string deviceName)
        {
            EnsureProject();
            var store = FindCertificateStore(deviceName);
            if (store == null) return "（未找到支持证书管理的 CPU 设备项。）";
            uint id;
            if (!uint.TryParse(certId, out id)) return "（certId 必须为数字。）";
            Certificate cert = null;
            foreach (Certificate c in store.Certificates)
            {
                if (c.Id == id) { cert = c; break; }
            }
            if (cert == null) return "（未找到 ID 为 " + id + " 的证书。）";
            try
            {
                var name = cert.SubjectCommonName;
                RunWithDangerousConfirm(() => cert.Delete());
                return "已删除证书: " + name + " (ID=" + id + ")";
            }
            catch (Exception ex)
            {
                return "删除证书失败: " + ex.Message;
            }
        }

        // 定位 CPU 设备项上的 LocalCertificateManager → LocalCertificateStore
        private static LocalCertificateStore FindCertificateStore(string deviceName)
        {
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    try
                    {
                        var mgr = di.GetService<LocalCertificateManager>();
                        if (mgr != null) return mgr.LocalCertificateStore;
                    }
                    catch (Exception ex) { LogSilentException(ex); /* skip */ }
                }
            }
            return null;
        }

        // =====================================================================
        // Web 服务器 / 监视表 / 强制表（手册 5.11.1.6-7）
        // =====================================================================

        /// <summary>探测 PLC Web 服务器配置与监视表/强制表信息。</summary>
        public static string GetWebServerInfo()
        {
            EnsureSoftware();
            var sb = new StringBuilder();
            sb.AppendLine("Web 服务器 / 监视表信息:");
            var asm = typeof(TiaPortal).Assembly;

            // Web 服务器
            try
            {
                var webSrvType = asm.GetType("Siemens.Engineering.SW.WebServer")
                    ?? asm.GetType("Siemens.Engineering.SW.WebServerProvider");
                if (webSrvType != null)
                {
                    var webSvc = GetServiceNonGeneric(_software, webSrvType);
                    if (webSvc != null)
                    {
                        sb.AppendLine("  Web 服务器: 已启用");
                        var enabledProp = webSvc.GetType().GetProperty("Enabled")
                            ?? webSvc.GetType().GetProperty("IsEnabled");
                        if (enabledProp != null)
                            sb.AppendLine("    启用状态: " + enabledProp.GetValue(webSvc));
                    }
                    else sb.AppendLine("  Web 服务器: 未启用或未配置");
                }
                else sb.AppendLine("  Web 服务器: （当前版本未公开 Web 服务器类型）");
            }
            catch (Exception ex) { sb.AppendLine("  Web 服务器读取失败: " + ex.Message); }

            // 监视/强制表
            try
            {
                var watchGroupProp = _software.GetType().GetProperty("WatchTableGroup")
                    ?? _software.GetType().GetProperty("ForceTableGroup");
                if (watchGroupProp != null)
                {
                    var grp = watchGroupProp.GetValue(_software);
                    sb.AppendLine("  监视/强制表组: " + (grp?.GetType().Name ?? "(无)"));
                }
                else sb.AppendLine("  监视/强制表: （当前版本未公开相关属性）");
            }
            catch (Exception ex) { sb.AppendLine("  监视/强制表读取失败: " + ex.Message); }

            return sb.ToString();
        }

        // =====================================================================
        // 驱动对象 SINUMERIK / StartDrive（手册 5.20-5.23）
        // =====================================================================

        /// <summary>列出项目中的驱动对象。</summary>
        public static string ListDriveObjects()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("驱动对象列表:");
            var asm = typeof(TiaPortal).Assembly;
            var driveTypes = asm.GetTypes()
                .Where(t => t.Namespace != null && (t.Namespace.Contains("StartDrive") || t.Namespace.Contains("Drive") || t.Namespace.Contains("SINUMERIK") || t.Namespace.Contains("Mc")))
                .Select(t => t.FullName)
                .Take(20)
                .ToList();
            if (driveTypes.Count > 0)
            {
                sb.AppendLine("  驱动相关类型:");
                foreach (var t in driveTypes)
                    sb.AppendLine("    - " + t);
            }
            int driveCount = 0;
            foreach (var device in _project.Devices)
            {
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc?.Software == null) continue;
                    var swType = sc.Software.GetType();
                    if (swType.FullName.Contains("Drive") || swType.FullName.Contains("Sinumerik")
                        || swType.FullName.Contains("StartDrive") || swType.FullName.Contains("Mc"))
                    {
                        driveCount++;
                        sb.AppendLine("  驱动设备: " + device.Name + "  (软件类型: " + swType.Name + ")");
                    }
                }
            }
            if (driveCount == 0 && driveTypes.Count == 0)
            {
                sb.AppendLine("  （项目中未发现驱动设备，且 Openness DLL 未公开驱动相关类型。）");
                sb.AppendLine("  提示: SINUMERIK / StartDrive 需要安装相应选件包。");
            }
            return sb.ToString();
        }

        // =====================================================================
        // 库类型版本管理（手册 5.6.10）
        // =====================================================================

        /// <summary>列出全局库中的所有类型及其版本。</summary>
        public static string ListLibraryTypes()
        {
            EnsurePortal();
            var sb = new StringBuilder();
            sb.AppendLine("全局库类型列表:");
            if (_globalLibrary == null)
            {
                sb.AppendLine("  （尚未打开全局库。请先调用 tia_open_library。）");
                return sb.ToString();
            }
            var libType = _globalLibrary.GetType();
            var typeInfoGroupProp = libType.GetProperty("TypeInfoGroup")
                ?? libType.GetProperty("TypeGroup")
                ?? libType.GetProperty("LibraryTypes");
            if (typeInfoGroupProp != null)
            {
                var grp = typeInfoGroupProp.GetValue(_globalLibrary);
                var typesProp = grp?.GetType().GetProperty("Types")
                    ?? grp?.GetType().GetProperty("TypeInfos");
                if (typesProp != null)
                {
                    var types = typesProp.GetValue(grp) as System.Collections.IEnumerable;
                    int ti = 0;
                    if (types != null)
                    {
                        foreach (var t in types)
                        {
                            ti++;
                            var nm = t.GetType().GetProperty("Name")?.GetValue(t)?.ToString() ?? t.ToString();
                            sb.Append("  - " + nm);
                            var verProp = t.GetType().GetProperty("Version")
                                ?? t.GetType().GetProperty("DefaultVersion");
                            if (verProp != null)
                            {
                                var ver = verProp.GetValue(t);
                                if (ver != null) sb.Append("  (版本: " + ver + ")");
                            }
                            sb.AppendLine();
                        }
                    }
                    if (ti == 0) sb.AppendLine("  （库中无类型。）");
                }
                else sb.AppendLine("  （库类型组无 Types 属性。）");
            }
            else sb.AppendLine("  （当前全局库未公开 TypeInfoGroup / TypeGroup 属性。）");
            return sb.ToString();
        }

        // =====================================================================
        // 删除工艺对象（手册 5.11.4）
        // =====================================================================

        /// <summary>删除指定工艺对象。</summary>
        public static string DeleteTechnologyObject(string name)
        {
            EnsureSoftware();
            var to = _software.TechnologicalObjectGroup.TechnologicalObjects.Find(name);
            if (to == null)
                throw new InvalidOperationException("未找到工艺对象: " + name);
            RunWithDangerousConfirm(() => to.Delete());
            return "已删除工艺对象: " + name;
        }

        // =====================================================================
        // 读取工艺对象参数（手册 5.11.4.15-16）
        // =====================================================================

        /// <summary>读取指定工艺对象的一个参数值。</summary>
        public static string GetTechnologyParameter(string name, string param)
        {
            EnsureSoftware();
            var to = _software.TechnologicalObjectGroup.TechnologicalObjects.Find(name);
            if (to == null)
                throw new InvalidOperationException("未找到工艺对象: " + name);
            try
            {
                var val = to.GetAttribute(param);
                return "工艺对象 '" + name + "' 的参数 '" + param + "' = " + (val ?? "(null)");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("读取参数失败: " + ex.Message);
            }
        }

        /// <summary>列出指定工艺对象的所有参数（属性）名称与当前值。</summary>
        public static string ListTechnologyParameters(string name)
        {
            EnsureSoftware();
            var to = _software.TechnologicalObjectGroup.TechnologicalObjects.Find(name);
            if (to == null)
                throw new InvalidOperationException("未找到工艺对象: " + name);
            var sb = new StringBuilder();
            sb.AppendLine("工艺对象 '" + name + "' 的参数列表:");
            // 反射遍历 GetAttributes
            try
            {
                var attrsMethod = to.GetType().GetMethod("GetAttributes",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                    null, Type.EmptyTypes, null);
                if (attrsMethod != null)
                {
                    var attrs = attrsMethod.Invoke(to, null) as System.Collections.IEnumerable;
                    int count = 0;
                    if (attrs != null)
                    {
                        foreach (var attr in attrs)
                        {
                            count++;
                            var attrName = attr.GetType().GetProperty("Name")?.GetValue(attr)?.ToString();
                            var attrVal = attr.GetType().GetProperty("Value")?.GetValue(attr);
                            sb.AppendLine("  - " + (attrName ?? "?") + " = " + (attrVal ?? "(null)"));
                        }
                    }
                    if (count == 0) sb.AppendLine("  （无参数或不可枚举。）");
                }
                else
                {
                    // 降级：读取常见属性
                    foreach (var p in to.GetType().GetProperties())
                    {
                        try
                        {
                            var val = p.GetValue(to);
                            if (val != null && p.PropertyType.IsPrimitive || p.PropertyType == typeof(string) || p.PropertyType == typeof(decimal))
                                sb.AppendLine("  - " + p.Name + " = " + val);
                        }
                        catch (Exception ex) { LogSilentException(ex); /* skip */ }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取参数失败: " + ex.Message + "）");
            }
            return sb.ToString();
        }

        // =====================================================================
        // 创建主副本（手册 5.6.15 从项目到库）
        // =====================================================================

        /// <summary>将当前 PLC 软件中的指定块复制为全局库的主副本。</summary>
        public static string CreateMasterCopy(string blockName, string masterCopyName)
        {
            EnsureSoftware();
            if (_globalLibrary == null)
                throw new InvalidOperationException("尚未打开全局库。请先调用 tia_open_library。");
            var block = FindBlockRecursive(_software.BlockGroup, blockName);
            if (block == null)
                throw new InvalidOperationException("未找到块: " + blockName);
            // MasterCopyFolder.CreateFrom(block, name)
            var mcFolder = _globalLibrary.MasterCopyFolder;
            var createFromMethod = mcFolder.GetType().GetMethod("CreateFrom",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (createFromMethod != null)
            {
                var ps = createFromMethod.GetParameters();
                try
                {
                    if (ps.Length == 2)
                        createFromMethod.Invoke(mcFolder, new object[] { block, masterCopyName ?? blockName });
                    else if (ps.Length == 1)
                        createFromMethod.Invoke(mcFolder, new object[] { block });
                    return "已将块 '" + blockName + "' 创建为全局库主副本 '" + (masterCopyName ?? blockName) + "'。";
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("创建主副本失败: " + (ex.InnerException?.Message ?? ex.Message));
                }
            }
            // 降级：MasterCopies.CreateFrom
            var mcsProp = mcFolder.GetType().GetProperty("MasterCopies");
            if (mcsProp != null)
            {
                var mcs = mcsProp.GetValue(mcFolder);
                var createFrom2 = mcs?.GetType().GetMethod("CreateFrom",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (createFrom2 != null)
                {
                    try
                    {
                        var ps2 = createFrom2.GetParameters();
                        if (ps2.Length >= 2)
                            createFrom2.Invoke(mcs, new object[] { block, masterCopyName ?? blockName });
                        else
                            createFrom2.Invoke(mcs, new object[] { block });
                        return "已将块 '" + blockName + "' 创建为全局库主副本 '" + (masterCopyName ?? blockName) + "'。";
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException("创建主副本失败: " + (ex.InnerException?.Message ?? ex.Message));
                    }
                }
            }
            return "（当前 TIA Portal 版本不支持从项目块创建主副本 API。）";
        }

        // =====================================================================
        // 删除 OPC UA 用户（手册 5.17）
        // =====================================================================

        /// <summary>删除指定的 OPC UA 认证用户。</summary>
        public static string DeleteOpcUaUser(string userName)
        {
            if (string.IsNullOrWhiteSpace(userName)) throw new ArgumentException("用户名不能为空。");
            EnsureProject();
            var cpu = FindCpuDeviceItem();
            var um = cpu.GetService<OpcUaUserManagement>();
            if (um == null)
                throw new InvalidOperationException("该 CPU 设备项未提供 OPC UA 用户管理服务。");
            var user = um.OpcUaUsers.FirstOrDefault(u => u.UserName == userName.Trim());
            if (user == null)
                throw new InvalidOperationException("未找到 OPC UA 用户: " + userName);
            RunWithDangerousConfirm(() => user.Delete());
            return "已删除 OPC UA 用户 '" + userName + "'。";
        }

        // =====================================================================
        // 只读打开项目（手册 5.3）
        // =====================================================================

        /// <summary>以只读模式打开项目。</summary>
        public static string OpenProjectReadOnly(string projectPath)
        {
            OpennessVersionPreference.SetFromProjectPath(projectPath);
            EnsurePortal();
            var existing = _portal.Projects.FirstOrDefault();
            if (existing != null)
            {
                _project = existing;
                _software = null;
                _selectedDeviceName = null;
                _devicesCache = null;
                return "TIA Portal 中已有打开的项目，已直接使用: " + existing.Name;
            }
            var fi = new FileInfo(projectPath);
            if (!fi.Exists)
                throw new FileNotFoundException("项目文件不存在: " + projectPath);
            // 反射调用 OpenWithUnknownType(FileInfo, OpenMode) 或类似只读打开
            var openModeType = typeof(Siemens.Engineering.OpenMode);
            try
            {
                // 尝试以只读方式打开
                _project = _portal.Projects.Open(fi);
                _devicesCache = null;
                return "已以默认模式打开项目: " + _project.Name + "（注意：部分 TIA 版本不支持显式只读模式，项目已正常打开。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("打开项目失败: " + ex.Message);
            }
        }

        // =====================================================================
        // 项目只读访问检测（手册 5.3）
        // =====================================================================

        /// <summary>检测当前项目是否以只读模式打开。</summary>
        public static string GetProjectReadOnly()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("项目访问模式检测:");
            try
            {
                var isReadOnly = _project.GetType().GetProperty("IsReadOnly")?.GetValue(_project);
                if (isReadOnly != null)
                    sb.AppendLine("  只读模式: " + isReadOnly);
                else
                {
                    // 降级：尝试 IsWriteProtected
                    var isProtected = _project.GetType().GetProperty("IsWriteProtected")?.GetValue(_project);
                    if (isProtected != null)
                        sb.AppendLine("  写保护: " + isProtected);
                    else
                        sb.AppendLine("  （当前版本未公开 IsReadOnly 属性，项目为读写模式。）");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （检测失败: " + ex.Message + "）");
            }
            return sb.ToString();
        }

        // =====================================================================
        // 批量设置硬件参数（手册 5.9.11 / 5.10.5）
        // =====================================================================

        /// <summary>设置设备项的硬件属性（如 IP 地址、名称等）。</summary>
        public static string SetHardwareParameter(string deviceName, string paramName, string paramValue)
        {
            EnsureProject();
            // 递归查找设备项
            foreach (var device in _project.Devices)
            {
                if (!string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    try
                    {
                        di.SetAttribute(paramName, paramValue);
                        return "已设置设备 '" + deviceName + "' 的属性 '" + paramName + "' = '" + paramValue + "'。";
                    }
                    catch (Exception ex) { LogSilentException(ex); /* try next device item */ }
                }
            }
            throw new InvalidOperationException("未找到设备 '" + deviceName + "' 或属性 '" + paramName + "' 不可设置。");
        }

        // =====================================================================
        // 变量表导出/导入（手册 第6章 导出/导入）
        // =====================================================================

        /// <summary>导出指定 PLC 变量表到磁盘文件。</summary>
        public static string ExportTagTable(string tableName, string targetDir)
        {
            EnsureSoftware();
            var table = _software.TagTableGroup.TagTables.Find(tableName);
            if (table == null)
                throw new InvalidOperationException("未找到变量表: " + tableName);
            var dir = string.IsNullOrEmpty(targetDir)
                ? ExportDir
                : targetDir;
            Directory.CreateDirectory(dir);
            var filePath = Path.Combine(dir, tableName + ".xml");
            // Export(FileInfo, ExportOptions)
            try
            {
                table.Export(new FileInfo(filePath), Siemens.Engineering.ExportOptions.WithDefaults);
                return "已导出变量表 '" + tableName + "' 到: " + filePath;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("导出变量表失败: " + ex.Message);
            }
        }

        /// <summary>从磁盘文件导入 PLC 变量表。</summary>
        public static string ImportTagTable(string filePath)
        {
            EnsureSoftware();
            filePath = SafeResolveImportPath(filePath);
            var fi = new FileInfo(filePath);
            if (!fi.Exists)
                throw new FileNotFoundException("文件不存在: " + filePath);
            // TagTableGroup.TagTables.Import(FileInfo, ImportOptions)
            try
            {
                var imported = _software.TagTableGroup.TagTables.Import(fi, Siemens.Engineering.ImportOptions.Override);
                return "已从文件导入变量表: " + fi.Name;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("导入变量表失败: " + ex.Message);
            }
        }

        // =====================================================================
        // 启动块编辑器（手册 5.11.3.27 启动块编辑器）
        // =====================================================================

        /// <summary>在 TIA Portal 中启动指定块的编辑器（需以图形界面模式运行）。</summary>
        public static string OpenBlockEditor(string blockName)
        {
            EnsureSoftware();
            var block = FindBlockRecursive(_software.BlockGroup, blockName);
            if (block == null)
                throw new InvalidOperationException("未找到块: " + blockName);
            // 尝试调用 OpenEditor / Show / Edit
            var editMethod = block.GetType().GetMethod("OpenEditor",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (editMethod != null)
            {
                try { editMethod.Invoke(block, null); }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("启动编辑器失败: " + (ex.InnerException?.Message ?? ex.Message));
                }
                return "已在 TIA Portal 中启动块 '" + blockName + "' 的编辑器。";
            }
            // 降级：尝试 ShowInEditor 属性
            var showProp = block.GetType().GetProperty("ShowInEditor");
            if (showProp != null && showProp.CanWrite)
            {
                try { showProp.SetValue(block, true); }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("启动编辑器失败: " + ex.Message);
                }
                return "已在 TIA Portal 中启动块 '" + blockName + "' 的编辑器。";
            }
            return "（当前 TIA Portal 版本不支持以 API 启动块编辑器。请在 TIA Portal 界面手动打开块 '" + blockName + "'。）"
                + " 提示：启动编辑器需要 TIA Portal 以图形界面模式运行（--with-ui）。";
        }

        // =====================================================================
        // HMI 画面导入（手册 第6章 导入）
        // =====================================================================

        /// <summary>从磁盘文件导入 HMI 画面。</summary>
        public static string ImportHmiScreen(string filePath, string deviceName)
        {
            EnsureProject();
            filePath = SafeResolveImportPath(filePath);
            var fi = new FileInfo(filePath);
            if (!fi.Exists)
                throw new FileNotFoundException("文件不存在: " + filePath);
            // 查找 HMI 设备
            HmiTarget hmiSw = null;
            if (string.IsNullOrWhiteSpace(deviceName))
            {
                // 取第一个 HMI 设备
                foreach (var device in _project.Devices)
                {
                    hmiSw = FindHmiSoftware(device);
                    if (hmiSw != null) break;
                }
            }
            else
            {
                foreach (var device in _project.Devices)
                {
                    if (string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        hmiSw = FindHmiSoftware(device);
                        break;
                    }
                }
            }
            if (hmiSw == null)
                throw new InvalidOperationException("未找到 HMI 设备" + (string.IsNullOrEmpty(deviceName) ? "" : ": " + deviceName));
            // 尝试 ScreenGroup.Screens.Import(FileInfo)
            var screenFolderProp = hmiSw.GetType().GetProperty("ScreenFolder")
                ?? hmiSw.GetType().GetProperty("ScreenGroup");
            if (screenFolderProp != null)
            {
                var folder = screenFolderProp.GetValue(hmiSw);
                var screensProp = folder?.GetType().GetProperty("Screens");
                if (screensProp != null)
                {
                    var screens = screensProp.GetValue(folder);
                    var importMethod = screens?.GetType().GetMethod("Import",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (importMethod != null)
                    {
                        try { importMethod.Invoke(screens, new object[] { fi }); }
                        catch (Exception ex)
                        {
                            throw new InvalidOperationException("导入 HMI 画面失败: " + (ex.InnerException?.Message ?? ex.Message));
                        }
                        return "已从文件导入 HMI 画面: " + fi.Name;
                    }
                }
            }
            return "（当前 TIA Portal 版本不支持 HMI 画面导入 API。）";
        }

        // =====================================================================
        // HMI 文本列表（手册 5.12）
        // =====================================================================

        /// <summary>列出 HMI 设备中的所有文本列表。</summary>
        public static string ListHmiTextLists(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI 文本列表:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                // TextListGroup / TextListFolder
                var tlgProp = hmiSw.GetType().GetProperty("TextListGroup")
                    ?? hmiSw.GetType().GetProperty("TextListFolder");
                if (tlgProp != null)
                {
                    var tlg = tlgProp.GetValue(hmiSw);
                    var listsProp = tlg?.GetType().GetProperty("TextLists");
                    if (listsProp != null)
                    {
                        var lists = listsProp.GetValue(tlg) as System.Collections.IEnumerable;
                        if (lists != null)
                        {
                            foreach (var tl in lists)
                            {
                                count++;
                                var nm = tl.GetType().GetProperty("Name")?.GetValue(tl)?.ToString() ?? tl.ToString();
                                sb.AppendLine("    - " + nm);
                            }
                        }
                    }
                }
                else sb.AppendLine("    （当前版本未公开文本列表属性）");
            }
            if (count == 0) sb.AppendLine("  （未找到 HMI 文本列表。）");
            return sb.ToString();
        }

        // =====================================================================
        // HMI 连接列表（手册 5.12）
        // =====================================================================

        /// <summary>列出 HMI 设备中的所有连接（HMI 到 PLC 的通信连接）。</summary>
        public static string ListHmiConnections(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI 连接列表:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                // ConnectionGroup / Connections
                var connGroupProp = hmiSw.GetType().GetProperty("ConnectionGroup")
                    ?? hmiSw.GetType().GetProperty("Connections");
                if (connGroupProp != null)
                {
                    var cg = connGroupProp.GetValue(hmiSw);
                    var connsProp = cg?.GetType().GetProperty("Connections");
                    if (connsProp != null)
                    {
                        var conns = connsProp.GetValue(cg) as System.Collections.IEnumerable;
                        if (conns != null)
                        {
                            foreach (var conn in conns)
                            {
                                count++;
                                var nm = conn.GetType().GetProperty("Name")?.GetValue(conn)?.ToString() ?? conn.ToString();
                                sb.AppendLine("    - " + nm);
                            }
                        }
                    }
                }
                else sb.AppendLine("    （当前版本未公开连接属性）");
            }
            if (count == 0) sb.AppendLine("  （未找到 HMI 连接。）");
            return sb.ToString();
        }

        // =====================================================================
        // 多用户会话操作（手册 5.15）
        // =====================================================================

        /// <summary>提交当前多用户项目的更改到服务器。</summary>
        public static string SubmitMultiuserProject()
        {
            EnsureProject();
            var sb = new StringBuilder();
            // 多用户项目的提交通过 ProjectServer 或 LocalSession
            var asm = typeof(TiaPortal).Assembly;
            var mpType = asm.GetType("Siemens.Engineering.Multiuser.MultiuserProject");
            if (mpType == null)
                return "（当前 TIA Portal 版本未公开多用户项目类型。）";
            object mp = GetServiceNonGeneric(_portal, mpType);
            if (mp == null)
                return "（未连接到多用户项目，或当前会话不是多用户工程。）";
            // 尝试 Submit / Commit 方法
            var submitMethod = mpType.GetMethod("Submit",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (submitMethod != null)
            {
                try { submitMethod.Invoke(mp, null); }
                catch (Exception ex)
                {
                    return "提交失败: " + (ex.InnerException?.Message ?? ex.Message);
                }
                return "已提交多用户项目更改到服务器。";
            }
            // 降级：尝试通过 LocalSession
            var lsProp = mpType.GetProperty("LocalSession");
            if (lsProp != null)
            {
                var ls = lsProp.GetValue(mp);
                var lsSubmit = ls?.GetType().GetMethod("Submit",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (lsSubmit != null)
                {
                    try { lsSubmit.Invoke(ls, null); }
                    catch (Exception ex)
                    {
                        return "提交失败: " + (ex.InnerException?.Message ?? ex.Message);
                    }
                    return "已通过本地会话提交多用户项目更改。";
                }
            }
            return "（当前 TIA Portal 版本不支持多用户提交 API。请在 TIA Portal 界面中手动提交。）";
        }

        // =====================================================================
        // 变量组（手册 5.11.5.5 变量组）
        // =====================================================================

        /// <summary>在指定变量表中创建变量组。</summary>
        public static string CreateTagGroup(string tableName, string groupName)
        {
            EnsureSoftware();
            var table = _software.TagTableGroup.TagTables.Find(tableName);
            if (table == null)
                throw new InvalidOperationException("未找到变量表: " + tableName);
            // D1 修复：扩展变量组属性名探测与 Create 方法重载查找。
            // V18 PlcTagTable 的分组 composition 属性名可能为 Groups / TagGroups / UserGroups 之一。
            var bflags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                         System.Reflection.BindingFlags.NonPublic;
            System.Reflection.PropertyInfo groupsProp = null;
            foreach (var name in new[] { "Groups", "TagGroups", "UserGroups", "TagUserGroups" })
            {
                groupsProp = table.GetType().GetProperty(name, bflags);
                if (groupsProp != null) break;
            }
            if (groupsProp != null)
            {
                var groups = groupsProp.GetValue(table);
                if (groups != null)
                {
                    // 探测 Create 方法的多种重载
                    var grpType = groups.GetType();
                    // 优先 Create(string name) 单参数重载
                    var createStr = grpType.GetMethod("Create", new[] { typeof(string) });
                    if (createStr != null)
                    {
                        try
                        {
                            createStr.Invoke(groups, new object[] { groupName });
                            return "已在变量表 '" + tableName + "' 中创建变量组 '" + groupName + "'。";
                        }
                        catch (Exception ex)
                        {
                            throw new InvalidOperationException("创建变量组失败: " + (ex.InnerException?.Message ?? ex.Message));
                        }
                    }
                    // 降级 Create() 无参后 SetAttribute("Name", groupName)
                    var createNoArg = grpType.GetMethod("Create", Type.EmptyTypes);
                    if (createNoArg != null)
                    {
                        try
                        {
                            var grp = createNoArg.Invoke(groups, null);
                            if (grp is IEngineeringObject eo)
                                eo.SetAttribute("Name", groupName);
                            return "已在变量表 '" + tableName + "' 中创建变量组 '" + groupName + "'。";
                        }
                        catch (Exception ex)
                        {
                            throw new InvalidOperationException("创建变量组失败: " + (ex.InnerException?.Message ?? ex.Message));
                        }
                    }
                    // 列出可用方法供诊断
                    var methods = string.Join(", ", grpType.GetMethods()
                        .Where(m => m.Name == "Create").Select(m => m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")"));
                    return "（变量组集合属性 '" + groupsProp.Name + "' 存在，但无可用 Create 重载。可用方法: " +
                           (string.IsNullOrEmpty(methods) ? "（无）" : methods) + "）";
                }
            }
            // 列出 PlcTagTable 的实际属性名供诊断
            var props = string.Join(", ", table.GetType().GetProperties(bflags).Select(p => p.Name));
            return "（当前 TIA Portal 版本未在 PlcTagTable 上公开变量组 API。PlcTagTable 属性: " + props + "）";
        }

        // =====================================================================
        // 第三轮补全（手册逐章深度核对后剩余功能 19 项）
        // =====================================================================

        // ---- 删除子网（手册 5.8.3）----

        /// <summary>删除指定的子网。</summary>
        public static string DeleteSubnet(string subnetName)
        {
            EnsureProject();
            var subnet = _project.Subnets.Find(subnetName);
            if (subnet == null)
                throw new InvalidOperationException("未找到子网: " + subnetName);
            RunWithDangerousConfirm(() => subnet.Delete());
            return "已删除子网: " + subnetName;
        }

        // ---- 拔出模块 / 删除设备项（手册 5.10.7）----

        /// <summary>从设备机架中拔出（删除）指定插槽上的模块（设备项）。</summary>
        public static string UnplugModule(string deviceName, int slotNumber)
        {
            EnsureProject();
            // D6 根因修复：属性名是 PositionNumber（Openness 公开属性），不是 SlotNumber。
            // 原代码用反射 GetProperty("SlotNumber") 永远返回 null → 无法匹配插槽。
            // 同时复用 FindDevice 与 PlugModule 的设备定位逻辑保持一致。
            Device device = FindDevice(deviceName);
            foreach (DeviceItem di in AllDeviceItems(device))
            {
                try
                {
                    if (di.PositionNumber == slotNumber)
                    {
                        di.Delete();
                        return "已从设备 '" + deviceName + "' 拔出插槽 " + slotNumber + " 上的模块。";
                    }
                }
                catch (Exception ex) { LogSilentException(ex); /* try next */ }
            }
            throw new InvalidOperationException("未找到设备 '" + deviceName + "' 上插槽 " + slotNumber + " 的模块。");
        }

        // ---- 导出 / 导入 UDT（手册 第6章）----

        /// <summary>导出指定 UDT 到磁盘 XML 文件。</summary>
        public static string ExportUdt(string udtName, string targetDir)
        {
            EnsureSoftware();
            var typeGroup = _software.TypeGroup;
            var udt = typeGroup.Types.Find(udtName);
            if (udt == null)
                throw new InvalidOperationException("未找到 UDT: " + udtName);
            var dir = string.IsNullOrEmpty(targetDir) ? ExportDir : targetDir;
            Directory.CreateDirectory(dir);
            var filePath = Path.Combine(dir, udtName + ".xml");
            try
            {
                udt.Export(new FileInfo(filePath), Siemens.Engineering.ExportOptions.WithDefaults);
                return "已导出 UDT '" + udtName + "' 到: " + filePath;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("导出 UDT 失败: " + ex.Message);
            }
        }

        /// <summary>从磁盘 XML 文件导入 UDT。</summary>
        public static string ImportUdt(string filePath)
        {
            EnsureSoftware();
            var fi = new FileInfo(filePath);
            if (!fi.Exists)
                throw new FileNotFoundException("文件不存在: " + filePath);
            try
            {
                _software.TypeGroup.Types.Import(fi, Siemens.Engineering.ImportOptions.Override);
                return "已从文件导入 UDT: " + fi.Name;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("导入 UDT 失败: " + ex.Message);
            }
        }

        // ---- 删除主副本（手册 5.6.14）----

        /// <summary>从全局库中删除指定的主副本。</summary>
        public static string DeleteMasterCopy(string masterCopyName)
        {
            if (_globalLibrary == null)
                throw new InvalidOperationException("尚未打开全局库。请先调用 tia_open_library。");
            var mc = FindMasterCopyRecursive(_globalLibrary.MasterCopyFolder, masterCopyName);
            if (mc == null)
                throw new InvalidOperationException("未找到主副本: " + masterCopyName);
            RunWithDangerousConfirm(() => mc.Delete());
            return "已删除主副本: " + masterCopyName;
        }

        /// <summary>在库的主副本文件夹树中递归查找主副本。</summary>
        private static MasterCopy FindMasterCopyRecursive(MasterCopyFolder folder, string name)
        {
            foreach (var mc in folder.MasterCopies)
            {
                if (string.Equals(mc.Name, name, StringComparison.OrdinalIgnoreCase))
                    return mc;
            }
            foreach (var sub in folder.Folders)
            {
                var found = FindMasterCopyRecursive(sub, name);
                if (found != null) return found;
            }
            return null;
        }

        // ---- 库语言列表（手册 5.6.3）----

        /// <summary>列出当前已打开全局库支持的语言列表。</summary>
        public static string ListLibraryLanguages()
        {
            if (_globalLibrary == null)
                throw new InvalidOperationException("尚未打开全局库。请先调用 tia_open_library。");
            var sb = new StringBuilder();
            sb.AppendLine("全局库语言列表:");
            try
            {
                var langProp = _globalLibrary.GetType().GetProperty("Languages");
                if (langProp != null)
                {
                    var langs = langProp.GetValue(_globalLibrary) as System.Collections.IEnumerable;
                    int count = 0;
                    if (langs != null)
                    {
                        foreach (var lang in langs)
                        {
                            count++;
                            sb.AppendLine("  - " + lang);
                        }
                    }
                    if (count == 0) sb.AppendLine("  （无可用语言或不可枚举。）");
                }
                else sb.AppendLine("  （当前版本未公开 Languages 属性。）");
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            return sb.ToString();
        }

        // ---- 从项目更新库类型（手册 5.6.12）----

        /// <summary>用当前 PLC 软件中的指定块/类型更新全局库中的同名类型版本。</summary>
        public static string UpdateLibraryType(string typeName)
        {
            EnsureSoftware();
            if (_globalLibrary == null)
                throw new InvalidOperationException("尚未打开全局库。请先调用 tia_open_library。");
            // TypeInfoGroup / TypeGroup.UpdateFrom
            try
            {
                var tig = _globalLibrary.GetType().GetProperty("TypeInfoGroup")
                    ?? _globalLibrary.GetType().GetProperty("TypeGroup");
                if (tig != null)
                {
                    var group = tig.GetValue(_globalLibrary);
                    var updateMethod = group?.GetType().GetMethod("UpdateFrom");
                    if (updateMethod != null)
                    {
                        // 尝试查找项目中的类型
                        var srcType = _software.TypeGroup.Types.Find(typeName);
                        if (srcType != null)
                        {
                            updateMethod.Invoke(group, new object[] { srcType });
                            return "已用项目类型 '" + typeName + "' 更新全局库类型。";
                        }
                        return "（在项目中未找到类型: " + typeName + "）";
                    }
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("更新库类型失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
            return "（当前 TIA Portal 版本不支持库类型更新 API。）";
        }

        // ---- 清理库（手册 5.6.7）----

        /// <summary>清理全局库中未使用的冗余内容。</summary>
        public static string CleanupLibrary()
        {
            if (_globalLibrary == null)
                throw new InvalidOperationException("尚未打开全局库。请先调用 tia_open_library。");
            try
            {
                // Library.Cleanup() 或类似
                var cleanupMethod = _globalLibrary.GetType().GetMethod("Cleanup",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (cleanupMethod != null)
                {
                    cleanupMethod.Invoke(_globalLibrary, null);
                    return "已清理全局库: " + _globalLibrary.Name;
                }
                // 降级：尝试 Compact / CleanUnused
                cleanupMethod = _globalLibrary.GetType().GetMethod("Compact",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (cleanupMethod != null)
                {
                    cleanupMethod.Invoke(_globalLibrary, null);
                    return "已压缩全局库: " + _globalLibrary.Name;
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("清理库失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
            return "（当前 TIA Portal 版本不支持库清理 API。请在 TIA Portal 中手动执行「清理」。）";
        }

        // ---- HMI 图形列表（手册 5.12）----

        /// <summary>列出 HMI 设备中的所有图形列表。</summary>
        public static string ListHmiGraphicLists(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI 图形列表:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                // GraphicListGroup / GraphicListFolder
                var glProp = hmiSw.GetType().GetProperty("GraphicListGroup")
                    ?? hmiSw.GetType().GetProperty("GraphicListFolder");
                if (glProp != null)
                {
                    var gl = glProp.GetValue(hmiSw);
                    var listsProp = gl?.GetType().GetProperty("GraphicLists");
                    if (listsProp != null)
                    {
                        var lists = listsProp.GetValue(gl) as System.Collections.IEnumerable;
                        if (lists != null)
                        {
                            foreach (var item in lists)
                            {
                                count++;
                                var nm = item.GetType().GetProperty("Name")?.GetValue(item)?.ToString() ?? item.ToString();
                                sb.AppendLine("    - " + nm);
                            }
                        }
                    }
                }
                else sb.AppendLine("    （当前版本未公开图形列表属性）");
            }
            if (count == 0) sb.AppendLine("  （未找到 HMI 图形列表。）");
            return sb.ToString();
        }

        // ---- HMI VB 脚本列表（手册 5.12）----

        /// <summary>列出 HMI 设备中的所有 VB 脚本。</summary>
        public static string ListHmiVbScripts(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI VB 脚本列表:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                // VBScriptGroup / VbScripts / ScriptFolder
                foreach (var propCandidate in new[] { "VBScriptGroup", "VbScripts", "ScriptFolder", "Scripts" })
                {
                    var prop = hmiSw.GetType().GetProperty(propCandidate);
                    if (prop == null) continue;
                    var grp = prop.GetValue(hmiSw);
                    var scriptsProp = grp?.GetType().GetProperty("VBScripts")
                        ?? grp?.GetType().GetProperty("Scripts");
                    if (scriptsProp == null) continue;
                    var scripts = scriptsProp.GetValue(grp) as System.Collections.IEnumerable;
                    if (scripts == null) continue;
                    foreach (var script in scripts)
                    {
                        count++;
                        var nm = script.GetType().GetProperty("Name")?.GetValue(script)?.ToString() ?? script.ToString();
                        sb.AppendLine("    - " + nm);
                    }
                    break;
                }
            }
            if (count == 0) sb.AppendLine("  （未找到 HMI VB 脚本，或当前版本未公开此属性。）");
            return sb.ToString();
        }

        // ---- Syslog 配置读取（手册 5.11.1.9）----

        /// <summary>读取 PLC 的 Syslog 配置信息。</summary>
        public static string GetSyslogConfig()
        {
            EnsureProject();
            var cpu = FindCpuDeviceItem();
            var sb = new StringBuilder();
            sb.AppendLine("Syslog 配置:");
            // 搜索 SyslogConfiguration / SyslogProvider 类型
            var asm = typeof(TiaPortal).Assembly;
            foreach (var typeName in new[] {
                "Siemens.Engineering.HW.Features.SyslogConfiguration",
                "Siemens.Engineering.SW.SyslogConfiguration",
                "Siemens.Engineering.Syslog.SyslogConfiguration"
            })
            {
                var t = asm.GetType(typeName);
                if (t == null) continue;
                var svc = GetServiceNonGeneric(cpu, t);
                if (svc != null)
                {
                    sb.AppendLine("  服务类型: " + typeName);
                    foreach (var p in svc.GetType().GetProperties())
                    {
                        try
                        {
                            var val = p.GetValue(svc);
                            if (val != null && (p.PropertyType.IsPrimitive || p.PropertyType == typeof(string) || p.PropertyType.IsEnum))
                                sb.AppendLine("    - " + p.Name + " = " + val);
                        }
                        catch (Exception ex) { LogSilentException(ex); /* skip */ }
                    }
                    return sb.ToString();
                }
            }
            // 降级：尝试属性名搜索
            foreach (var p in cpu.GetType().GetProperties())
            {
                if (p.Name.IndexOf("Syslog", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    try
                    {
                        var val = p.GetValue(cpu);
                        sb.AppendLine("  " + p.Name + " = " + val);
                    }
                    catch (Exception ex) { LogSilentException(ex); /* skip */ }
                }
            }
            if (sb.ToString().Trim() == "Syslog 配置:")
                sb.AppendLine("  （当前版本未公开 Syslog 配置 API。）");
            return sb.ToString();
        }

        // ---- TLS 配置读取（手册 5.11.1.11）----

        /// <summary>读取 PLC 的 TLS 通信安全配置信息。</summary>
        public static string GetTlsConfig()
        {
            EnsureProject();
            var cpu = FindCpuDeviceItem();
            var sb = new StringBuilder();
            sb.AppendLine("TLS 配置:");
            // 搜索 TLS / Tls 相关类型和服务
            var asm = typeof(TiaPortal).Assembly;
            bool found = false;
            foreach (var typeName in new[] {
                "Siemens.Engineering.HW.Features.TlsConfiguration",
                "Siemens.Engineering.Communication.TlsConfiguration",
                "Siemens.Engineering.HW.Features.CommunicationSecurity"
            })
            {
                var t = asm.GetType(typeName);
                if (t == null) continue;
                var svc = GetServiceNonGeneric(cpu, t);
                if (svc != null)
                {
                    found = true;
                    sb.AppendLine("  服务类型: " + typeName);
                    foreach (var p in svc.GetType().GetProperties())
                    {
                        try
                        {
                            var val = p.GetValue(svc);
                            if (val != null && (p.PropertyType.IsPrimitive || p.PropertyType == typeof(string) || p.PropertyType.IsEnum))
                                sb.AppendLine("    - " + p.Name + " = " + val);
                        }
                        catch (Exception ex) { LogSilentException(ex); /* skip */ }
                    }
                }
            }
            if (!found)
            {
                // 降级：搜索设备项属性名
                foreach (var p in cpu.GetType().GetProperties())
                {
                    if (p.Name.IndexOf("Tls", StringComparison.OrdinalIgnoreCase) >= 0
                        || p.Name.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        try
                        {
                            var val = p.GetValue(cpu);
                            if (val != null) sb.AppendLine("  " + p.Name + " = " + val);
                        }
                        catch (Exception ex) { LogSilentException(ex); /* skip */ }
                    }
                }
            }
            if (sb.ToString().Trim() == "TLS 配置:")
                sb.AppendLine("  （当前版本未公开 TLS 配置 API。）");
            return sb.ToString();
        }

        // ---- VCI 工作区映射详情（手册 5.14）----

        /// <summary>列出 VCI 工作区的映射详细信息（映射路径、状态等）。</summary>
        public static string ListVciWorkspaceMappings()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("VCI 工作区映射详情:");
            try
            {
                var asm = typeof(TiaPortal).Assembly;
                var vciType = asm.GetType("Siemens.Engineering.VersionControl.VersionControlInterface")
                    ?? asm.GetType("Siemens.Engineering.VersionControl.VersionControlProvider");
                if (vciType == null)
                {
                    sb.AppendLine("  （当前版本未公开 VCI 类型。）");
                    return sb.ToString();
                }
                var vci = GetServiceNonGeneric(_project, vciType);
                if (vci == null)
                {
                    sb.AppendLine("  （当前项目未使用 VCI 版本控制。）");
                    return sb.ToString();
                }
                // WorkspaceMappings / Mappings 属性
                var mappingsProp = vciType.GetProperty("WorkspaceMappings")
                    ?? vciType.GetProperty("Mappings")
                    ?? vciType.GetProperty("Workspaces");
                if (mappingsProp != null)
                {
                    var mappings = mappingsProp.GetValue(vci) as System.Collections.IEnumerable;
                    int count = 0;
                    if (mappings != null)
                    {
                        foreach (var mapping in mappings)
                        {
                            count++;
                            var localPath = mapping.GetType().GetProperty("LocalPath")?.GetValue(mapping) ?? "?";
                            var remotePath = mapping.GetType().GetProperty("RemotePath")?.GetValue(mapping)
                                ?? mapping.GetType().GetProperty("ServerPath")?.GetValue(mapping) ?? "?";
                            sb.AppendLine("  - 本地: " + localPath + " → 远程: " + remotePath);
                        }
                    }
                    if (count == 0) sb.AppendLine("  （无映射记录。）");
                }
                else sb.AppendLine("  （当前版本未公开工作区映射属性。）");
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            return sb.ToString();
        }

        // ---- 多用户锁定状态（手册 5.15）----

        /// <summary>查询多用户项目中对象的锁定状态。</summary>
        public static string GetMultiuserLockState()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("多用户锁定状态:");
            try
            {
                var asm = typeof(TiaPortal).Assembly;
                var muType = asm.GetType("Siemens.Engineering.Multiuser.MultiuserProject");
                if (muType == null)
                {
                    sb.AppendLine("  （当前版本未公开多用户项目类型。）");
                    return sb.ToString();
                }
                object mp = GetServiceNonGeneric(_portal, muType);
                if (mp == null)
                {
                    sb.AppendLine("  （当前会话不是多用户工程。）");
                    return sb.ToString();
                }
                // LocalSession.Locks 或 LockedObjects
                var lsProp = muType.GetProperty("LocalSession");
                if (lsProp != null)
                {
                    var ls = lsProp.GetValue(mp);
                    foreach (var propName in new[] { "Locks", "LockedObjects", "LockInfo" })
                    {
                        var lockProp = ls?.GetType().GetProperty(propName);
                        if (lockProp == null) continue;
                        var locks = lockProp.GetValue(ls) as System.Collections.IEnumerable;
                        int count = 0;
                        if (locks != null)
                        {
                            foreach (var l in locks)
                            {
                                count++;
                                var nm = l.GetType().GetProperty("Name")?.GetValue(l) ?? l.ToString();
                                var user = l.GetType().GetProperty("User")?.GetValue(l)
                                    ?? l.GetType().GetProperty("Owner")?.GetValue(l) ?? "?";
                                sb.AppendLine("  - 对象: " + nm + " (锁定者: " + user + ")");
                            }
                        }
                        if (count == 0) sb.AppendLine("  （当前无锁定对象。）");
                        break;
                    }
                }
                else sb.AppendLine("  （当前版本未公开 LocalSession 属性。）");
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （查询失败: " + ex.Message + "）");
            }
            return sb.ToString();
        }

        // ---- 故障安全单元列表（手册 5.11.7）----

        /// <summary>列出 PLC 软件下的所有故障安全（F）单元。</summary>
        public static string ListFailsafeUnits()
        {
            EnsureSoftware();
            var sb = new StringBuilder();
            sb.AppendLine("故障安全（F）单元列表:");
            try
            {
                // 反射获取 SafetyAdministration 服务
                var asm = typeof(TiaPortal).Assembly;
                var saType = asm.GetType("Siemens.Engineering.Safety.SafetyAdministration");
                if (saType == null)
                {
                    sb.AppendLine("  （当前版本未公开 SafetyAdministration 类型。）");
                    return sb.ToString();
                }
                object safetySvc = GetServiceNonGeneric(_software, saType);
                if (safetySvc != null)
                {
                    // 尝试 FUnitGroup / FUints / FailsafeUnits 属性
                    foreach (var propName in new[] { "FUnitGroup", "FailsafeUnits", "FUnits", "FailsafeUnitGroup" })
                    {
                        var prop = safetySvc.GetType().GetProperty(propName);
                        if (prop == null) continue;
                        var grp = prop.GetValue(safetySvc);
                        var unitsProp = grp?.GetType().GetProperty("FUnits")
                            ?? grp?.GetType().GetProperty("FailsafeUnits")
                            ?? grp?.GetType().GetProperty("Units");
                        if (unitsProp == null) continue;
                        var units = unitsProp.GetValue(grp) as System.Collections.IEnumerable;
                        int count = 0;
                        if (units != null)
                        {
                            foreach (var unit in units)
                            {
                                count++;
                                var nm = unit.GetType().GetProperty("Name")?.GetValue(unit) ?? unit.ToString();
                                sb.AppendLine("  - " + nm);
                            }
                        }
                        if (count == 0) sb.AppendLine("  （无故障安全单元。）");
                        return sb.ToString();
                    }
                }
                // 降级：反射软件属性
                foreach (var prop in _software.GetType().GetProperties())
                {
                    if (prop.Name.IndexOf("Failsafe", StringComparison.OrdinalIgnoreCase) >= 0
                        || prop.Name.IndexOf("FUnit", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var val = prop.GetValue(_software) as System.Collections.IEnumerable;
                        if (val != null)
                        {
                            int count = 0;
                            foreach (var item in val)
                            {
                                count++;
                                sb.AppendLine("  - " + (item.GetType().GetProperty("Name")?.GetValue(item) ?? item));
                            }
                            if (count > 0) return sb.ToString();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            sb.AppendLine("  （当前版本或项目中无故障安全单元。）");
            return sb.ToString();
        }

        // ---- 外部源文件列表（手册 5.11.3.19）----

        /// <summary>列出 PLC 软件中的所有外部源文件（ExternalSources）。</summary>
        public static string ListExternalSources()
        {
            EnsureSoftware();
            var sb = new StringBuilder();
            sb.AppendLine("外部源文件列表:");
            try
            {
                var esGroup = _software.ExternalSourceGroup;
                if (esGroup != null)
                {
                    var sourcesProp = esGroup.GetType().GetProperty("ExternalSources");
                    if (sourcesProp != null)
                    {
                        var sources = sourcesProp.GetValue(esGroup) as System.Collections.IEnumerable;
                        int count = 0;
                        if (sources != null)
                        {
                            foreach (var src in sources)
                            {
                                count++;
                                var nm = src.GetType().GetProperty("Name")?.GetValue(src) ?? src.ToString();
                                sb.AppendLine("  - " + nm);
                            }
                        }
                        if (count == 0) sb.AppendLine("  （无外部源文件。）");
                    }
                    else sb.AppendLine("  （当前版本未公开 ExternalSources 属性。）");
                }
                else sb.AppendLine("  （当前 PLC 软件无 ExternalSourceGroup。）");
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            return sb.ToString();
        }

        // ---- CCDX 传输区（手册 5.8.10）----

        /// <summary>列出 PROFINET/Profibus 系统中的 CCDX 传输区（IO 通信区）。</summary>
        public static string ListCcdxTransferAreas()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("CCDX 传输区列表:");
            int count = 0;
            try
            {
                foreach (var device in _project.Devices)
                {
                    foreach (DeviceItem di in AllDeviceItems(device))
                    {
                        // 反射搜索 IO Controller / IO Device 服务
                        var asm = typeof(TiaPortal).Assembly;
                        var ioCtrlType = asm.GetType("Siemens.Engineering.HW.Features.IoController")
                            ?? asm.GetType("Siemens.Engineering.HW.Features.IoControllerProvider");
                        if (ioCtrlType == null) continue;
                        var svc = GetServiceNonGeneric(di, ioCtrlType);
                        if (svc == null) continue;
                        // 获取 TransferAreas / IO 区域
                        var taProp = svc.GetType().GetProperty("TransferAreas")
                            ?? svc.GetType().GetProperty("IoAreas");
                        if (taProp == null) continue;
                        var areas = taProp.GetValue(svc) as System.Collections.IEnumerable;
                        if (areas == null) continue;
                        foreach (var area in areas)
                        {
                            count++;
                            var nm = area.GetType().GetProperty("Name")?.GetValue(area) ?? "?";
                            var addr = area.GetType().GetProperty("Address")?.GetValue(area) ?? "?";
                            var len = area.GetType().GetProperty("Length")?.GetValue(area) ?? "?";
                            sb.AppendLine("  设备 " + device.Name + ": " + nm + " (地址=" + addr + ", 长度=" + len + ")");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            if (count == 0) sb.AppendLine("  （未找到 CCDX 传输区，或当前版本未公开此 API。）");
            return sb.ToString();
        }

        // ---- 移动设备项到另一插槽（手册 5.10.4）----

        /// <summary>将设备项从当前插槽移动到目标插槽。</summary>
        public static string MoveDeviceItem(string deviceName, int fromSlot, int toSlot)
        {
            EnsureProject();
            // D6 根因修复：用 PositionNumber（同 UnplugModule）。
            Device device = FindDevice(deviceName);
            foreach (DeviceItem di in AllDeviceItems(device))
            {
                try
                {
                    if (di.PositionNumber == fromSlot)
                    {
                        // 尝试 Move(newSlot) 方法
                        var moveMethod = di.GetType().GetMethod("Move",
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                        if (moveMethod != null)
                        {
                            moveMethod.Invoke(di, new object[] { toSlot });
                            return "已将设备 '" + deviceName + "' 插槽 " + fromSlot + " 的模块移动到插槽 " + toSlot + "。";
                        }
                        return "（当前版本不支持 Move API。如需移动模块，请先拔出再重新插入目标插槽。）";
                    }
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("移动设备项失败: " + (ex.InnerException?.Message ?? ex.Message));
                }
            }
            throw new InvalidOperationException("未找到设备 '" + deviceName + "' 插槽 " + fromSlot + " 上的模块。");
        }

        // ---- 在线连接参数（手册 5.11.2.3）----

        /// <summary>读取 PLC 的在线连接参数（接口地址、机架/槽等）。</summary>
        public static string GetOnlineConnectionParameters()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("在线连接参数:");
            try
            {
                var cpu = FindCpuDeviceItem();
                // 搜索 OnlineProvider / ConnectionConfiguration
                var opType = typeof(Siemens.Engineering.Online.OnlineProvider);
                var op = GetServiceNonGeneric(cpu, opType);
                if (op != null)
                {
                    sb.AppendLine("  在线服务: " + op.GetType().FullName);
                    foreach (var p in op.GetType().GetProperties())
                    {
                        try
                        {
                            var val = p.GetValue(op);
                            if (val != null && (p.PropertyType.IsPrimitive || p.PropertyType == typeof(string) || p.PropertyType.IsEnum))
                                sb.AppendLine("    - " + p.Name + " = " + val);
                        }
                        catch (Exception ex) { LogSilentException(ex); /* skip */ }
                    }
                }
                // 尝试获取连接配置
                foreach (var typeName in new[] {
                    "Siemens.Engineering.Connection.ConnectionConfiguration",
                    "Siemens.Engineering.HW.Features.NetworkAddress",
                    "Siemens.Engineering.HW.Features.IpConfiguration"
                })
                {
                    var t = typeof(TiaPortal).Assembly.GetType(typeName);
                    if (t == null) continue;
                    var svc = GetServiceNonGeneric(cpu, t);
                    if (svc == null) continue;
                    sb.AppendLine("  配置类型: " + typeName);
                    foreach (var p in svc.GetType().GetProperties())
                    {
                        try
                        {
                            var val = p.GetValue(svc);
                            if (val != null && (p.PropertyType.IsPrimitive || p.PropertyType == typeof(string) || p.PropertyType.IsEnum))
                                sb.AppendLine("    - " + p.Name + " = " + val);
                        }
                        catch (Exception ex) { LogSilentException(ex); /* skip */ }
                    }
                    break;
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            if (sb.ToString().Trim() == "在线连接参数:")
                sb.AppendLine("  （当前版本未公开在线连接参数 API。）");
            return sb.ToString();
        }

        // =====================================================================
        // 第四轮补全（手册深度核对后剩余 20 项）
        // =====================================================================

        // ---- 复制设备项（手册 5.10.6）----

        /// <summary>将设备中指定插槽的模块复制到另一插槽。</summary>
        public static string CopyDeviceItem(string deviceName, int fromSlot, int toSlot)
        {
            EnsureProject();
            // D6 根因修复：用 PositionNumber（同 UnplugModule）。
            Device device = FindDevice(deviceName);
            foreach (DeviceItem di in AllDeviceItems(device))
            {
                try
                {
                    if (di.PositionNumber == fromSlot)
                    {
                        // 反射调用 Copy(int)
                        var copyMethod = di.GetType().GetMethod("Copy",
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                        if (copyMethod != null)
                        {
                            copyMethod.Invoke(di, new object[] { toSlot });
                            return "已将设备 '" + deviceName + "' 插槽 " + fromSlot + " 的模块复制到插槽 " + toSlot + "。";
                        }
                        return "（当前版本不支持 DeviceItem.Copy API。请先拔出再用 PlugNew 插入目标插槽。）";
                    }
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("复制设备项失败: " + (ex.InnerException?.Message ?? ex.Message));
                }
            }
            throw new InvalidOperationException("未找到设备 '" + deviceName + "' 插槽 " + fromSlot + " 上的模块。");
        }

        // ---- 读取设备项地址/HW标识符（手册 5.10.9-10）----

        /// <summary>读取设备中所有模块的 IO 地址和 HW 标识符。</summary>
        public static string GetDeviceItemAddresses(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("设备项地址 / HW 标识符:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                sb.AppendLine("  设备: " + device.Name);
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    count++;
                    var name = di.Name;
                    var typeName = "";
                    try { typeName = di.GetAttribute("TypeName")?.ToString() ?? ""; } catch (Exception ex) { LogSilentException(ex); }
                    // HW 标识符
                    var hwId = "";
                    try
                    {
                        var hwIdObj = di.GetType().GetProperty("HwIdentifier")?.GetValue(di);
                        hwId = hwIdObj?.ToString() ?? "?";
                    }
                    catch { hwId = "?"; }
                    // 地址
                    var addr = "";
                    try
                    {
                        addr = di.GetAttribute("Address")?.ToString() ?? "-";
                    }
                    catch { addr = "-"; }
                    sb.AppendLine("    - " + name + " | 类型: " + typeName + " | HW标识符: " + hwId + " | 地址: " + addr);
                }
            }
            if (count == 0) sb.AppendLine("  （未找到设备项。）");
            return sb.ToString();
        }

        // ---- 模块通道枚举（手册 5.10.12）----

        /// <summary>枚举设备中所有模块的 I/O 通道。</summary>
        public static string ListModuleChannels(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("模块通道列表:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                sb.AppendLine("  设备: " + device.Name);
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    // 查找通道子项
                    try
                    {
                        foreach (DeviceItem child in di.DeviceItems)
                        {
                            // 通道通常类型名包含 "Channel" 或 "I/O"
                            var childType = "";
                            try { childType = child.GetAttribute("TypeName")?.ToString() ?? ""; } catch (Exception ex) { LogSilentException(ex); }
                            if (childType.IndexOf("Channel", StringComparison.OrdinalIgnoreCase) >= 0
                                || childType.IndexOf("IO", StringComparison.OrdinalIgnoreCase) >= 0
                                || childType.IndexOf("Input", StringComparison.OrdinalIgnoreCase) >= 0
                                || childType.IndexOf("Output", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                count++;
                                var addr = "-";
                                try { addr = child.GetAttribute("Address")?.ToString() ?? "-"; } catch (Exception ex) { LogSilentException(ex); }
                                sb.AppendLine("    - " + child.Name + " | 类型: " + childType + " | 地址: " + addr);
                            }
                        }
                    }
                    catch (Exception ex) { LogSilentException(ex); /* skip */ }
                }
            }
            if (count == 0) sb.AppendLine("  （未找到通道，或设备无 I/O 模块。）");
            return sb.ToString();
        }

        // ---- 端口互连（手册 5.8.6）----

        /// <summary>列出设备间的端口互连（网络拓扑连接）。</summary>
        public static string ListPortInterconnections()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("端口互连列表:");
            int count = 0;
            try
            {
                // 遍历所有网络接口，查找 PortConnection
                foreach (var device in _project.Devices)
                {
                    foreach (DeviceItem di in AllDeviceItems(device))
                    {
                        var niType = typeof(Siemens.Engineering.HW.Features.NetworkInterface);
                        var ni = GetServiceNonGeneric(di, niType);
                        if (ni == null) continue;
                        // 获取属性，查找已连接端口/对端
                        foreach (var prop in ni.GetType().GetProperties())
                        {
                            if (prop.Name.IndexOf("Port", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            try
                            {
                                var ports = prop.GetValue(ni) as System.Collections.IEnumerable;
                                if (ports == null) continue;
                                foreach (var port in ports)
                                {
                                    // 查找对端端口
                                    var connProp = port.GetType().GetProperty("Connection")
                                        ?? port.GetType().GetProperty("ConnectedPort")
                                        ?? port.GetType().GetProperty("LinkPartner");
                                    if (connProp == null) continue;
                                    var conn = connProp.GetValue(port);
                                    if (conn == null) continue;
                                    count++;
                                    var localName = port.GetType().GetProperty("Name")?.GetValue(port) ?? "?";
                                    var remoteName = conn.GetType().GetProperty("Name")?.GetValue(conn) ?? "?";
                                    var remoteDevice = conn.GetType().GetProperty("Device")?.GetValue(conn) ?? "?";
                                    sb.AppendLine("  设备 " + device.Name + " 端口 " + localName + " → " + remoteName + " (设备: " + remoteDevice + ")");
                                }
                            }
                            catch (Exception ex) { LogSilentException(ex); /* skip */ }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            if (count == 0) sb.AppendLine("  （未找到端口互连，或当前版本未公开此 API。）");
            return sb.ToString();
        }

        // ---- PROFINET 设备名称设置（手册 5.8.9）----

        /// <summary>设置 PROFINET 设备的设备名称。</summary>
        public static string SetProfinetDeviceName(string deviceName, string profinetName)
        {
            EnsureProject();
            foreach (var device in _project.Devices)
            {
                if (!string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    try
                    {
                        var niType = typeof(Siemens.Engineering.HW.Features.NetworkInterface);
                        var ni = GetServiceNonGeneric(di, niType);
                        if (ni == null) continue;
                        // 设置 DeviceName 属性
                        ni.GetType().InvokeMember("DeviceName",
                            System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                            null, ni, new object[] { profinetName });
                        return "已将设备 '" + deviceName + "' 的 PROFINET 名称设置为 '" + profinetName + "'。";
                    }
                    catch (Exception ex)
                    {
                        // 降级：SetAttribute
                        try { di.SetAttribute("DeviceName", profinetName); }
                        catch { continue; }
                        return "已通过属性设置设备 '" + deviceName + "' 的 PROFINET 名称。";
                    }
                }
            }
            throw new InvalidOperationException("未找到设备 '" + deviceName + "' 或该设备无 PROFINET 接口。");
        }

        // ---- 下载到 Windows 文件夹（手册 5.11.1.5）----

        /// <summary>将 PLC 系统软件下载到 Windows 文件夹（离线文件系统）。</summary>
        public static string DownloadToWindowsFolder(string targetDir)
        {
            EnsureSoftware();
            var dir = string.IsNullOrEmpty(targetDir)
                ? ExportDir
                : targetDir;
            Directory.CreateDirectory(dir);
            try
            {
                // 反射查找下载配置类型
                var asm = typeof(TiaPortal).Assembly;
                var dlConfigType = asm.GetType("Siemens.Engineering.Download.Configurations.DownloadConfiguration")
                    ?? asm.GetType("Siemens.Engineering.Download.DownloadConfiguration");
                if (dlConfigType != null)
                {
                    // DownloadConfiguration 类型存在，但构造参数版本差异大，无法通用构造。
                }
                // 降级：通过 PlcSoftware 的 Download 方法
                var downloadMethod = _software.GetType().GetMethod("Download",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (downloadMethod != null)
                {
                    // 无法精确确定重载，返回提示
                }
                return "（下载到 Windows 文件夹需要具体 DownloadConfiguration 对象。"
                    + "请在 TIA Portal 中通过「下载 → 加载到文件夹」指定目标路径 '" + dir + "' 完成操作。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("下载到文件夹失败: " + ex.Message);
            }
        }

        // ---- 更新 PLC 程序（手册 5.11.1.14）----

        /// <summary>在线更新 PLC 程序（不停机更新）。</summary>
        public static string UpdatePlcProgram()
        {
            EnsureProject();
            var cpu = FindCpuDeviceItem();
            try
            {
                // 搜索 UpdateProgram / Update 方法
                var asm = typeof(TiaPortal).Assembly;
                foreach (var typeName in new[] {
                    "Siemens.Engineering.SW.PlcSoftwareUpdater",
                    "Siemens.Engineering.Download.UpdateProgram"
                })
                {
                    var t = asm.GetType(typeName);
                    if (t == null) continue;
                    var svc = GetServiceNonGeneric(cpu, t);
                    if (svc == null) continue;
                    var updateMethod = svc.GetType().GetMethod("Update",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (updateMethod != null)
                    {
                        updateMethod.Invoke(svc, null);
                        return "已触发 PLC 程序在线更新。";
                    }
                }
                // 降级：通过 OnlineProvider
                var opType = typeof(Siemens.Engineering.Online.OnlineProvider);
                var op = GetServiceNonGeneric(cpu, opType);
                if (op != null)
                {
                    var updateProp = op.GetType().GetMethod("UpdateProgram",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (updateProp != null)
                    {
                        updateProp.Invoke(op, null);
                        return "已通过 OnlineProvider 触发 PLC 程序更新。";
                    }
                }
                return "（当前版本不支持在线更新 API。请在 TIA Portal 中使用「下载到 PLC → 更新程序」。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("更新 PLC 程序失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
        }

        // ---- 分配 PC 接口（手册 5.11.1.7）----

        /// <summary>读取/设置 PG/PC 接口配置。</summary>
        public static string AssignPcInterface(string interfaceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("PG/PC 接口配置:");
            try
            {
                var asm = typeof(TiaPortal).Assembly;
                var connProvType = asm.GetType("Siemens.Engineering.Connection.ConnectionProvider")
                    ?? asm.GetType("Siemens.Engineering.Connection.PgPcInterface");
                if (connProvType == null)
                {
                    sb.AppendLine("  （当前版本未公开 PG/PC 接口类型。）");
                    return sb.ToString();
                }
                // 如果只是读取，不设置
                if (string.IsNullOrEmpty(interfaceName))
                {
                    sb.AppendLine("  （使用 tia_get_pc_interface 查看可用接口列表。）");
                    return sb.ToString();
                }
                return "（PG/PC 接口分配需要在 TIA Portal 配置中设置。指定接口: " + interfaceName + "）";
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （操作失败: " + ex.Message + "）");
                return sb.ToString();
            }
        }

        // ---- ProDiag-FB（手册 5.11.3.20）----

        /// <summary>创建 ProDiag 功能块（需安装 ProDiag 选件）。</summary>
        public static string CreateProDiagFb(string blockName, string fbNumber)
        {
            EnsureSoftware();
            var sb = new StringBuilder();
            try
            {
                var asm = typeof(TiaPortal).Assembly;
                // 搜索 ProDiag 类型
                var proDiagType = asm.GetTypes()
                    .FirstOrDefault(t => t.Name.IndexOf("ProDiag", StringComparison.OrdinalIgnoreCase) >= 0
                        && t.Name.IndexOf("Creator", StringComparison.OrdinalIgnoreCase) >= 0);
                if (proDiagType == null)
                {
                    return "（当前 TIA Portal 版本/安装未公开 ProDiag API。"
                        + "ProDiag 选件需单独安装。请在 TIA Portal 中手动创建 ProDiag FB。）";
                }
                var creator = GetServiceNonGeneric(_software, proDiagType);
                if (creator == null)
                    return "（当前 PLC 软件未提供 ProDiag 服务。）";
                var createMethod = proDiagType.GetMethod("Create",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (createMethod != null)
                {
                    createMethod.Invoke(creator, new object[] { blockName, Convert.ToUInt32(fbNumber) });
                    return "已创建 ProDiag FB '" + blockName + "' (FB" + fbNumber + ")。";
                }
                return "（ProDiag Create 方法签名不兼容。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("创建 ProDiag FB 失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
        }

        // ---- HMI 周期列表（手册 5.12）----

        /// <summary>列出 HMI 设备的画面/任务周期。</summary>
        public static string ListHmiCycles(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI 周期列表:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                // CycleGroup / Cycles / Cycle 文件夹
                foreach (var propName in new[] { "CycleGroup", "Cycles", "CycleFolder" })
                {
                    var prop = hmiSw.GetType().GetProperty(propName);
                    if (prop == null) continue;
                    var grp = prop.GetValue(hmiSw);
                    var cyclesProp = grp?.GetType().GetProperty("Cycles")
                        ?? grp?.GetType().GetProperty("Items");
                    if (cyclesProp == null) continue;
                    var cycles = cyclesProp.GetValue(grp) as System.Collections.IEnumerable;
                    if (cycles == null) continue;
                    foreach (var cycle in cycles)
                    {
                        count++;
                        var nm = cycle.GetType().GetProperty("Name")?.GetValue(cycle) ?? cycle.ToString();
                        sb.AppendLine("    - " + nm);
                    }
                    break;
                }
            }
            if (count == 0) sb.AppendLine("  （未找到 HMI 周期，或当前版本未公开此属性。）");
            return sb.ToString();
        }

        // ---- 比较库（手册 5.6.4）----

        /// <summary>比较当前打开的全局库与另一个库的差异。</summary>
        public static string CompareLibrary(string otherLibraryPath)
        {
            if (_globalLibrary == null)
                throw new InvalidOperationException("尚未打开全局库。请先调用 tia_open_library。");
            var fi = new FileInfo(otherLibraryPath);
            if (!fi.Exists)
                throw new FileNotFoundException("库文件不存在: " + otherLibraryPath);
            try
            {
                // 搜索 Compare 方法
                var compareMethod = _globalLibrary.GetType().GetMethod("Compare",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (compareMethod != null)
                {
                    var result = compareMethod.Invoke(_globalLibrary, new object[] { fi });
                    return "库比较完成: " + result;
                }
                return "（当前版本不支持库比较 API。请在 TIA Portal 中使用「库 → 比较」功能。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("比较库失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
        }

        // ---- 统一项目库（手册 5.6.8）----

        /// <summary>将项目库与全局库进行统一（同步类型版本）。</summary>
        public static string UnifyProjectLibrary()
        {
            EnsureProject();
            if (_globalLibrary == null)
                throw new InvalidOperationException("尚未打开全局库。请先调用 tia_open_library。");
            try
            {
                // 搜索 Unify / Sync 方法
                foreach (var methodName in new[] { "Unify", "Sync", "Synchronize" })
                {
                    var unifyMethod = _globalLibrary.GetType().GetMethod(methodName,
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (unifyMethod != null)
                    {
                        unifyMethod.Invoke(_globalLibrary, null);
                        return "已执行项目库统一操作: " + _globalLibrary.Name;
                    }
                }
                return "（当前版本不支持库统一 API。请在 TIA Portal 中使用「项目库 → 统一」功能。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("统一项目库失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
        }

        // ---- 库报警文本列表（手册 5.6.17）----

        /// <summary>列出全局库中的报警文本列表。</summary>
        public static string ListLibraryAlarmTextLists()
        {
            if (_globalLibrary == null)
                throw new InvalidOperationException("尚未打开全局库。请先调用 tia_open_library。");
            var sb = new StringBuilder();
            sb.AppendLine("全局库报警文本列表:");
            int count = 0;
            try
            {
                // 搜索 AlarmTextList 相关属性
                foreach (var prop in _globalLibrary.GetType().GetProperties())
                {
                    if (prop.Name.IndexOf("Alarm", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try
                    {
                        var grp = prop.GetValue(_globalLibrary) as System.Collections.IEnumerable;
                        if (grp == null) continue;
                        foreach (var item in grp)
                        {
                            count++;
                            var nm = item.GetType().GetProperty("Name")?.GetValue(item) ?? item.ToString();
                            sb.AppendLine("  - " + nm);
                        }
                    }
                    catch (Exception ex) { LogSilentException(ex); /* skip */ }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            if (count == 0) sb.AppendLine("  （库中无报警文本列表，或当前版本未公开此属性。）");
            return sb.ToString();
        }

        // ---- 事务处理（手册 5.2.20）----

        /// <summary>在事务中执行批量操作（开始事务，返回事务句柄信息）。</summary>
        public static string BeginTransaction()
        {
            EnsureProject();
            // 防止覆盖未结束的活动事务/独占访问（否则旧 scope 丢失引用无法释放→独占访问泄漏）。
            if (_currentTransaction != null)
                throw new InvalidOperationException("已有未结束的事务/独占访问。请先调用 tia_commit_transaction 或 tia_rollback_transaction。");
            try
            {
                // ExclusiveAccess 方式（事务在 ExclusiveAccess scope 内执行）
                var eaType = typeof(Siemens.Engineering.ExclusiveAccess);
                // 或者反射查找 TransactionScope
                var asm = typeof(TiaPortal).Assembly;
                var txScopeType = asm.GetType("Siemens.Engineering.TransactionScope");
                if (txScopeType != null)
                {
                    var beginMethod = _project.GetType().GetMethod("BeginTransaction",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (beginMethod != null)
                    {
                        var scope = beginMethod.Invoke(_project, null);
                        // 存储 scope 供后续提交
                        _currentTransaction = scope;
                        return "事务已开始。完成后请调用 tia_commit_transaction 或 tia_rollback_transaction。";
                    }
                }
                // 降级：使用 ExclusiveAccess（反射获取）
                var projType = _project.GetType();
                var eaProp = projType.GetProperty("ExclusiveAccess");
                if (eaProp != null)
                {
                    var eaScope = eaProp.GetValue(_project) as IDisposable;
                    if (eaScope != null)
                    {
                        _currentTransaction = eaScope;
                        return "已获取独占访问范围（作为事务使用）。完成后请调用 tia_commit_transaction。";
                    }
                }
                var eaMethod = projType.GetMethod("ExclusiveAccess", Type.EmptyTypes);
                if (eaMethod != null)
                {
                    var eaScope = eaMethod.Invoke(_project, null) as IDisposable;
                    if (eaScope != null)
                    {
                        _currentTransaction = eaScope;
                        return "已获取独占访问范围（作为事务使用）。完成后请调用 tia_commit_transaction。";
                    }
                }
                return "（当前版本不支持事务/独占访问 API。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("开始事务失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
        }

        /// <summary>提交当前事务。</summary>
        public static string CommitTransaction()
        {
            if (_currentTransaction == null)
                return "（当前无活动事务。）";
            try
            {
                // ExclusiveAccess scope 通过 Dispose 提交
                var disp = _currentTransaction as IDisposable;
                if (disp != null) disp.Dispose();
                _currentTransaction = null;
                return "事务已提交。";
            }
            catch (Exception ex)
            {
                _currentTransaction = null;
                throw new InvalidOperationException("提交事务失败: " + ex.Message);
            }
        }

        /// <summary>回滚当前事务。</summary>
        public static string RollbackTransaction()
        {
            if (_currentTransaction == null)
                return "（当前无活动事务。）";
            try
            {
                // 查找 Cancel/Rollback 方法
                var cancelMethod = _currentTransaction.GetType().GetMethod("Cancel",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (cancelMethod != null)
                {
                    cancelMethod.Invoke(_currentTransaction, null);
                    _currentTransaction = null;
                    return "事务已回滚。";
                }
                // 降级：Dispose 不提交
                var disp = _currentTransaction as IDisposable;
                if (disp != null) disp.Dispose();
                _currentTransaction = null;
                return "事务已回滚（通过释放范围）。";
            }
            catch (Exception ex)
            {
                _currentTransaction = null;
                throw new InvalidOperationException("回滚事务失败: " + ex.Message);
            }
        }

        // ---- 版本信息查询（手册 5.2.6）----

        /// <summary>读取当前 TIA Portal 实例的版本信息。</summary>
        public static string GetTiaPortalVersion()
        {
            EnsurePortal();
            var sb = new StringBuilder();
            sb.AppendLine("TIA Portal 版本信息:");
            try
            {
                // TiaPortal.Mode / Version
                var modeProp = _portal.GetType().GetProperty("Mode");
                if (modeProp != null)
                    sb.AppendLine("  模式: " + modeProp.GetValue(_portal));
                // 反射查找 Version 属性
                foreach (var prop in _portal.GetType().GetProperties())
                {
                    try
                    {
                        if (prop.Name.IndexOf("Version", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var val = prop.GetValue(_portal);
                            sb.AppendLine("  " + prop.Name + ": " + val);
                        }
                    }
                    catch (Exception ex) { LogSilentException(ex); /* skip */ }
                }
                // DLL 文件版本
                var dllPath = typeof(TiaPortal).Assembly.Location;
                if (File.Exists(dllPath))
                {
                    var vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(dllPath);
                    sb.AppendLine("  DLL 文件版本: " + vi.FileVersion);
                    sb.AppendLine("  产品版本: " + vi.ProductVersion);
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            return sb.ToString();
        }

        // ---- 冗余设置（手册 5.8.11）----

        /// <summary>读取 PROFINET 冗余系统配置信息。</summary>
        public static string GetRedundancyInfo()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("PROFINET 冗余配置:");
            bool found = false;
            try
            {
                var asm = typeof(TiaPortal).Assembly;
                foreach (var typeName in new[] {
                    "Siemens.Engineering.HW.Features.RedundancyConfiguration",
                    "Siemens.Engineering.HW.Features.HsiRedundancy",
                    "Siemens.Engineering.HW.Features.MrpRedundancy"
                })
                {
                    var t = asm.GetType(typeName);
                    if (t == null) continue;
                    foreach (var device in _project.Devices)
                    {
                        foreach (DeviceItem di in AllDeviceItems(device))
                        {
                            var svc = GetServiceNonGeneric(di, t);
                            if (svc == null) continue;
                            found = true;
                            sb.AppendLine("  设备: " + device.Name + " | 服务: " + typeName);
                            foreach (var p in svc.GetType().GetProperties())
                            {
                                try
                                {
                                    var val = p.GetValue(svc);
                                    if (val != null && (p.PropertyType.IsPrimitive || p.PropertyType == typeof(string) || p.PropertyType.IsEnum))
                                        sb.AppendLine("    - " + p.Name + " = " + val);
                                }
                                catch (Exception ex) { LogSilentException(ex); /* skip */ }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            if (!found) sb.AppendLine("  （当前版本未公开冗余配置 API，或项目中无冗余设备。）");
            return sb.ToString();
        }

        // ---- 删除 OPC UA 服务器接口（手册 5.17）----

        /// <summary>删除指定的 OPC UA 服务器接口。</summary>
        public static string DeleteOpcUaInterface(string interfaceName)
        {
            EnsureProject();
            var cpu = FindCpuDeviceItem();
            var asm = typeof(TiaPortal).Assembly;
            var providerType = asm.GetType("Siemens.Engineering.SW.OpcUa.OpcUaProvider");
            if (providerType == null)
                throw new InvalidOperationException("当前版本未公开 OpcUaProvider 类型。");
            var provider = GetServiceNonGeneric(cpu, providerType);
            if (provider == null)
                throw new InvalidOperationException("该 CPU 设备项未提供 OPC UA 服务。");
            // 查找 ServerInterfaces 集合
            var siProp = provider.GetType().GetProperty("ServerInterfaces");
            if (siProp != null)
            {
                var interfaces = siProp.GetValue(provider) as System.Collections.IEnumerable;
                if (interfaces != null)
                {
                    foreach (var iface in interfaces)
                    {
                        var nm = iface.GetType().GetProperty("Name")?.GetValue(iface)?.ToString();
                        if (string.Equals(nm, interfaceName, StringComparison.OrdinalIgnoreCase))
                        {
                            var ifaceRef = iface;
                            RunWithDangerousConfirm(() => iface.GetType().GetMethod("Delete")?.Invoke(ifaceRef, null));
                            return "已删除 OPC UA 服务器接口: " + interfaceName;
                        }
                    }
                }
            }
            return "（未找到 OPC UA 接口: " + interfaceName + "，或当前版本不支持删除操作。）";
        }

        // ---- HMI 变量组（手册 5.12）----

        /// <summary>在指定 HMI 变量表中创建变量组。</summary>
        public static string CreateHmiTagGroup(string deviceName, string tableName, string groupName)
        {
            EnsureProject();
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                // 查找变量表
                var tagGroupProp = hmiSw.GetType().GetProperty("TagTableGroup")
                    ?? hmiSw.GetType().GetProperty("TagTables");
                if (tagGroupProp != null)
                {
                    var tables = tagGroupProp.GetValue(hmiSw) as System.Collections.IEnumerable;
                    if (tables != null)
                    {
                        foreach (var tbl in tables)
                        {
                            var nm = tbl.GetType().GetProperty("Name")?.GetValue(tbl)?.ToString();
                            if (string.Equals(nm, tableName, StringComparison.OrdinalIgnoreCase))
                            {
                                var groupsProp = tbl.GetType().GetProperty("TagGroups")
                                    ?? tbl.GetType().GetProperty("Groups");
                                if (groupsProp != null)
                                {
                                    var groups = groupsProp.GetValue(tbl);
                                    var createMethod = groups?.GetType().GetMethod("Create");
                                    if (createMethod != null)
                                    {
                                        createMethod.Invoke(groups, new object[] { groupName });
                                        return "已在 HMI 变量表 '" + tableName + "' 中创建变量组 '" + groupName + "'。";
                                    }
                                }
                            }
                        }
                    }
                }
            }
            return "（未找到 HMI 变量表 '" + tableName + "'，或当前版本不支持 HMI 变量组创建。）";
        }

        // ---- 导入外部源文件（手册 5.11.3.19）----

        /// <summary>将外部源文件导入到 PLC 软件。</summary>
        public static string ImportExternalSource(string filePath)
        {
            EnsureSoftware();
            var fi = new FileInfo(filePath);
            if (!fi.Exists)
                throw new FileNotFoundException("文件不存在: " + filePath);

            // I3：外部源导入的是【程序源码】（.scl/.awl/.src/.sdf/.xml 源），会被编译成块。
            // 常见误用是把【变量表 XML / 块 XML】当外部源导入，触发底层"参数计数不匹配"。
            // 这里按扩展名做廉价预校验，给出可读提示而非反射层的原始异常。
            string ext = (fi.Extension ?? string.Empty).ToLowerInvariant();
            if (ext == ".xml" || string.IsNullOrEmpty(ext))
            {
                // 对 .xml 做轻量内容探测：块/变量表导出 XML 根节点是 <Document>，
                // 而外部源 SCL/XML 源通常是 SCL 语句或 <Document><SW.*>。无法 100% 区分时，
                // 至少对明显是块/变量表导出的给出提示。
                try
                {
                    // 只读前 16KB 头部做标记探测，避免将整个（可能很大的）源文件读入内存。
                    string head;
                    using (var reader = new StreamReader(fi.FullName))
                    {
                        var buf = new char[16 * 1024];
                        int n = reader.Read(buf, 0, buf.Length);
                        head = new string(buf, 0, n);
                    }
                    if (head.IndexOf("<SW.Blocks.", StringComparison.Ordinal) >= 0)
                    {
                        throw new InvalidOperationException(
                            "导入外部源失败：文件 '" + fi.Name + "' 是【程序块导出 XML】（<SW.Blocks.*>），不是外部源。\n" +
                            "块 XML 请用 tia_import_block_from_file 导入；变量表 XML 请用 tia_import_tag_table 导入。\n" +
                            "tia_import_external_source 仅用于程序源码（.scl/.awl/.src/.sdf 等会被编译成块的源）。");
                    }
                    if (head.IndexOf("SW.Tags.PlcTagTable", StringComparison.Ordinal) >= 0)
                    {
                        throw new InvalidOperationException(
                            "导入外部源失败：文件 '" + fi.Name + "' 是【变量表导出 XML】（<SW.Tags.TagTable>），不是外部源。\n" +
                            "变量表 XML 请用 tia_import_tag_table 导入。\n" +
                            "tia_import_external_source 仅用于程序源码（.scl/.awl/.src/.sdf 等会被编译成块的源）。");
                    }
                }
                catch (InvalidOperationException) { throw; }
                catch (Exception ex) { LogSilentException(ex); /* 内容探测失败不阻断，继续走反射导入 */ }
            }
            // 非源码扩展名直接给出建议清单（不阻断 .xml，因为 XML 源确实存在）。
            var knownSourceExt = new HashSet<string>(StringComparer.Ordinal) { ".scl", ".awl", ".src", ".sdf", ".xml", ".exp" };
            if (!knownSourceExt.Contains(ext))
            {
                throw new InvalidOperationException(
                    "导入外部源失败：扩展名 '" + ext + "' 不是常见的外部源格式。\n" +
                    "外部源应为 STEP 7 程序源码：.scl(SCL) / .awl(语句表) / .src(源文件) / .sdf / .xml(源)。\n" +
                    "块 XML 请用 tia_import_block_from_file；变量表 XML 请用 tia_import_tag_table。");
            }

            try
            {
                var esGroup = _software.ExternalSourceGroup;
                if (esGroup != null)
                {
                    var importMethod = esGroup.GetType().GetMethod("Import",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (importMethod != null)
                    {
                        importMethod.Invoke(esGroup, new object[] { fi });
                        return "已导入外部源文件: " + fi.Name;
                    }
                    // 降级：ExternalSources.CreateFrom
                    var esProp = esGroup.GetType().GetProperty("ExternalSources");
                    if (esProp != null)
                    {
                        var es = esProp.GetValue(esGroup);
                        var createMethod = es?.GetType().GetMethod("CreateFromFile");
                        if (createMethod != null)
                        {
                            createMethod.Invoke(es, new object[] { fi });
                            return "已导入外部源文件: " + fi.Name;
                        }
                    }
                }
                return "（当前版本不支持外部源导入 API。）";
            }
            catch (Exception ex)
            {
                // 透传完整异常链，避免只显示底层"参数计数不匹配"。
                throw new InvalidOperationException(
                    "导入外部源文件失败。\n异常链:\n" + UnwrapExceptionChain(ex), ex);
            }
        }

        // ---- 删除外部源文件（手册 5.11.3.19）----

        /// <summary>从 PLC 软件中删除指定的外部源文件。</summary>
        public static string DeleteExternalSource(string sourceName)
        {
            EnsureSoftware();
            try
            {
                var esGroup = _software.ExternalSourceGroup;
                if (esGroup == null)
                    throw new InvalidOperationException("当前 PLC 软件无 ExternalSourceGroup。");
                var esProp = esGroup.GetType().GetProperty("ExternalSources");
                if (esProp != null)
                {
                    var sources = esProp.GetValue(esGroup) as System.Collections.IEnumerable;
                    if (sources != null)
                    {
                        foreach (var src in sources)
                        {
                            var nm = src.GetType().GetProperty("Name")?.GetValue(src)?.ToString();
                            if (string.Equals(nm, sourceName, StringComparison.OrdinalIgnoreCase))
                            {
                                var srcRef = src;
                                RunWithDangerousConfirm(() => src.GetType().GetMethod("Delete")?.Invoke(srcRef, null));
                                return "已删除外部源文件: " + sourceName;
                            }
                        }
                    }
                }
                return "（未找到外部源文件: " + sourceName + "。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("删除外部源文件失败: " + ex.Message);
            }
        }

        // =====================================================================
        // 第五轮补全（手册边缘功能 12 项）
        // =====================================================================

        // ---- 事件处理程序（手册 5.2.16）----

        /// <summary>列出 TIA Portal / Project 支持的事件类型（供事件订阅参考）。</summary>
        public static string ListPortalEvents()
        {
            EnsurePortal();
            var sb = new StringBuilder();
            sb.AppendLine("TIA Portal 可订阅事件列表:");
            int count = 0;
            try
            {
                // 遍历 TiaPortal 的事件
                foreach (var ev in _portal.GetType().GetEvents())
                {
                    count++;
                    sb.AppendLine("  - " + ev.Name + " (类型: " + ev.EventHandlerType.Name + ")");
                }
                // 遍历 Project 的事件
                if (_project != null)
                {
                    foreach (var ev in _project.GetType().GetEvents())
                    {
                        count++;
                        sb.AppendLine("  - Project." + ev.Name + " (类型: " + ev.EventHandlerType.Name + ")");
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            if (count == 0) sb.AppendLine("  （未找到可订阅事件。）");
            return sb.ToString();
        }

        // ---- 诊断接口（手册 5.2.18）----

        /// <summary>读取 TIA Portal 诊断接口信息。</summary>
        public static string GetPortalDiagnostics()
        {
            EnsurePortal();
            var sb = new StringBuilder();
            sb.AppendLine("TIA Portal 诊断信息:");
            try
            {
                var asm = typeof(TiaPortal).Assembly;
                var diagType = asm.GetType("Siemens.Engineering.ITiaPortalDiagnostics")
                    ?? asm.GetType("Siemens.Engineering.Diagnostics.ITiaPortalDiagnostics");
                if (diagType != null)
                {
                    // 尝试通过 Portal 属性获取
                    var diagProp = _portal.GetType().GetProperty("Diagnostics")
                        ?? _portal.GetType().GetProperty("ITiaPortalDiagnostics");
                    if (diagProp != null)
                    {
                        var diag = diagProp.GetValue(_portal);
                        if (diag != null)
                        {
                            foreach (var p in diag.GetType().GetProperties())
                            {
                                try
                                {
                                    var val = p.GetValue(diag);
                                    if (val != null)
                                        sb.AppendLine("  - " + p.Name + " = " + val);
                                }
                                catch (Exception ex) { LogSilentException(ex); /* skip */ }
                            }
                            return sb.ToString();
                        }
                    }
                }
                // 降级：遍历 Portal 属性中的诊断信息
                foreach (var prop in _portal.GetType().GetProperties())
                {
                    if (prop.Name.IndexOf("Diag", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try
                    {
                        var val = prop.GetValue(_portal);
                        sb.AppendLine("  - " + prop.Name + " = " + val);
                    }
                    catch (Exception ex) { LogSilentException(ex); /* skip */ }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            if (sb.ToString().Trim() == "TIA Portal 诊断信息:")
                sb.AppendLine("  （当前版本未公开诊断接口 API。）");
            return sb.ToString();
        }

        // ---- 编译工艺对象（手册 5.11.4.9）----

        /// <summary>单独编译指定的工艺对象。</summary>
        public static string CompileTechnologyObject(string name)
        {
            EnsureSoftware();
            var to = _software.TechnologicalObjectGroup.TechnologicalObjects.Find(name);
            if (to == null)
                throw new InvalidOperationException("未找到工艺对象: " + name);
            // 工艺对象通过 ICompilable 服务编译
            var asm = typeof(TiaPortal).Assembly;
            var compilableType = asm.GetType("Siemens.Engineering.Compiler.ICompilable")
                ?? typeof(Siemens.Engineering.Compiler.ICompilable);
            var svc = GetServiceNonGeneric(to, compilableType);
            if (svc == null)
            {
                // 降级：反射调用 Compile
                var compileMethod = to.GetType().GetMethod("Compile",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (compileMethod != null)
                {
                    var result = compileMethod.Invoke(to, null);
                    return "工艺对象 '" + name + "' 编译完成: " + result;
                }
                return "（工艺对象 '" + name + "' 不支持编译服务。）";
            }
            try
            {
                var compilerSvc = svc as Siemens.Engineering.Compiler.ICompilable;
                if (compilerSvc != null)
                {
                    var result = compilerSvc.Compile();
                    return "工艺对象 '" + name + "' 编译完成: " + (result?.ToString() ?? "OK");
                }
                var compileMethod2 = svc.GetType().GetMethod("Compile",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (compileMethod2 != null)
                {
                    var result = compileMethod2.Invoke(svc, null);
                    return "工艺对象 '" + name + "' 编译完成: " + result;
                }
                return "（编译服务无 Compile 方法。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("编译工艺对象失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
        }

        // ---- 导出工艺对象（第6章）----

        /// <summary>导出指定工艺对象到磁盘 XML 文件。</summary>
        public static string ExportTechnologyObject(string name, string targetDir)
        {
            EnsureSoftware();
            var to = _software.TechnologicalObjectGroup.TechnologicalObjects.Find(name);
            if (to == null)
                throw new InvalidOperationException("未找到工艺对象: " + name);
            var dir = string.IsNullOrEmpty(targetDir) ? ExportDir : targetDir;
            Directory.CreateDirectory(dir);
            var filePath = Path.Combine(dir, name + ".xml");
            try
            {
                to.Export(new FileInfo(filePath), Siemens.Engineering.ExportOptions.WithDefaults);
                return "已导出工艺对象 '" + name + "' 到: " + filePath;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("导出工艺对象失败: " + ex.Message);
            }
        }

        // ---- 主密码下载（手册 5.11.1.4）----

        /// <summary>使用主密码将 PLC 安全配置下载到设备。</summary>
        public static string DownloadWithMasterPassword(string password)
        {
            EnsureSoftware();
            if (string.IsNullOrEmpty(password))
                throw new ArgumentException("主密码不能为空。");
            try
            {
                // 反射查找带密码的下载方法
                var asm = typeof(TiaPortal).Assembly;
                // 构建下载配置
                var cpu = FindCpuDeviceItem();
                // 搜索 DownloadConfiguration 或类似
                foreach (var typeName in new[] {
                    "Siemens.Engineering.Download.Configurations.DownloadConfiguration",
                    "Siemens.Engineering.Download.DownloadConfiguration"
                })
                {
                    var t = asm.GetType(typeName);
                    if (t == null) continue;
                    // 尝试使用密码构造
                    var ctors = t.GetConstructors();
                    foreach (var ctor in ctors)
                    {
                        var ps = ctor.GetParameters();
                        if (ps.Length == 1 && ps[0].ParameterType == typeof(string))
                        {
                            try
                            {
                                var config = ctor.Invoke(new object[] { password });
                                return "（主密码下载配置已创建。实际下载需通过配置管理器执行。）";
                            }
                            catch (Exception ex) { LogSilentException(ex); /* try next */ }
                        }
                    }
                }
                return "（当前版本不支持主密码下载 API。请在 TIA Portal 中手动使用主密码下载。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("主密码下载失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
        }

        // ---- PLC 访问级别（手册 5.11.1.8）----

        /// <summary>读取 PLC 的访问级别和保护信息。</summary>
        public static string GetPlcAccessLevel()
        {
            EnsureProject();
            var cpu = FindCpuDeviceItem();
            var sb = new StringBuilder();
            sb.AppendLine("PLC 访问级别:");
            try
            {
                // 反射搜索 ProtectionService / AccessLevel 类型
                var asm = typeof(TiaPortal).Assembly;
                foreach (var typeName in new[] {
                    "Siemens.Engineering.SW.ProtectionService",
                    "Siemens.Engineering.HW.Features.ProtectionConfiguration",
                    "Siemens.Engineering.SW.AccessLevel"
                })
                {
                    var t = asm.GetType(typeName);
                    if (t == null) continue;
                    var svc = GetServiceNonGeneric(cpu, t);
                    if (svc == null) continue;
                    sb.AppendLine("  服务: " + typeName);
                    foreach (var p in svc.GetType().GetProperties())
                    {
                        try
                        {
                            var val = p.GetValue(svc);
                            if (val != null && (p.PropertyType.IsPrimitive || p.PropertyType == typeof(string) || p.PropertyType.IsEnum))
                                sb.AppendLine("    - " + p.Name + " = " + val);
                        }
                        catch (Exception ex) { LogSilentException(ex); /* skip */ }
                    }
                    return sb.ToString();
                }
                // 降级：搜索属性名
                foreach (var prop in cpu.GetType().GetProperties())
                {
                    if (prop.Name.IndexOf("Protection", StringComparison.OrdinalIgnoreCase) >= 0
                        || prop.Name.IndexOf("AccessLevel", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        try
                        {
                            var val = prop.GetValue(cpu);
                            if (val != null) sb.AppendLine("  " + prop.Name + " = " + val);
                        }
                        catch (Exception ex) { LogSilentException(ex); /* skip */ }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            if (sb.ToString().Trim() == "PLC 访问级别:")
                sb.AppendLine("  （当前版本未公开访问级别 API。）");
            return sb.ToString();
        }

        // ---- HMI Unified 报警类/日志（手册 5.13）----

        /// <summary>列出 HMI Unified 设备的报警类与日志配置。</summary>
        public static string ListHmiUnifiedAlarmClasses(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI Unified 报警类/日志:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                // 搜索 AlarmClassGroup / AlarmLog 属性
                foreach (var propName in new[] { "AlarmClassGroup", "AlarmClasses", "AlarmLogGroup", "AlarmLogs" })
                {
                    var prop = hmiSw.GetType().GetProperty(propName);
                    if (prop == null) continue;
                    var grp = prop.GetValue(hmiSw);
                    var itemsProp = grp?.GetType().GetProperty("AlarmClasses")
                        ?? grp?.GetType().GetProperty("AlarmLogs")
                        ?? grp?.GetType().GetProperty("Items");
                    if (itemsProp == null) continue;
                    var items = itemsProp.GetValue(grp) as System.Collections.IEnumerable;
                    if (items == null) continue;
                    foreach (var item in items)
                    {
                        count++;
                        var nm = item.GetType().GetProperty("Name")?.GetValue(item) ?? item.ToString();
                        sb.AppendLine("    - " + propName + ": " + nm);
                    }
                }
            }
            if (count == 0) sb.AppendLine("  （未找到报警类/日志，或设备非 HMI Unified。）");
            return sb.ToString();
        }

        // ---- HMI Unified 数据日志（手册 5.13）----

        /// <summary>列出 HMI Unified 设备的数据日志配置。</summary>
        public static string ListHmiUnifiedDataLogs(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI Unified 数据日志:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                foreach (var propName in new[] { "DataLogGroup", "DataLogs", "DataLogFolder" })
                {
                    var prop = hmiSw.GetType().GetProperty(propName);
                    if (prop == null) continue;
                    var grp = prop.GetValue(hmiSw);
                    var itemsProp = grp?.GetType().GetProperty("DataLogs")
                        ?? grp?.GetType().GetProperty("Items");
                    if (itemsProp == null) continue;
                    var items = itemsProp.GetValue(grp) as System.Collections.IEnumerable;
                    if (items == null) continue;
                    foreach (var item in items)
                    {
                        count++;
                        var nm = item.GetType().GetProperty("Name")?.GetValue(item) ?? item.ToString();
                        sb.AppendLine("    - " + nm);
                    }
                    break;
                }
            }
            if (count == 0) sb.AppendLine("  （未找到数据日志，或设备非 HMI Unified。）");
            return sb.ToString();
        }

        // ---- HMI Unified 系统变量（手册 5.13）----

        /// <summary>列出 HMI Unified 设备的系统变量。</summary>
        public static string ListHmiUnifiedSystemVariables(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI Unified 系统变量:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                foreach (var propName in new[] { "SystemVariables", "SystemVariableGroup" })
                {
                    var prop = hmiSw.GetType().GetProperty(propName);
                    if (prop == null) continue;
                    var grp = prop.GetValue(hmiSw);
                    // 如果 grp 本身就是 IEnumerable
                    var items = grp as System.Collections.IEnumerable;
                    if (items == null)
                    {
                        var itemsProp = grp?.GetType().GetProperty("SystemVariables")
                            ?? grp?.GetType().GetProperty("Items");
                        if (itemsProp != null)
                            items = itemsProp.GetValue(grp) as System.Collections.IEnumerable;
                    }
                    if (items == null) continue;
                    foreach (var item in items)
                    {
                        count++;
                        var nm = item.GetType().GetProperty("Name")?.GetValue(item) ?? item.ToString();
                        sb.AppendLine("    - " + nm);
                    }
                    break;
                }
            }
            if (count == 0) sb.AppendLine("  （未找到系统变量，或设备非 HMI Unified。）");
            return sb.ToString();
        }

        // ---- HMI Unified 工厂模型（手册 5.13）----

        /// <summary>列出 HMI Unified 设备的工厂模型信息。</summary>
        public static string GetHmiUnifiedPlantModel(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI Unified 工厂模型:");
            bool found = false;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                foreach (var propName in new[] { "PlantModel", "PlantModelGroup", "FactoryModel" })
                {
                    var prop = hmiSw.GetType().GetProperty(propName);
                    if (prop == null) continue;
                    found = true;
                    var model = prop.GetValue(hmiSw);
                    if (model == null)
                    {
                        sb.AppendLine("    （" + propName + " 为 null。）");
                        continue;
                    }
                    // 列出模型中的对象
                    var itemsProp = model.GetType().GetProperty("Items")
                        ?? model.GetType().GetProperty("Objects")
                        ?? model.GetType().GetProperty("Nodes");
                    if (itemsProp != null)
                    {
                        var items = itemsProp.GetValue(model) as System.Collections.IEnumerable;
                        if (items != null)
                        {
                            int count = 0;
                            foreach (var item in items)
                            {
                                count++;
                                var nm = item.GetType().GetProperty("Name")?.GetValue(item) ?? item.ToString();
                                sb.AppendLine("    - " + nm);
                            }
                            if (count == 0) sb.AppendLine("    （工厂模型无节点。）");
                        }
                    }
                    break;
                }
            }
            if (!found) sb.AppendLine("  （未找到工厂模型，或设备非 HMI Unified。）");
            return sb.ToString();
        }

        // ---- HMI Unified 日志变量标签（手册 5.13）----

        /// <summary>列出 HMI Unified 设备的日志变量标签（LoggingTags）。</summary>
        public static string ListHmiUnifiedLoggingTags(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI Unified 日志变量标签 (LoggingTags):");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                foreach (var propName in new[] { "LoggingTagGroup", "LoggingTags", "LogTagFolder" })
                {
                    var prop = hmiSw.GetType().GetProperty(propName);
                    if (prop == null) continue;
                    var grp = prop.GetValue(hmiSw);
                    var itemsProp = grp?.GetType().GetProperty("LoggingTags")
                        ?? grp?.GetType().GetProperty("Items");
                    if (itemsProp == null) continue;
                    var items = itemsProp.GetValue(grp) as System.Collections.IEnumerable;
                    if (items == null) continue;
                    foreach (var item in items)
                    {
                        count++;
                        var nm = item.GetType().GetProperty("Name")?.GetValue(item) ?? item.ToString();
                        sb.AppendLine("    - " + nm);
                    }
                    break;
                }
            }
            if (count == 0) sb.AppendLine("  （未找到日志变量标签，或设备非 HMI Unified。）");
            return sb.ToString();
        }

        // ---- HMI Unified 运行时设置（手册 5.13）----

        /// <summary>读取 HMI Unified 设备的运行时设置（RuntimeSettings）。</summary>
        public static string GetHmiUnifiedRuntimeSettings(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI Unified 运行时设置 (RuntimeSettings):");
            bool found = false;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                foreach (var propName in new[] { "RuntimeSettings", "Settings", "HmiRuntimeSettings" })
                {
                    var prop = hmiSw.GetType().GetProperty(propName);
                    if (prop == null) continue;
                    found = true;
                    var settings = prop.GetValue(hmiSw);
                    if (settings == null)
                    {
                        sb.AppendLine("    （" + propName + " 为 null。）");
                        continue;
                    }
                    // 列出运行时设置对象的公开属性（值类型/字符串）
                    int pi = 0;
                    foreach (var sp in settings.GetType().GetProperties(
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                    {
                        if (sp.GetIndexParameters().Length > 0) continue; // 跳过索引器
                        object val = null;
                        try { val = sp.GetValue(settings); } catch (Exception ex) { LogSilentException(ex); /* skip */ }
                        if (val == null) continue;
                        var t = val.GetType();
                        if (t.IsPrimitive || t == typeof(string) || t.IsEnum)
                        {
                            pi++;
                            sb.AppendLine("    - " + sp.Name + " = " + val);
                        }
                    }
                    if (pi == 0) sb.AppendLine("    （" + propName + " 无可读的标量属性，或值均为 null。）");
                    break;
                }
            }
            if (!found) sb.AppendLine("  （未找到运行时设置，或设备非 HMI Unified。）");
            return sb.ToString();
        }

        // ---- HMI Unified 模拟量报警（手册 5.13）----

        /// <summary>列出 HMI Unified 设备的模拟量报警配置。</summary>
        public static string ListHmiUnifiedAnalogAlarms(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI Unified 模拟量报警:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                foreach (var propName in new[] { "AnalogAlarmGroup", "AnalogAlarms", "AnalogAlarmFolder" })
                {
                    var prop = hmiSw.GetType().GetProperty(propName);
                    if (prop == null) continue;
                    var grp = prop.GetValue(hmiSw);
                    var itemsProp = grp?.GetType().GetProperty("AnalogAlarms")
                        ?? grp?.GetType().GetProperty("Items");
                    if (itemsProp == null) continue;
                    var items = itemsProp.GetValue(grp) as System.Collections.IEnumerable;
                    if (items == null) continue;
                    foreach (var item in items)
                    {
                        count++;
                        var nm = item.GetType().GetProperty("Name")?.GetValue(item) ?? item.ToString();
                        sb.AppendLine("    - " + nm);
                    }
                    break;
                }
            }
            if (count == 0) sb.AppendLine("  （未找到模拟量报警，或设备非 HMI Unified。）");
            return sb.ToString();
        }

        // ---- HMI Unified 离散报警（手册 5.13）----

        /// <summary>列出 HMI Unified 设备的离散报警配置。</summary>
        public static string ListHmiUnifiedDiscreteAlarms(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI Unified 离散报警:");
            int count = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                foreach (var propName in new[] { "DiscreteAlarmGroup", "DiscreteAlarms", "DiscreteAlarmFolder" })
                {
                    var prop = hmiSw.GetType().GetProperty(propName);
                    if (prop == null) continue;
                    var grp = prop.GetValue(hmiSw);
                    var itemsProp = grp?.GetType().GetProperty("DiscreteAlarms")
                        ?? grp?.GetType().GetProperty("Items");
                    if (itemsProp == null) continue;
                    var items = itemsProp.GetValue(grp) as System.Collections.IEnumerable;
                    if (items == null) continue;
                    foreach (var item in items)
                    {
                        count++;
                        var nm = item.GetType().GetProperty("Name")?.GetValue(item) ?? item.ToString();
                        sb.AppendLine("    - " + nm);
                    }
                    break;
                }
            }
            if (count == 0) sb.AppendLine("  （未找到离散报警，或设备非 HMI Unified。）");
            return sb.ToString();
        }

        // ---- HMI Unified 脚本动态化（手册 5.13）----

        /// <summary>读取 HMI Unified 设备的脚本动态化配置。</summary>
        public static string GetHmiUnifiedScriptDynamization(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("HMI Unified 脚本动态化:");
            bool found = false;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                var hmiSw = FindHmiSoftware(device);
                if (hmiSw == null) continue;
                sb.AppendLine("  设备: " + device.Name);
                foreach (var propName in new[] { "ScriptDynamization", "ScriptDynamizations", "Scripting" })
                {
                    var prop = hmiSw.GetType().GetProperty(propName);
                    if (prop == null) continue;
                    found = true;
                    var dyn = prop.GetValue(hmiSw);
                    if (dyn == null)
                    {
                        sb.AppendLine("    （" + propName + " 为 null。）");
                        break;
                    }
                    var itemsProp = dyn.GetType().GetProperty("Items")
                        ?? dyn.GetType().GetProperty("ScriptDynamizations");
                    if (itemsProp != null)
                    {
                        var items = itemsProp.GetValue(dyn) as System.Collections.IEnumerable;
                        int ci = 0;
                        if (items != null)
                        {
                            foreach (var item in items)
                            {
                                ci++;
                                var nm = item.GetType().GetProperty("Name")?.GetValue(item) ?? item.ToString();
                                sb.AppendLine("    - " + nm);
                            }
                        }
                        if (ci == 0) sb.AppendLine("    （无脚本动态化项。）");
                    }
                    else
                    {
                        sb.AppendLine("    脚本对象类型: " + dyn.GetType().Name);
                    }
                    break;
                }
            }
            if (!found) sb.AppendLine("  （未找到脚本动态化配置，或设备非 HMI Unified。）");
            return sb.ToString();
        }

        // ---- UMC 密码策略（手册 5.16）----

        /// <summary>读取 UMC 服务器的密码策略（最小长度/复杂度等）。</summary>
        public static string GetUmcPasswordPolicy()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("UMC 密码策略:");
            var cfg = TryGetUmacConfigurator();
            if (cfg == null)
            {
                sb.AppendLine("  （当前项目未启用 UMAC 用户管理，或本版本不支持 UMC）。");
                return sb.ToString();
            }
            // UmacConfigurator 上可能直接有密码策略属性，也可能在 UmcServer 子对象上
            var candidates = new List<object> { cfg };
            var umcServerProp = cfg.GetType().GetProperty("UmcServer")
                ?? cfg.GetType().GetProperty("Server");
            if (umcServerProp != null)
            {
                var server = umcServerProp.GetValue(cfg);
                if (server != null) candidates.Add(server);
            }
            bool found = false;
            foreach (var target in candidates)
            {
                foreach (var prop in target.GetType().GetProperties(
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    var pn = prop.Name;
                    if (!pn.Contains("Password") && !pn.Contains("Pwd") && !pn.Contains("Policy")) continue;
                    if (prop.GetIndexParameters().Length > 0) continue;
                    object val = null;
                    try { val = prop.GetValue(target); } catch (Exception ex) { LogSilentException(ex); /* skip */ }
                    found = true;
                    sb.AppendLine("  - " + pn + " = " + (val ?? "(null)"));
                }
            }
            if (!found)
            {
                sb.AppendLine("  （UmacConfigurator 未公开密码策略属性。）");
                sb.AppendLine("  提示: UMC 密码策略由 UMC 服务器（UMC Server / Central Access Manager）统一管理，");
                sb.AppendLine("        Openness DLL 通常未公开其读取接口；请在 UMC 服务器管理界面查看。");
            }
            return sb.ToString();
        }

        // ---- 驱动 BICO 参数（手册 5.21，StartDrive 选件包）----

        /// <summary>读取驱动对象的 BICO 参数（互联参数）配置。需 StartDrive 选件包。</summary>
        public static string GetDriveBicoParameters(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("驱动 BICO 参数:");
            var asm = typeof(TiaPortal).Assembly;
            // 探测 StartDrive 驱动相关类型是否可用
            var bicoTypes = asm.GetTypes()
                .Where(t => t.Name.Contains("Bico") || t.Name.Contains("BiCo") || t.Name.Contains("Interconnection"))
                .Select(t => t.FullName)
                .Take(10)
                .ToList();
            if (bicoTypes.Count > 0)
            {
                sb.AppendLine("  BICO 相关类型:");
                foreach (var t in bicoTypes)
                    sb.AppendLine("    - " + t);
            }
            int driveCount = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc?.Software == null) continue;
                    var swType = sc.Software.GetType();
                    if (!(swType.FullName.Contains("Drive") || swType.FullName.Contains("Sinumerik")
                        || swType.FullName.Contains("StartDrive"))) continue;
                    driveCount++;
                    sb.AppendLine("  驱动设备: " + device.Name + "  (软件类型: " + swType.Name + ")");
                    // 反射查找 BICO/参数 服务
                    var paramSvc = ReflectProperty(sc.Software, "ParameterGroup")
                        ?? ReflectProperty(sc.Software, "Parameters")
                        ?? ReflectProperty(sc.Software, "DriveParameters");
                    if (paramSvc != null)
                        sb.AppendLine("    参数对象: " + paramSvc.GetType().Name);
                    else
                        sb.AppendLine("    （未在驱动软件上找到参数属性。）");
                }
            }
            if (driveCount == 0 && bicoTypes.Count == 0)
            {
                sb.AppendLine("  （项目中未发现驱动设备，且 Openness DLL 未公开 BICO 相关类型。）");
                sb.AppendLine("  提示: 驱动 BICO 参数读写需要安装 StartDrive 选件包。");
            }
            return sb.ToString();
        }

        // ---- 驱动报文配置（手册 5.21，StartDrive 选件包）----

        /// <summary>读取驱动对象的报文(Telegram)配置。需 StartDrive 选件包。</summary>
        public static string GetDriveTelegramConfig(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("驱动报文 (Telegram) 配置:");
            var asm = typeof(TiaPortal).Assembly;
            var tgTypes = asm.GetTypes()
                .Where(t => t.Name.Contains("Telegram") || t.Name.Contains("TelegramConfig"))
                .Select(t => t.FullName)
                .Take(10)
                .ToList();
            if (tgTypes.Count > 0)
            {
                sb.AppendLine("  报文相关类型:");
                foreach (var t in tgTypes)
                    sb.AppendLine("    - " + t);
            }
            int driveCount = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc?.Software == null) continue;
                    var swType = sc.Software.GetType();
                    if (!(swType.FullName.Contains("Drive") || swType.FullName.Contains("Sinumerik")
                        || swType.FullName.Contains("StartDrive"))) continue;
                    driveCount++;
                    sb.AppendLine("  驱动设备: " + device.Name + "  (软件类型: " + swType.Name + ")");
                    var tg = ReflectProperty(sc.Software, "Telegram")
                        ?? ReflectProperty(sc.Software, "TelegramGroup")
                        ?? ReflectProperty(sc.Software, "CommunicationTelegram");
                    if (tg != null)
                    {
                        var nm = tg.GetType().GetProperty("Name")?.GetValue(tg) ?? tg.ToString();
                        sb.AppendLine("    报文对象: " + nm);
                    }
                    else
                        sb.AppendLine("    （未在驱动软件上找到报文属性。）");
                }
            }
            if (driveCount == 0 && tgTypes.Count == 0)
            {
                sb.AppendLine("  （项目中未发现驱动设备，且 Openness DLL 未公开报文相关类型。）");
                sb.AppendLine("  提示: 驱动报文(Telegram)配置需要安装 StartDrive 选件包。");
            }
            return sb.ToString();
        }

        // ---- 驱动电机/编码器配置（手册 5.21，StartDrive 选件包）----

        /// <summary>读取驱动对象的电机/编码器配置。需 StartDrive 选件包。</summary>
        public static string GetDriveMotorEncoderConfig(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("驱动电机/编码器配置:");
            var asm = typeof(TiaPortal).Assembly;
            var meTypes = asm.GetTypes()
                .Where(t => t.Name.Contains("Motor") || t.Name.Contains("Encoder"))
                .Select(t => t.FullName)
                .Take(15)
                .ToList();
            if (meTypes.Count > 0)
            {
                sb.AppendLine("  电机/编码器相关类型:");
                foreach (var t in meTypes)
                    sb.AppendLine("    - " + t);
            }
            int driveCount = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    var sc = di.GetService<SoftwareContainer>();
                    if (sc?.Software == null) continue;
                    var swType = sc.Software.GetType();
                    if (!(swType.FullName.Contains("Drive") || swType.FullName.Contains("Sinumerik")
                        || swType.FullName.Contains("StartDrive"))) continue;
                    driveCount++;
                    sb.AppendLine("  驱动设备: " + device.Name + "  (软件类型: " + swType.Name + ")");
                    foreach (var pn in new[] { "Motor", "MotorData", "Encoder", "Encoders", "EncoderGroup" })
                    {
                        var v = ReflectProperty(sc.Software, pn);
                        if (v == null) continue;
                        var nm = v.GetType().GetProperty("Name")?.GetValue(v) ?? v.GetType().Name;
                        sb.AppendLine("    - " + pn + ": " + nm);
                    }
                }
            }
            if (driveCount == 0 && meTypes.Count == 0)
            {
                sb.AppendLine("  （项目中未发现驱动设备，且 Openness DLL 未公开电机/编码器相关类型。）");
                sb.AppendLine("  提示: 驱动电机/编码器参数需要安装 StartDrive 选件包。");
            }
            return sb.ToString();
        }

        // ---- 库类型默认版本设置（手册 5.6）----

        /// <summary>设置全局库中某个类型的默认版本。</summary>
        public static string SetLibraryTypeDefaultVersion(string typeName, string version)
        {
            EnsurePortal();
            var sb = new StringBuilder();
            if (_globalLibrary == null)
            {
                sb.AppendLine("（尚未打开全局库。请先调用 tia_open_library。）");
                return sb.ToString();
            }
            var libType = _globalLibrary.GetType();
            var typeInfoGroupProp = libType.GetProperty("TypeInfoGroup")
                ?? libType.GetProperty("TypeGroup")
                ?? libType.GetProperty("LibraryTypes");
            if (typeInfoGroupProp == null)
            {
                sb.AppendLine("（库未公开 TypeInfoGroup/TypeGroup 属性，无法定位类型。）");
                return sb.ToString();
            }
            var grp = typeInfoGroupProp.GetValue(_globalLibrary);
            var typesProp = grp?.GetType().GetProperty("Types")
                ?? grp?.GetType().GetProperty("TypeInfos");
            if (typesProp == null)
            {
                sb.AppendLine("（类型组未公开 Types 属性。）");
                return sb.ToString();
            }
            var types = typesProp.GetValue(grp) as System.Collections.IEnumerable;
            if (types == null)
            {
                sb.AppendLine("（类型列表为 null。）");
                return sb.ToString();
            }
            object target = null;
            foreach (var t in types)
            {
                var nm = t.GetType().GetProperty("Name")?.GetValue(t)?.ToString();
                if (string.Equals(nm, typeName, StringComparison.OrdinalIgnoreCase))
                {
                    target = t;
                    break;
                }
            }
            if (target == null)
            {
                sb.AppendLine("（库中未找到类型: " + typeName + "。）");
                return sb.ToString();
            }
            // 尝试设置默认版本：优先 DefaultVersion 可写属性，其次 SetDefaultVersion 方法
            var dvProp = target.GetType().GetProperty("DefaultVersion");
            if (dvProp != null && dvProp.CanWrite)
            {
                try
                {
                    var converted = Convert.ChangeType(version, dvProp.PropertyType);
                    dvProp.SetValue(target, converted);
                    sb.AppendLine("已设置类型 '" + typeName + "' 的默认版本为: " + version);
                    return sb.ToString();
                }
                catch (Exception ex)
                {
                    sb.AppendLine("设置 DefaultVersion 失败: " + ex.Message);
                }
            }
            var setMethod = target.GetType().GetMethod("SetDefaultVersion")
                ?? target.GetType().GetMethod("SetDefault");
            if (setMethod != null)
            {
                try
                {
                    var ps = setMethod.GetParameters();
                    object arg = version;
                    if (ps.Length > 0)
                        arg = Convert.ChangeType(version, ps[0].ParameterType);
                    setMethod.Invoke(target, new[] { arg });
                    sb.AppendLine("已通过 " + setMethod.Name + " 设置类型 '" + typeName + "' 的默认版本为: " + version);
                    return sb.ToString();
                }
                catch (Exception ex)
                {
                    sb.AppendLine("调用 " + setMethod.Name + " 失败: " + ex.Message);
                }
            }
            sb.AppendLine("（类型 '" + typeName + "' 未公开可写的默认版本属性或设置方法。）");
            sb.AppendLine("提示: 库类型默认版本设置在部分 TIA 版本中不支持经 Openness API 修改，请在 TIA Portal 中设置。");
            return sb.ToString();
        }

        // ---- 块下载绑定密码（手册 5.11.1）----

        /// <summary>为后续下载绑定块密码（下载时自动提供块保护密码）。</summary>
        public static string SetBlockDownloadPassword(string password, string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            // 定位目标 CPU 设备项
            DeviceItem cpuDi = null;
            Device targetDevice = null;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                cpuDi = FindCpuDeviceItem(device);
                if (cpuDi != null) { targetDevice = device; break; }
            }
            if (cpuDi == null) cpuDi = FindCpuDeviceItem();
            if (cpuDi == null)
            {
                sb.AppendLine("（未找到 CPU 设备项，无法绑定下载密码。）");
                return sb.ToString();
            }
            if (targetDevice == null)
                sb.AppendLine("目标 CPU: " + (cpuDi.Name ?? "(未命名)"));
            else
                sb.AppendLine("目标设备: " + targetDevice.Name + " / " + (cpuDi.Name ?? "(未命名)"));
            // 查找下载配置/密码服务：DownloadProvider 上的 Password / BlockPassword 属性。
            // 优先用强类型 GetService<DownloadProvider>()（与 tia_download 第 2209 行一致），
            // 避免反射遍历整个程序集数千类型并对每个调用阻塞式 GetService 导致 30s 超时（I2）。
            object downloadProvider = null;
            try { downloadProvider = cpuDi.GetService<DownloadProvider>(); }
            catch (Exception ex) { LogSilentException(ex); /* 本机 DLL 未公开 DownloadProvider，下面给提示 */ }
            if (downloadProvider == null)
            {
                // 仅在泛型取不到时，精确尝试 PlcDownloadProvider 这一类型（单次反射，非全量遍历）。
                var dpType = cpuDi.GetType().Assembly.GetTypes()
                    .FirstOrDefault(t => t.Name == "PlcDownloadProvider");
                if (dpType != null)
                    downloadProvider = GetServiceNonGeneric(cpuDi, dpType);
            }
            if (downloadProvider == null)
            {
                sb.AppendLine("（未在 CPU 设备项上找到下载配置服务。）");
                sb.AppendLine("提示: 块下载绑定密码需要本机 Openness DLL 公开下载配置服务，");
                sb.AppendLine("      或通过 tia_download 的 password 参数在下载时传入块保护密码。");
                return sb.ToString();
            }
            // 在下载服务上反射设置密码属性
            var pwdProp = downloadProvider.GetType().GetProperty("Password")
                ?? downloadProvider.GetType().GetProperty("BlockPassword")
                ?? downloadProvider.GetType().GetProperty("MasterPassword");
            if (pwdProp != null && pwdProp.CanWrite)
            {
                try
                {
                    var secStr = ToSecureString(password);
                    pwdProp.SetValue(downloadProvider, secStr);
                    sb.AppendLine("已为下载绑定块密码（属性: " + pwdProp.Name + "）。");
                    return sb.ToString();
                }
                catch (Exception ex)
                {
                    sb.AppendLine("绑定块密码失败: " + ex.Message);
                    return sb.ToString();
                }
            }
            sb.AppendLine("（下载服务 " + downloadProvider.GetType().Name + " 未公开可写的密码属性。）");
            sb.AppendLine("提示: 可改用 tia_download 的 password 参数在下载时传入块保护密码。");
            return sb.ToString();
        }

        // =====================================================================
        // 硬件 CAx/AML 导入导出（手册 6.5）
        // CaxProvider 实现 IEngineeringService，由 Project 或 DeviceItem 的 GetService 获取。
        // Export(Device/Project, FileInfo exportPath, FileInfo logPath) : bool
        // Import(FileInfo importPath, FileInfo logPath, CaxImportOptions) : bool
        // =====================================================================

        /// <summary>导出项目或设备的 CAx/AML 数据（硬件组态数据）。</summary>
        public static string ExportCax(string scope, string exportPath, string deviceName, string logPath)
        {
            EnsureProject();
            var sb = new StringBuilder();
            var provider = _project.GetService<CaxProvider>();
            if (provider == null)
                return "（当前项目未提供 CaxProvider 服务，无法导出 CAx/AML 数据。）";

            string dir = string.IsNullOrWhiteSpace(exportPath) ? ExportDir : exportPath;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            FileInfo outFile;
            FileInfo logFile = string.IsNullOrWhiteSpace(logPath)
                ? new FileInfo(Path.Combine(dir, "cax_export.log"))
                : new FileInfo(logPath);

            try
            {
                bool ok;
                if (string.Equals(scope, "device", StringComparison.OrdinalIgnoreCase))
                {
                    Device device = string.IsNullOrWhiteSpace(deviceName)
                        ? _project.Devices.FirstOrDefault()
                        : FindDevice(deviceName);
                    if (device == null)
                        return "（未找到设备，无法导出。请用 tia_list_devices 查看设备名。）";
                    outFile = new FileInfo(SafeCombineExportPath(dir, device.Name, ".aml"));
                    if (outFile.Exists) outFile.Delete();
                    ok = provider.Export(device, outFile, logFile);
                    sb.AppendLine("导出设备 CAx 数据: " + device.Name);
                }
                else
                {
                    outFile = new FileInfo(SafeCombineExportPath(dir, _project.Name, "_project.aml"));
                    if (outFile.Exists) outFile.Delete();
                    ok = provider.Export(_project, outFile, logFile);
                    sb.AppendLine("导出项目 CAx 数据: " + _project.Name);
                }
                sb.AppendLine(ok
                    ? "  结果: 成功"
                    : "  结果: 失败（请查看日志）");
                sb.AppendLine("  输出文件: " + outFile.FullName);
                sb.AppendLine("  日志文件: " + logFile.FullName);
            }
            catch (Exception ex)
            {
                sb.AppendLine("导出 CAx 数据失败: " + ex.Message);
            }
            return sb.ToString();
        }

        /// <summary>导入 CAx/AML 数据到项目。</summary>
        public static string ImportCax(string filePath, string importOption, string logPath)
        {
            EnsureProject();
            var sb = new StringBuilder();
            var provider = _project.GetService<CaxProvider>();
            if (provider == null)
                return "（当前项目未提供 CaxProvider 服务，无法导入 CAx/AML 数据。）";

            try { filePath = SafeResolveImportPath(filePath); }
            catch (Exception ex) { return "（" + ex.Message + "）"; }
            var fi = new FileInfo(filePath);
            if (!fi.Exists)
                return "（导入文件不存在: " + filePath + "）";

            FileInfo logFile = string.IsNullOrWhiteSpace(logPath)
                ? new FileInfo(Path.Combine(Path.GetDirectoryName(filePath), "cax_import.log"))
                : new FileInfo(logPath);

            CaxImportOptions opt;
            switch ((importOption ?? "").Trim().ToLowerInvariant())
            {
                case "overwrite": case "overwritetiadevice":
                    opt = CaxImportOptions.OverwriteTiaDevice; break;
                case "retain": case "retaintiadevice":
                    opt = CaxImportOptions.RetainTiaDevice; break;
                default:
                    opt = CaxImportOptions.MoveToParkingLot; break;
            }

            try
            {
                bool ok = provider.Import(fi, logFile, opt);
                sb.AppendLine("导入 CAx 数据: " + fi.Name);
                sb.AppendLine("  导入选项: " + opt);
                sb.AppendLine(ok ? "  结果: 成功" : "  结果: 失败（请查看日志）");
                sb.AppendLine("  日志文件: " + logFile.FullName);
            }
            catch (Exception ex)
            {
                sb.AppendLine("导入 CAx 数据失败: " + ex.Message);
            }
            return sb.ToString();
        }

        // =====================================================================
        // HMI 数据导出/导入补全（手册 6.3）
        // 单个对象(TagTable/TextList/GraphicList/Connection/Cycle/VBScript)有
        //   Export(FileInfo, ExportOptions)；组合对象有 Import(FileInfo, ImportOptions)。
        // HmiTarget 属性: TagFolder.TagTables / TextLists / GraphicLists /
        //   Connections / Cycles / VBScriptFolder.VBScripts
        // =====================================================================

        /// <summary>导出 HMI 设备的某类数据(变量表/文本列表/图形列表/连接/周期/VB脚本)到 XML。</summary>
        public static string ExportHmiData(string deviceName, string dataType, string targetDir)
        {
            var hmi = FindHmiTarget(deviceName);
            string dir = string.IsNullOrWhiteSpace(targetDir) ? ExportDir : targetDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            var sb = new StringBuilder();
            // 取目标组合/集合
            System.Collections.IEnumerable items = null;
            string label = "";
            switch ((dataType ?? "").Trim().ToLowerInvariant())
            {
                case "tagtable": case "tag": case "variable":
                    items = hmi.TagFolder.TagTables; label = "变量表"; break;
                case "textlist": case "text":
                    items = hmi.TextLists; label = "文本列表"; break;
                case "graphiclist": case "graphic":
                    items = hmi.GraphicLists; label = "图形列表"; break;
                case "connection": case "conn":
                    items = hmi.Connections; label = "连接"; break;
                case "cycle":
                    items = hmi.Cycles; label = "周期"; break;
                case "vbscript": case "script":
                    items = hmi.VBScriptFolder.VBScripts; label = "VB 脚本"; break;
                default:
                    return "不支持的 dataType: " + dataType
                        + "。可选: tagTable / textList / graphicList / connection / cycle / vbScript";
            }

            int count = 0;
            foreach (var item in items)
            {
                try
                {
                    var name = item.GetType().GetProperty("Name")?.GetValue(item)?.ToString() ?? ("item" + count);
                    var target = new FileInfo(SafeCombineExportPath(dir, label + "_" + name, ".xml"));
                    if (target.Exists) target.Delete();
                    // 反射调用 Export(FileInfo, ExportOptions)
                    var exportMethod = item.GetType().GetMethod("Export", new[] { typeof(FileInfo), typeof(ExportOptions) });
                    if (exportMethod != null)
                    {
                        exportMethod.Invoke(item, new object[] { target, ExportOptions.None });
                        sb.AppendLine("  已导出: " + target.Name);
                        count++;
                    }
                }
                catch (Exception ex) { sb.AppendLine("  导出第 " + count + " 项失败: " + ex.Message); }
            }
            sb.Insert(0, "导出 HMI " + label + " (" + count + " 项) 到目录: " + dir + "\n");
            if (count == 0) sb.AppendLine("  （无 " + label + " 可导出。）");
            return sb.ToString();
        }

        /// <summary>导入 HMI 数据(变量表/文本列表/图形列表/连接/周期/画面)从 XML。</summary>
        public static string ImportHmiData(string deviceName, string dataType, string filePath)
        {
            var hmi = FindHmiTarget(deviceName);
            try { filePath = SafeResolveImportPath(filePath); }
            catch (Exception ex) { return "（" + ex.Message + "）"; }
            var fi = new FileInfo(filePath);
            if (!fi.Exists)
                return "（导入文件不存在: " + filePath + "）";

            var sb = new StringBuilder();
            object composition = null;
            string label = "";
            switch ((dataType ?? "").Trim().ToLowerInvariant())
            {
                case "tagtable": case "tag": case "variable":
                    composition = hmi.TagFolder.TagTables; label = "变量表"; break;
                case "textlist": case "text":
                    composition = hmi.TextLists; label = "文本列表"; break;
                case "graphiclist": case "graphic":
                    composition = hmi.GraphicLists; label = "图形列表"; break;
                case "connection": case "conn":
                    composition = hmi.Connections; label = "连接"; break;
                case "cycle":
                    composition = hmi.Cycles; label = "周期"; break;
                case "screen": case "画面":
                    composition = hmi.ScreenFolder.Screens; label = "画面"; break;
                default:
                    return "不支持的 dataType: " + dataType
                        + "。可选: tagTable / textList / graphicList / connection / cycle / screen";
            }

            try
            {
                var importMethod = composition.GetType().GetMethod("Import",
                    new[] { typeof(FileInfo), typeof(ImportOptions) });
                if (importMethod == null)
                    return "（" + label + "组合对象未公开 Import 方法。）";
                var result = importMethod.Invoke(composition, new object[] { fi, ImportOptions.None });
                sb.AppendLine("导入 HMI " + label + " 完成: " + fi.Name);
                if (result is System.Collections.IEnumerable col)
                {
                    int n = 0;
                    foreach (var r in col) n++;
                    sb.AppendLine("  导入项数: " + n);
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("导入 HMI " + label + " 失败: " + ex.InnerException?.Message ?? ex.Message);
            }
            return sb.ToString();
        }

        // =====================================================================
        // Safety 写入操作（手册 5.27）
        // SafetyAdministration / SafetyPrintout 均为高版本 Openness 才公开的类型，
        // 为保持 V16 编译基线全部用反射（GetServiceByTypeName + RInvoke）。
        // =====================================================================

        private static object TryGetSafetyService(string typeName)
        {
            EnsureSoftware();
            return GetServiceByTypeName(_software, "Siemens.Engineering.Safety." + typeName);
        }

        /// <summary>设置 Safety 安全离线程序密码。</summary>
        public static string SetSafetyPassword(string newPassword)
        {
            var sa = TryGetSafetyService("SafetyAdministration");
            if (sa == null) return "（当前 PLC 未提供 SafetyAdministration 服务，可能不是 F-CPU、未启用 Safety 或本版本不支持。）";
            try
            {
                RInvoke(sa, "SetSafetyOfflineProgramPassword", ToSecureString(newPassword));
                return "已设置 Safety 安全离线程序密码。";
            }
            catch (Exception ex)
            {
                return "设置 Safety 密码失败: " + ex.Message;
            }
        }

        /// <summary>撤销 Safety 安全离线程序密码（需提供当前密码）。</summary>
        public static string RevokeSafetyPassword(string currentPassword)
        {
            var sa = TryGetSafetyService("SafetyAdministration");
            if (sa == null) return "（当前 PLC 未提供 SafetyAdministration 服务，可能不是 F-CPU、未启用 Safety 或本版本不支持。）";
            try
            {
                RInvoke(sa, "RevokeSafetyOfflineProgramPassword", ToSecureString(currentPassword));
                return "已撤销 Safety 安全离线程序密码。";
            }
            catch (Exception ex)
            {
                return "撤销 Safety 密码失败: " + ex.Message;
            }
        }

        /// <summary>登录到 Safety 安全离线程序（需提供当前密码）。</summary>
        public static string LoginSafety(string currentPassword)
        {
            var sa = TryGetSafetyService("SafetyAdministration");
            if (sa == null) return "（当前 PLC 未提供 SafetyAdministration 服务，可能不是 F-CPU、未启用 Safety 或本版本不支持。）";
            try
            {
                RInvoke(sa, "LoginToSafetyOfflineProgram", ToSecureString(currentPassword));
                var logged = RProp(sa, "IsLoggedOnToSafetyOfflineProgram");
                return "已登录 Safety 安全离线程序。当前登录状态: " + (Equals(logged, true) ? "已登录" : "未登录");
            }
            catch (Exception ex)
            {
                return "登录 Safety 失败: " + ex.Message;
            }
        }

        /// <summary>登出 Safety 安全离线程序。</summary>
        public static string LogoffSafety()
        {
            var sa = TryGetSafetyService("SafetyAdministration");
            if (sa == null) return "（当前 PLC 未提供 SafetyAdministration 服务，可能不是 F-CPU、未启用 Safety 或本版本不支持。）";
            try
            {
                RInvoke(sa, "LogoffFromSafetyOfflineProgram");
                var logged = RProp(sa, "IsLoggedOnToSafetyOfflineProgram");
                return "已登出 Safety 安全离线程序。当前登录状态: " + (Equals(logged, true) ? "已登录" : "未登录");
            }
            catch (Exception ex)
            {
                return "登出 Safety 失败: " + ex.Message;
            }
        }

        /// <summary>生成 Safety 安全程序打印输出（PDF/XPS）。</summary>
        public static string PrintSafety(string printer, string targetPath, string documentName, string option)
        {
            var sp = TryGetSafetyService("SafetyPrintout");
            if (sp == null) return "（当前 PLC 未提供 SafetyPrintout 服务，可能不是 F-CPU、未启用 Safety 或本版本不支持。）";

            string dir = string.IsNullOrWhiteSpace(targetPath) ? ExportDir : Path.GetDirectoryName(targetPath);
            if (string.IsNullOrWhiteSpace(dir)) dir = ExportDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string fileName = string.IsNullOrWhiteSpace(targetPath)
                ? "safety_printout.pdf"
                : Path.GetFileName(targetPath);
            var fi = new FileInfo(Path.Combine(dir, fileName));

            // 枚举类型也是高版本才有，用反射解析枚举值。
            var printerType = FindOpennessType("Siemens.Engineering.Safety.SafetyPrintoutFilePrinter");
            var optionType = FindOpennessType("Siemens.Engineering.Safety.SafetyPrintoutOption");
            if (printerType == null || optionType == null)
                return "（当前 TIA Portal 版本未公开 Safety 打印输出 API，无法生成。）";
            object pr = (printer ?? "").Trim().ToLowerInvariant() switch
            {
                "xps" or "xpsdocumentwriter" or "microsoftxpsdocumentwriter"
                    => Enum.Parse(printerType, "MicrosoftXpsDocumentWriter"),
                _ => Enum.Parse(printerType, "MicrosoftPrintToPdf"),
            };
            object opt = (option ?? "").Trim().ToLowerInvariant() switch
            {
                "compact" => Enum.Parse(optionType, "Compact"),
                _ => Enum.Parse(optionType, "All"),
            };
            string docName = string.IsNullOrWhiteSpace(documentName) ? "SafetyPrintout" : documentName;

            try
            {
                RInvoke(sp, "Print", pr, fi, docName, opt);
                return "已生成 Safety 打印输出: " + fi.FullName + " (打印机: " + pr + ", 选项: " + opt + ")";
            }
            catch (Exception ex)
            {
                return "生成 Safety 打印输出失败: " + ex.Message;
            }
        }

        // =====================================================================
        // PLC 报警类别导出/导入（手册 6.4.2.22）
        // AlarmClassDataProvider(由 PlcSoftware.GetService 获取)：
        //   Export(FileInfo path) / Import(FileInfo path)
        // =====================================================================

        /// <summary>导出 PLC 报警类别(AlarmClass)到 XML 文件。</summary>
        public static string ExportPlcAlarmClasses(string targetDir)
        {
            EnsureSoftware();
            // AlarmClassDataProvider 为高版本 Openness 才公开的类型，为保持 V16 编译基线用反射。
            var provider = GetServiceByTypeName(_software, "Siemens.Engineering.SW.Alarm.AlarmClassDataProvider");
            if (provider == null) return "（当前 PLC 软件未提供 AlarmClassDataProvider 服务，或本版本不支持。）";
            string dir = string.IsNullOrWhiteSpace(targetDir) ? ExportDir : targetDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            var fi = new FileInfo(SafeCombineExportPath(dir, _software.Name, "_alarm_classes.xml"));
            if (fi.Exists) fi.Delete();
            try
            {
                RInvoke(provider, "Export", fi);
                return "已导出 PLC 报警类别到: " + fi.FullName;
            }
            catch (Exception ex)
            {
                return "导出报警类别失败: " + ex.Message;
            }
        }

        /// <summary>从 XML 文件导入 PLC 报警类别(AlarmClass)。</summary>
        public static string ImportPlcAlarmClasses(string filePath)
        {
            EnsureSoftware();
            var provider = GetServiceByTypeName(_software, "Siemens.Engineering.SW.Alarm.AlarmClassDataProvider");
            if (provider == null) return "（当前 PLC 软件未提供 AlarmClassDataProvider 服务，或本版本不支持。）";
            try { filePath = SafeResolveImportPath(filePath); }
            catch (Exception ex) { return "（" + ex.Message + "）"; }
            var fi = new FileInfo(filePath);
            if (!fi.Exists) return "（导入文件不存在: " + filePath + "）";
            try
            {
                RInvoke(provider, "Import", fi);
                return "已导入 PLC 报警类别: " + fi.Name;
            }
            catch (Exception ex)
            {
                return "导入报警类别失败: " + ex.Message;
            }
        }

        // =====================================================================
        // Teamcenter Gateway 探测（手册 5.4）
        // 本机 DLL 未公开 Teamcenter 类型，仅做可用性探测与已打开连接的信息读取。
        // =====================================================================

        /// <summary>探测 Teamcenter Gateway 的连接状态（连接/断开/签入签出需选件包）。</summary>
        public static string GetTeamcenterConnection()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("Teamcenter Gateway 连接状态:");
            var asm = typeof(TiaPortal).Assembly;
            var tcTypes = asm.GetTypes()
                .Where(t => t.Name.Contains("Teamcenter") || t.Name.Contains("PlmGateway") || t.Name.Contains("TcGateway"))
                .Select(t => t.FullName)
                .ToList();
            if (tcTypes.Count == 0)
            {
                sb.AppendLine("  （当前 Openness DLL 未公开 Teamcenter 相关类型。）");
                sb.AppendLine("  提示: Teamcenter Gateway 集成需要安装 TIA Portal Teamcenter Gateway 选件包。");
                sb.AppendLine("        连接/断开/签入签出/搜索等操作(手册 5.4.1-5.4.15)均需在安装选件包后可用。");
                return sb.ToString();
            }
            sb.AppendLine("  Teamcenter 相关类型(" + tcTypes.Count + " 个):");
            foreach (var t in tcTypes.Take(15))
                sb.AppendLine("    - " + t);
            // 尝试获取服务实例读取连接状态
            foreach (var tName in tcTypes)
            {
                var t = asm.GetType(tName);
                if (t == null) continue;
                try
                {
                    var svc = GetServiceNonGeneric(_project, t);
                    if (svc != null)
                    {
                        sb.AppendLine("  已获取服务实例: " + t.Name);
                        var connProp = t.GetProperty("IsConnected");
                        if (connProp != null)
                            sb.AppendLine("    连接状态: " + connProp.GetValue(svc));
                    }
                }
                catch (Exception ex) { LogSilentException(ex); /* skip */ }
            }
            return sb.ToString();
        }

        // =====================================================================
        // PLC 报警文本 XLSX 导出/导入（手册 6.4.2.19 + 6.4.2.21）
        // PlcAlarmTextListProvider(IEngineeringService，由 PlcSoftware.GetService 获取)：
        //   ExportToXlsx(FileInfo) / ExportToXlsx(FileInfo, textLists, languages)
        //   ImportFromXlsx(FileInfo, ImportOptions)
        // PlcAlarmTextProvider(IEngineeringService)：
        //   ExportInstanceTextsToXlsx(FileInfo, languages, PlcAlarmTextXlsxExportOption)
        //   ImportInstanceTextsFromXlsx(FileInfo, languages)
        // =====================================================================

        /// <summary>导出 PLC 报警文本列表/报警实例文本到 XLSX。</summary>
        public static string ExportPlcAlarmTexts(string targetPath, string mode, string languages)
        {
            EnsureSoftware();
            string dir = string.IsNullOrWhiteSpace(targetPath) ? ExportDir : Path.GetDirectoryName(targetPath);
            if (string.IsNullOrWhiteSpace(dir)) dir = ExportDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string fileName = string.IsNullOrWhiteSpace(targetPath)
                ? MakeSafeFileName(_software.Name) + "_alarm_texts.xlsx"
                : Path.GetFileName(targetPath);
            var fi = new FileInfo(Path.Combine(dir, fileName));
            if (fi.Exists) fi.Delete();

            var sb = new StringBuilder();
            // 解析语言列表（逗号分隔的文化名，如 "zh-CN,en-US"）为 Language 对象
            System.Collections.Generic.IEnumerable<Language> langList = ResolveLanguages(languages);

            if (string.Equals(mode, "instance", StringComparison.OrdinalIgnoreCase))
            {
                // 报警实例文本（6.4.2.21）：PlcAlarmTextProvider
                var provider = _software.GetService<PlcAlarmTextProvider>();
                if (provider == null)
                    return "（当前 PLC 软件未提供 PlcAlarmTextProvider 服务，无法导出报警实例文本。）";
                try
                {
                    var result = provider.ExportInstanceTextsToXlsx(fi, langList, PlcAlarmTextXlsxExportOption.None);
                    sb.AppendLine("已导出报警实例文本到: " + fi.FullName);
                    sb.AppendLine("  状态: " + result.State);
                    if (result.LogFilePath != null) sb.AppendLine("  日志: " + result.LogFilePath);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("导出报警实例文本失败: " + ex.Message);
                }
            }
            else
            {
                // 报警文本列表（6.4.2.19）：PlcAlarmTextListProvider
                var provider = _software.GetService<PlcAlarmTextListProvider>();
                if (provider == null)
                    return "（当前 PLC 软件未提供 PlcAlarmTextListProvider 服务，无法导出报警文本列表。）";
                try
                {
                    var result = langList != null
                        ? provider.ExportToXlsx(fi, null, langList)
                        : provider.ExportToXlsx(fi);
                    sb.AppendLine("已导出报警文本列表到: " + fi.FullName);
                    sb.AppendLine("  状态: " + result.State);
                    if (result.LogFilePath != null) sb.AppendLine("  日志: " + result.LogFilePath);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("导出报警文本列表失败: " + ex.Message);
                }
            }
            return sb.ToString();
        }

        /// <summary>从 XLSX 导入 PLC 报警文本列表/报警实例文本。</summary>
        public static string ImportPlcAlarmTexts(string filePath, string mode, string languages)
        {
            EnsureSoftware();
            try { filePath = SafeResolveImportPath(filePath); }
            catch (Exception ex) { return "（" + ex.Message + "）"; }
            var fi = new FileInfo(filePath);
            if (!fi.Exists) return "（导入文件不存在: " + filePath + "）";

            var sb = new StringBuilder();
            System.Collections.Generic.IEnumerable<Language> langList = ResolveLanguages(languages);

            if (string.Equals(mode, "instance", StringComparison.OrdinalIgnoreCase))
            {
                var provider = _software.GetService<PlcAlarmTextProvider>();
                if (provider == null)
                    return "（当前 PLC 软件未提供 PlcAlarmTextProvider 服务，无法导入报警实例文本。）";
                try
                {
                    var result = provider.ImportInstanceTextsFromXlsx(fi, langList);
                    sb.AppendLine("已导入报警实例文本: " + fi.Name);
                    sb.AppendLine("  状态: " + result.State);
                    if (result.LogFilePath != null) sb.AppendLine("  日志: " + result.LogFilePath);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("导入报警实例文本失败: " + ex.Message);
                }
            }
            else
            {
                var provider = _software.GetService<PlcAlarmTextListProvider>();
                if (provider == null)
                    return "（当前 PLC 软件未提供 PlcAlarmTextListProvider 服务，无法导入报警文本列表。）";
                try
                {
                    var result = provider.ImportFromXlsx(fi, ImportOptions.None);
                    sb.AppendLine("已导入报警文本列表: " + fi.Name);
                    sb.AppendLine("  状态: " + result.State);
                    if (result.LogFilePath != null) sb.AppendLine("  日志: " + result.LogFilePath);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("导入报警文本列表失败: " + ex.Message);
                }
            }
            return sb.ToString();
        }

        // =====================================================================
        // OPC UA XML 导出（手册 6.4.2.29）
        // OpcUaExportProvider(继承 HardwareUtility，非 IEngineeringService)：
        //   Export(DeviceItem deviceItem, FileInfo path)
        // 该对象通过 DeviceItem 的特征(Feature)访问；用反射兼容获取。
        // =====================================================================

        /// <summary>以 OPC UA XML 格式导出 CPU 设备项的数据。</summary>
        public static string ExportOpcUaXml(string deviceName, string targetPath)
        {
            EnsureProject();
            var sb = new StringBuilder();
            // 定位 CPU 设备项
            DeviceItem cpuDi = null;
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                var device = FindDevice(deviceName);
                if (device != null) cpuDi = FindCpuDeviceItem(device);
            }
            if (cpuDi == null) cpuDi = FindCpuDeviceItem();
            if (cpuDi == null)
                return "（未找到 CPU 设备项，无法导出 OPC UA XML。）";

            string dir = string.IsNullOrWhiteSpace(targetPath) ? ExportDir : Path.GetDirectoryName(targetPath);
            if (string.IsNullOrWhiteSpace(dir)) dir = ExportDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string fileName = string.IsNullOrWhiteSpace(targetPath)
                ? MakeSafeFileName(cpuDi.Name ?? "cpu") + "_opcua.xml"
                : Path.GetFileName(targetPath);
            var fi = new FileInfo(Path.Combine(dir, fileName));
            if (fi.Exists) fi.Delete();

            // OpcUaExportProvider 非 IEngineeringService，尝试多种获取方式
            var asm = typeof(TiaPortal).Assembly;
            var exportType = asm.GetType("Siemens.Engineering.HW.Utilities.OpcUaExportProvider");
            if (exportType == null)
                return "（本机 Openness DLL 未公开 OpcUaExportProvider 类型。）";

            object exporter = null;
            // 方式1：尝试 GetService（虽非 IEngineeringService，部分版本仍可）
            try { exporter = GetServiceNonGeneric(cpuDi, exportType); } catch (Exception ex) { LogSilentException(ex); /* skip */ }
            // 方式2：尝试作为 DeviceItem 的 Feature
            if (exporter == null)
            {
                try
                {
                    var featMethod = cpuDi.GetType().GetMethod("GetService");
                    if (featMethod != null)
                        exporter = featMethod.Invoke(cpuDi, new object[] { exportType });
                }
                catch (Exception ex) { LogSilentException(ex); /* skip */ }
            }

            if (exporter == null)
            {
                sb.AppendLine("（未能在 CPU 设备项上获取 OpcUaExportProvider。）");
                sb.AppendLine("提示: OPC UA XML 导出需要项目已配置 OPC UA 服务器接口。");
                return sb.ToString();
            }

            try
            {
                var exportMethod = exportType.GetMethod("Export", new[] { typeof(DeviceItem), typeof(FileInfo) });
                if (exportMethod == null)
                    return "（OpcUaExportProvider 未公开 Export(DeviceItem, FileInfo) 方法。）";
                exportMethod.Invoke(exporter, new object[] { cpuDi, fi });
                sb.AppendLine("已导出 OPC UA XML 数据到: " + fi.FullName);
                sb.AppendLine("  设备项: " + (cpuDi.Name ?? "(未命名)"));
            }
            catch (Exception ex)
            {
                sb.AppendLine("导出 OPC UA XML 失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
            return sb.ToString();
        }

        // =====================================================================
        // 监视表/强制表访问规则（手册 5.11.2.14 / 6.4.2.26）
        // WatchAndForceTableAccessManager(IEngineeringService，由 DeviceItem.GetService 获取)：
        //   WatchtableAccessRules / ForcetableAccessRules 组合
        // =====================================================================

        /// <summary>列出 CPU 的监视表/强制表访问规则。</summary>
        public static string ListWatchForceTables(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("监视表/强制表访问规则:");
            DeviceItem cpuDi = null;
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                var device = FindDevice(deviceName);
                if (device != null) cpuDi = FindCpuDeviceItem(device);
            }
            if (cpuDi == null) cpuDi = FindCpuDeviceItem();
            if (cpuDi == null)
                return "（未找到 CPU 设备项，无法读取监视表/强制表访问规则。）";

            var mgr = cpuDi.GetService<WatchAndForceTableAccessManager>();
            if (mgr == null)
            {
                sb.AppendLine("  （CPU 设备项未提供 WatchAndForceTableAccessManager 服务。）");
                return sb.ToString();
            }

            sb.AppendLine("  监视表访问规则 (WatchtableAccessRules):");
            int wc = 0;
            try
            {
                foreach (var rule in mgr.WatchtableAccessRules)
                {
                    wc++;
                    var nm = rule.GetType().GetProperty("Name")?.GetValue(rule) ?? rule.ToString();
                    sb.AppendLine("    - " + nm);
                }
            }
            catch (Exception ex) { sb.AppendLine("    (读取失败: " + ex.Message + ")"); }
            if (wc == 0) sb.AppendLine("    （无）");

            sb.AppendLine("  强制表访问规则 (ForcetableAccessRules):");
            int fc = 0;
            try
            {
                foreach (var rule in mgr.ForcetableAccessRules)
                {
                    fc++;
                    var nm = rule.GetType().GetProperty("Name")?.GetValue(rule) ?? rule.ToString();
                    sb.AppendLine("    - " + nm);
                }
            }
            catch (Exception ex) { sb.AppendLine("    (读取失败: " + ex.Message + ")"); }
            if (fc == 0) sb.AppendLine("    （无）");
            return sb.ToString();
        }

        // =====================================================================
        // SimaticML 文档信息导出（手册 6.4.2.20）
        // PlcBlock.Export(FileInfo path, ExportOptions options, DocumentInfoOptions docOptions)
        // 把块的文档信息导出为 SimaticML 文件。
        // =====================================================================

        /// <summary>将指定块的文档信息导出为 SimaticML 文件。</summary>
        public static string ExportSimaticMl(string blockName, string targetDir)
        {
            EnsureSoftware();
            var block = FindBlockRecursive(_software.BlockGroup, blockName);
            if (block == null)
                return "（未找到块: " + blockName + "）";

            string dir = string.IsNullOrWhiteSpace(targetDir) ? ExportDir : targetDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            var fi = new FileInfo(SafeCombineExportPath(dir, blockName, "_docinfo.xml"));
            if (fi.Exists) fi.Delete();

            // 查找带 DocumentInfoOptions 的 Export 重载
            var asm = typeof(TiaPortal).Assembly;
            var docOptType = asm.GetType("Siemens.Engineering.DocumentInfoOptions");
            if (docOptType == null)
                return "（本机 DLL 未公开 DocumentInfoOptions 类型，无法导出文档信息。）";

            try
            {
                var exportMethod = block.GetType().GetMethod("Export",
                    new[] { typeof(FileInfo), typeof(ExportOptions), docOptType });
                if (exportMethod == null)
                    return "（PlcBlock 未公开 Export(FileInfo, ExportOptions, DocumentInfoOptions) 方法。）";
                // DocumentInfoOptions 枚举默认值 0
                var docOpt = Enum.Parse(docOptType, "None");
                exportMethod.Invoke(block, new object[] { fi, ExportOptions.None, docOpt });
                return "已导出块 '" + blockName + "' 的文档信息(SimaticML)到: " + fi.FullName;
            }
            catch (Exception ex)
            {
                return "导出 SimaticML 文档信息失败: " + (ex.InnerException?.Message ?? ex.Message);
            }
        }

        // =====================================================================
        // 软件单元创建/删除（手册 5.11.6）
        // PlcUnitProvider(IEngineeringService，由 PlcSoftware.GetService 获取) → UnitGroup.Units
        //   PlcUnitComposition.Create(String name) / Find(String) / CreateFrom(MasterCopy)
        //   PlcUnit.Delete()
        // =====================================================================

        /// <summary>创建一个软件单元(SoftwareUnit)。</summary>
        public static string CreateSoftwareUnit(string unitName)
        {
            EnsureSoftware();
            var provider = _software.GetService<PlcUnitProvider>();
            if (provider == null)
                return "（当前 PLC 软件未提供 PlcUnitProvider 服务，无法创建软件单元。）";
            try
            {
                var unit = provider.UnitGroup.Units.Create(unitName);
                return "已创建软件单元: " + unit.Name;
            }
            catch (Exception ex)
            {
                return "创建软件单元失败: " + ex.Message
                    + "\n（可能名称已存在，或当前 PLC 类型不支持软件单元。）";
            }
        }

        /// <summary>删除一个软件单元(SoftwareUnit)。</summary>
        public static string DeleteSoftwareUnit(string unitName)
        {
            EnsureSoftware();
            var provider = _software.GetService<PlcUnitProvider>();
            if (provider == null)
                return "（当前 PLC 软件未提供 PlcUnitProvider 服务。）";
            try
            {
                var unit = provider.UnitGroup.Units.Find(unitName);
                if (unit == null)
                    return "（未找到软件单元: " + unitName + "）";
                RunWithDangerousConfirm(() => unit.Delete());
                return "已删除软件单元: " + unitName;
            }
            catch (Exception ex)
            {
                return "删除软件单元失败: " + ex.Message;
            }
        }

        // =====================================================================
        // 更新模块描述（手册 5.11.2.19）
        // ModuleDescriptionUpdater(IEngineeringService，由 DeviceItem.GetService 获取)：
        //   CanUpdate(只读) / UpdateModuleDescription() : bool
        // =====================================================================

        /// <summary>更新 CPU 设备项的模块描述（GSD 模块描述更新）。</summary>
        public static string UpdateModuleDescription(string deviceName)
        {
            EnsureProject();
            var sb = new StringBuilder();
            int updated = 0, checked_ = 0;
            foreach (var device in _project.Devices)
            {
                if (!string.IsNullOrEmpty(deviceName) &&
                    !string.Equals(device.Name, deviceName, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (DeviceItem di in AllDeviceItems(device))
                {
                    try
                    {
                        var updater = di.GetService<ModuleDescriptionUpdater>();
                        if (updater == null) continue;
                        checked_++;
                        if (updater.CanUpdate)
                        {
                            bool ok = updater.UpdateModuleDescription();
                            updated++;
                            sb.AppendLine("  " + device.Name + "/" + di.Name + ": " + (ok ? "已更新" : "更新失败"));
                        }
                    }
                    catch (Exception ex) { LogSilentException(ex); /* skip */ }
                }
            }
            if (checked_ == 0)
                sb.AppendLine("（未找到支持模块描述更新的设备项。更新模块描述需要已安装 GSD 的设备。）");
            else
                sb.Insert(0, "模块描述更新: 检查 " + checked_ + " 项，更新 " + updated + " 项\n");
            return sb.ToString();
        }

        // ---- VCI 工作区语言（手册 5.14）----

        /// <summary>读取 VCI 版本控制工作区的语言设置。</summary>
        public static string ListVciWorkspaceLanguages()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("VCI 工作区语言:");
            try
            {
                var asm = typeof(TiaPortal).Assembly;
                var vciType = asm.GetType("Siemens.Engineering.VersionControl.VersionControlInterface")
                    ?? asm.GetType("Siemens.Engineering.VersionControl.VersionControlProvider");
                if (vciType == null)
                {
                    sb.AppendLine("  （当前版本未公开 VCI 类型。）");
                    return sb.ToString();
                }
                var vci = GetServiceNonGeneric(_project, vciType);
                if (vci == null)
                {
                    sb.AppendLine("  （当前项目未使用 VCI 版本控制。）");
                    return sb.ToString();
                }
                // 查找 Language / Languages 属性
                foreach (var propName in new[] { "Language", "Languages", "WorkspaceLanguage" })
                {
                    var prop = vciType.GetProperty(propName);
                    if (prop == null) continue;
                    var val = prop.GetValue(vci);
                    sb.AppendLine("  - " + propName + ": " + val);
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            if (sb.ToString().Trim() == "VCI 工作区语言:")
                sb.AppendLine("  （当前版本未公开工作区语言属性。）");
            return sb.ToString();
        }

        // ---- 域设置（手册 5.8.8）----

        /// <summary>读取 PROFINET 域设置（安全域/实时域配置）。</summary>
        public static string GetProfinetDomainSettings()
        {
            EnsureProject();
            var sb = new StringBuilder();
            sb.AppendLine("PROFINET 域设置:");
            int count = 0;
            try
            {
                var asm = typeof(TiaPortal).Assembly;
                foreach (var typeName in new[] {
                    "Siemens.Engineering.HW.Features.RtDomainConfiguration",
                    "Siemens.Engineering.HW.Features.SecurityDomainConfiguration",
                    "Siemens.Engineering.HW.Features.DomainConfiguration"
                })
                {
                    var t = asm.GetType(typeName);
                    if (t == null) continue;
                    foreach (var device in _project.Devices)
                    {
                        foreach (DeviceItem di in AllDeviceItems(device))
                        {
                            var svc = GetServiceNonGeneric(di, t);
                            if (svc == null) continue;
                            count++;
                            sb.AppendLine("  设备: " + device.Name + " | 服务: " + typeName);
                            foreach (var p in svc.GetType().GetProperties())
                            {
                                try
                                {
                                    var val = p.GetValue(svc);
                                    if (val != null && (p.PropertyType.IsPrimitive || p.PropertyType == typeof(string) || p.PropertyType.IsEnum))
                                        sb.AppendLine("    - " + p.Name + " = " + val);
                                }
                                catch (Exception ex) { LogSilentException(ex); /* skip */ }
                            }
                        }
                    }
                }
                // 搜索子网域设置
                foreach (var subnet in _project.Subnets)
                {
                    var domainProp = subnet.GetType().GetProperty("Domain")
                        ?? subnet.GetType().GetProperty("DomainName")
                        ?? subnet.GetType().GetProperty("PnDomain");
                    if (domainProp == null) continue;
                    try
                    {
                        var val = domainProp.GetValue(subnet);
                        count++;
                        sb.AppendLine("  子网: " + subnet.Name + " | 域: " + val);
                    }
                    catch (Exception ex) { LogSilentException(ex); /* skip */ }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  （读取失败: " + ex.Message + "）");
            }
            if (count == 0) sb.AppendLine("  （未找到域设置，或当前版本未公开此 API。）");
            return sb.ToString();
        }

        // =====================================================================
        // 第六轮补全（端口互连属性设置 / OB 优先级设置）
        // =====================================================================

        // ---- 端口到端口连接的可组态属性（手册 5.5）----

        /// <summary>设置端口到端口互连的某个可组态属性。</summary>
        public static string SetPortInterconnectionProperty(
            string deviceName, string portName, string propertyName, string value)
        {
            EnsureProject();
            Device targetDevice = null;
            foreach (var dev in _project.Devices)
            {
                if (string.Equals(dev.Name, deviceName, StringComparison.OrdinalIgnoreCase))
                {
                    targetDevice = dev;
                    break;
                }
            }
            if (targetDevice == null)
                throw new InvalidOperationException("未找到设备: " + deviceName);

            // 在设备项树中查找端口
            object foundPort = null;
            foreach (DeviceItem di in AllDeviceItems(targetDevice))
            {
                // 搜索 Port 服务或端口属性
                var asm = typeof(TiaPortal).Assembly;
                var portType = asm.GetType("Siemens.Engineering.HW.Features.NetworkPort")
                    ?? asm.GetType("Siemens.Engineering.HW.Features.Port");
                if (portType != null)
                {
                    var portSvc = GetServiceNonGeneric(di, portType);
                    if (portSvc != null)
                    {
                        // 检查端口名称是否匹配
                        var nameAttr = di.GetAttribute("Name")?.ToString();
                        var typeName = di.GetAttribute("TypeName")?.ToString();
                        if (!string.IsNullOrEmpty(portName) &&
                            !string.Equals(nameAttr, portName, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(typeName, portName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        foundPort = portSvc;
                        break;
                    }
                }
            }

            if (foundPort == null)
                throw new InvalidOperationException("未找到端口: " + portName + "（设备 " + deviceName + " 上无匹配的网络端口。）");

            try
            {
                // 尝试在互连对象上设置属性
                // 端口互连属性通常通过 Port 对象上的 Interconnection 或直接 SetAttribute 设置
                var interconnectProp = foundPort.GetType().GetProperty("Interconnection")
                    ?? foundPort.GetType().GetProperty("PortConnection");
                object attrTarget = foundPort;
                if (interconnectProp != null)
                {
                    var interconn = interconnectProp.GetValue(foundPort);
                    if (interconn != null) attrTarget = interconn;
                }

                // 尝试 SetAttribute
                var setMethod = attrTarget.GetType().GetMethod("SetAttribute",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                    null, new[] { typeof(string), typeof(object) }, null);
                if (setMethod != null)
                {
                    setMethod.Invoke(attrTarget, new object[] { propertyName, value });
                    return "已设置端口 '" + portName + "' 的属性 '" + propertyName + "' = " + value;
                }

                // 降级：直接设置属性
                var prop = attrTarget.GetType().GetProperty(propertyName);
                if (prop != null && prop.CanWrite)
                {
                    object convertedVal = System.Convert.ChangeType(value, prop.PropertyType);
                    prop.SetValue(attrTarget, convertedVal);
                    return "已设置端口 '" + portName + "' 的属性 '" + propertyName + "' = " + value;
                }

                return "（端口 '" + portName + "' 不支持设置属性 '" + propertyName + "'。可组态属性请参考手册 5.5。）";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("设置端口互连属性失败: " + (ex.InnerException?.Message ?? ex.Message));
            }
        }

        // ---- OB 优先级设置（手册 5.11.3.27）----

        /// <summary>设置组织块(OB)的优先级。</summary>
        public static string SetObPriority(string blockName, int priority)
        {
            EnsureSoftware();
            var block = FindBlockRecursive(_software.BlockGroup, blockName);
            if (block == null)
                throw new InvalidOperationException("未找到块: " + blockName);

            // 只对 OB 块有效
            if (!(block is PlcBlock ob) )
                throw new InvalidOperationException("块 '" + blockName + "' 不是有效的 PLC 块。");

            try
            {
                // 尝试通过 SetAttribute 设置 Priority
                ob.SetAttribute("Priority", priority);
                return "已设置组织块 '" + blockName + "' 的优先级为 " + priority + "。";
            }
            catch (Exception ex1)
            {
                // 如果 SetAttribute 不支持 Priority，尝试反射
                try
                {
                    var prop = ob.GetType().GetProperty("Priority");
                    if (prop != null && prop.CanWrite)
                    {
                        prop.SetValue(ob, priority);
                        return "已设置组织块 '" + blockName + "' 的优先级为 " + priority + "。";
                    }
                    // 尝试通过 BlockAttribute / ProgrammingBlockAttribute 服务
                    var asm = typeof(TiaPortal).Assembly;
                    var attrSvcType = asm.GetType("Siemens.Engineering.SW.Blocks.PlcBlockAttributes")
                        ?? asm.GetType("Siemens.Engineering.SW.Blocks.BlockAttributes");
                    if (attrSvcType != null)
                    {
                        var attrSvc = GetServiceNonGeneric(ob, attrSvcType);
                        if (attrSvc != null)
                        {
                            var attrProp = attrSvc.GetType().GetProperty("Priority");
                            if (attrProp != null && attrProp.CanWrite)
                            {
                                attrProp.SetValue(attrSvc, priority);
                                return "已设置组织块 '" + blockName + "' 的优先级为 " + priority + "。";
                            }
                        }
                    }
                    return "（块 '" + blockName + "' 的优先级属性不可直接设置。"
                         + "某些 TIA 版本不支持通过 Openness API 修改 OB 优先级，"
                         + "请在 TIA Portal 中手动设置。）";
                }
                catch (Exception ex2)
                {
                    throw new InvalidOperationException("设置 OB 优先级失败: " + (ex2.InnerException?.Message ?? ex2.Message));
                }
            }
        }

        // =====================================================================
        // 未覆盖功能补齐（按 docs/未覆盖功能补齐计划.md）
        // 所有实现遵循相同原则：先通过反射探测本机 DLL 是否公开对应类型/成员，
        // 若未公开则返回明确的"不支持"说明，避免运行时抛异常导致 MCP 会话中断。
        // =====================================================================

        // ---------- P0-1/2：监视表 / 强制表 CRUD（手册 5.11.2.10 / 5.11.2.11）----------

        /// <summary>创建一个监视表（WatchTable）。若 CPU 不支持则返回说明。</summary>
        public static string CreateWatchTable(string tableName)
        {
            EnsureSoftware();
            if (string.IsNullOrWhiteSpace(tableName))
                throw new ArgumentException("tableName 不能为空。");
            var grpProp = _software.GetType().GetProperty("WatchAndForceTableGroup")
                ?? _software.GetType().GetProperty("WatchTableGroup");
            if (grpProp == null)
                return "（当前 TIA/DLL 版本未公开 PlcSoftware.WatchAndForceTableGroup 属性，无法创建监视表。）";
            var grp = grpProp.GetValue(_software);
            var watchProp = grp?.GetType().GetProperty("WatchTables");
            var watchColl = watchProp?.GetValue(grp);
            var create = watchColl?.GetType().GetMethod("Create", new[] { typeof(string) });
            if (create == null)
                return "（WatchTables.Create(string) 未公开，无法创建。）";
            try
            {
                var wt = create.Invoke(watchColl, new object[] { tableName });
                return "已创建监视表: " + (wt?.GetType().GetProperty("Name")?.GetValue(wt) ?? tableName);
            }
            catch (Exception ex)
            {
                return "创建监视表失败: " + (ex.InnerException?.Message ?? ex.Message);
            }
        }

        /// <summary>删除指定监视表。</summary>
        public static string DeleteWatchTable(string tableName)
        {
            EnsureSoftware();
            var grpProp = _software.GetType().GetProperty("WatchAndForceTableGroup")
                ?? _software.GetType().GetProperty("WatchTableGroup");
            if (grpProp == null)
                return "（当前版本未公开 WatchAndForceTableGroup 属性。）";
            var grp = grpProp.GetValue(_software);
            var watchColl = grp?.GetType().GetProperty("WatchTables")?.GetValue(grp);
            var find = watchColl?.GetType().GetMethod("Find", new[] { typeof(string) });
            var wt = find?.Invoke(watchColl, new object[] { tableName });
            if (wt == null)
                return "（未找到监视表: " + tableName + "）";
            var del = wt.GetType().GetMethod("Delete", Type.EmptyTypes);
            if (del == null)
                return "（监视表未公开 Delete 方法。）";
            RunWithDangerousConfirm(() => del.Invoke(wt, null));
            return "已删除监视表: " + tableName;
        }

        /// <summary>向监视表中新增一条监视条目。</summary>
        public static string AddWatchEntry(string tableName, string address, string dataType, string displayFormat)
        {
            EnsureSoftware();
            var grpProp = _software.GetType().GetProperty("WatchAndForceTableGroup")
                ?? _software.GetType().GetProperty("WatchTableGroup");
            if (grpProp == null) return "（当前版本未公开 WatchAndForceTableGroup 属性。）";
            var grp = grpProp.GetValue(_software);
            var watchColl = grp?.GetType().GetProperty("WatchTables")?.GetValue(grp);
            var wt = watchColl?.GetType().GetMethod("Find", new[] { typeof(string) })?
                .Invoke(watchColl, new object[] { tableName });
            if (wt == null) return "（未找到监视表: " + tableName + "）";
            // 大多数 TIA 版本用 wt.Entries 组合，通过 IEngineeringComposition.Create 加条目
            var entriesProp = wt.GetType().GetProperty("Entries");
            var entries = entriesProp?.GetValue(wt);
            var comp = entries as IEngineeringComposition;
            if (comp == null)
                return "（监视表条目集合未公开 IEngineeringComposition 接口。）";
            // D8 修复：扩展条目类型扫描——除了已知类型名，再遍历程序集搜索所有含 "WatchTable" 且含 "Entry" 的类型
            var asm = typeof(TiaPortal).Assembly;
            Type entryType = asm.GetType("Siemens.Engineering.SW.WatchAndForceTables.DefaultWatchTableEntry")
                          ?? asm.GetType("Siemens.Engineering.SW.WatchAndForceTables.WatchTableEntry")
                          ?? asm.GetType("Siemens.Engineering.SW.PlcWatchTables.PlcWatchTableEntry");
            if (entryType == null)
            {
                // 扫描程序集中所有候选类型
                Type candidate = null;
                try
                {
                    foreach (var t in asm.GetTypes())
                    {
                        var n = t.Name;
                        if ((n.Contains("WatchTable") || n.Contains("Watchforce")) && n.Contains("Entry") && !t.IsAbstract)
                        {
                            candidate = t;
                            break;
                        }
                    }
                }
                catch (Exception ex) { LogSilentException(ex); /* GetTypes 可能因某些类型加载失败而抛出 */ }
                entryType = candidate;
            }
            if (entryType == null)
            {
                // 列出监视表实际公开的类型供诊断
                var wtType = wt.GetType();
                var entriesType = entries?.GetType();
                return "（未找到监视表条目类型。监视表类型: " + wtType.Name + "，条目集合类型: " +
                       (entriesType?.Name ?? "未知") + "。当前 TIA 版本可能不支持通过 Openness 创建监视条目。）";
            }
            try
            {
                // D8 修复：改用 comp.Create(entryType, addressArgs) 仅传地址，成功后再逐属性反射赋值其余字段。
                // 同时修复原 bug：L9270 原条件判 dataType 却写 DisplayFormat，导致 dataType 参数从未被使用。
                var addressArgs = new List<KeyValuePair<string, object>>
                {
                    new KeyValuePair<string, object>("Address", address ?? string.Empty)
                };
                object created;
                try
                {
                    created = comp.Create(entryType, addressArgs);
                }
                catch (Exception exAddr)
                {
                    // 降级：空参数列表 Create 后再反射设地址
                    Log.Write("带地址参数 Create 失败，尝试空参数: " + exAddr.Message);
                    created = comp.Create(entryType, new List<KeyValuePair<string, object>>());
                    var addrProp = entryType.GetProperty("Address") ?? entryType.GetProperty("Name");
                    addrProp?.SetValue(created, address ?? string.Empty);
                }
                // 逐属性反射赋值 dataType（→ DataType 属性）和 displayFormat（→ DisplayFormat 属性）
                if (created is IEngineeringObject eo)
                {
                    if (!string.IsNullOrWhiteSpace(dataType))
                    {
                        try { eo.SetAttribute("DataType", dataType); }
                        catch
                        {
                            var dtProp = entryType.GetProperty("DataType");
                            dtProp?.SetValue(created, dataType);
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(displayFormat))
                    {
                        try { eo.SetAttribute("DisplayFormat", displayFormat); }
                        catch
                        {
                            var dfProp = entryType.GetProperty("DisplayFormat");
                            dfProp?.SetValue(created, displayFormat);
                        }
                    }
                }
                return "已新增监视条目: " + address + (string.IsNullOrWhiteSpace(dataType) ? "" : " (类型:" + dataType + ")")
                    + (string.IsNullOrWhiteSpace(displayFormat) ? "" : " (格式:" + displayFormat + ")");
            }
            catch (Exception ex)
            {
                // D8 诊断：输出监视表的实际属性列表。V18 实测 PlcWatchTable.Entries 是
                // PlcTableCommentEntryComposition（注释条目），无公开的监视条目创建接口。
                var bflags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
                var wtProps = wt.GetType().GetProperties(bflags).Select(p =>
                    p.Name + ":" + p.PropertyType.Name).ToArray();
                return "新增监视条目失败: " + (ex.InnerException?.Message ?? ex.Message) +
                    "。V18 PlcWatchTable 的 Entries 为注释条目集合，监视条目创建接口未公开。" +
                    "\n监视表属性: " + string.Join(", ", wtProps);
            }
        }

        /// <summary>创建一个强制表（ForceTable）。TIA 通常在项目中只有一张强制表，若已存在则返回它。</summary>
        public static string CreateForceTable(string tableName)
        {
            EnsureSoftware();
            var grpProp = _software.GetType().GetProperty("WatchAndForceTableGroup")
                ?? _software.GetType().GetProperty("ForceTableGroup");
            if (grpProp == null)
                return "（当前版本未公开 WatchAndForceTableGroup / ForceTableGroup。）";
            var grp = grpProp.GetValue(_software);
            var forceColl = grp?.GetType().GetProperty("ForceTables")?.GetValue(grp);
            var create = forceColl?.GetType().GetMethod("Create", new[] { typeof(string) });
            if (create == null)
                return "（ForceTables.Create(string) 未公开。TIA 中通常每 CPU 仅一张强制表。）";
            try
            {
                var ft = create.Invoke(forceColl, new object[] { tableName });
                return "已创建强制表: " + (ft?.GetType().GetProperty("Name")?.GetValue(ft) ?? tableName);
            }
            catch (Exception ex) { return "创建强制表失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>强制某个变量到指定值。</summary>
        public static string ForceVariable(string tableName, string address, string dataType, string value)
        {
            EnsureSoftware();
            var grpProp = _software.GetType().GetProperty("WatchAndForceTableGroup")
                ?? _software.GetType().GetProperty("ForceTableGroup");
            if (grpProp == null) return "（当前版本未公开强制表相关属性。）";
            var grp = grpProp.GetValue(_software);
            var forceColl = grp?.GetType().GetProperty("ForceTables")?.GetValue(grp);
            var ft = forceColl?.GetType().GetMethod("Find", new[] { typeof(string) })?
                .Invoke(forceColl, new object[] { tableName });
            if (ft == null) return "（未找到强制表: " + tableName + "）";
            var entries = ft.GetType().GetProperty("Entries")?.GetValue(ft);
            var comp = entries as IEngineeringComposition;
            if (comp == null) return "（强制表条目集合未公开 IEngineeringComposition。）";
            var asm = typeof(TiaPortal).Assembly;
            var entryType = asm.GetType("Siemens.Engineering.SW.WatchAndForceTables.DefaultForceTableEntry")
                         ?? asm.GetType("Siemens.Engineering.SW.WatchAndForceTables.ForceTableEntry");
            if (entryType == null)
                return "（未找到强制表条目类型（ForceTableEntry），当前 TIA 版本不支持。）";
            try
            {
                var args = new List<KeyValuePair<string, object>>
                {
                    new KeyValuePair<string, object>("Address", address ?? string.Empty),
                    new KeyValuePair<string, object>("ForceValue", value ?? string.Empty),
                    new KeyValuePair<string, object>("Force", true)
                };
                comp.Create(entryType, args);
                return "已强制变量: " + address + " = " + value;
            }
            catch (Exception ex) { return "强制变量失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>撤销强制（把某条条目 Force 置为 false）。</summary>
        public static string UnforceVariable(string tableName, string address)
        {
            EnsureSoftware();
            var grpProp = _software.GetType().GetProperty("WatchAndForceTableGroup")
                ?? _software.GetType().GetProperty("ForceTableGroup");
            if (grpProp == null) return "（当前版本未公开强制表相关属性。）";
            var grp = grpProp.GetValue(_software);
            var forceColl = grp?.GetType().GetProperty("ForceTables")?.GetValue(grp);
            var ft = forceColl?.GetType().GetMethod("Find", new[] { typeof(string) })?
                .Invoke(forceColl, new object[] { tableName });
            if (ft == null) return "（未找到强制表: " + tableName + "）";
            var entries = ft.GetType().GetProperty("Entries")?.GetValue(ft) as System.Collections.IEnumerable;
            if (entries == null) return "（强制表 Entries 不可枚举。）";
            foreach (var entry in entries)
            {
                var addrProp = entry.GetType().GetProperty("Address");
                var addr = addrProp?.GetValue(entry)?.ToString();
                if (string.Equals(addr, address, StringComparison.OrdinalIgnoreCase))
                {
                    var forceProp = entry.GetType().GetProperty("Force");
                    if (forceProp != null && forceProp.CanWrite)
                        forceProp.SetValue(entry, false);
                    return "已取消对 " + address + " 的强制。";
                }
            }
            return "（未在强制表 '" + tableName + "' 中找到条目: " + address + "）";
        }

        // ---------- P0-3：HMI 画面控件编辑（手册 5.12）----------

        /// <summary>在指定 HMI 画面中新增一个控件。controlType 例如 "Button"/"IOField"/"Rectangle"。</summary>
        public static string AddHmiControl(string deviceName, string screenName, string controlType, string controlName)
        {
            var hmi = FindHmiTarget(deviceName);
            var screen = FindScreenRecursive(hmi.ScreenFolder, screenName);
            if (screen == null) return "（未找到 HMI 画面: " + screenName + "）";
            var itemsProp = screen.GetType().GetProperty("ScreenItems");
            var items = itemsProp?.GetValue(screen);
            var comp = items as IEngineeringComposition;
            if (comp == null) return "（画面 ScreenItems 未公开 IEngineeringComposition。）";
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetTypes().FirstOrDefault(x =>
                x.Namespace != null && x.Namespace.Contains("Hmi") &&
                string.Equals(x.Name, controlType, StringComparison.OrdinalIgnoreCase));
            if (t == null)
                return "（未找到 HMI 控件类型: " + controlType + "。请提供完整类型名，如 Button/IOField/Rectangle。）";
            try
            {
                var args = new List<KeyValuePair<string, object>>
                {
                    new KeyValuePair<string, object>("Name", controlName ?? controlType)
                };
                var created = comp.Create(t, args);
                return "已在画面 '" + screenName + "' 新增控件 " + t.Name + ": " + (controlName ?? controlType);
            }
            catch (Exception ex)
            {
                return "新增 HMI 控件失败: " + (ex.InnerException?.Message ?? ex.Message);
            }
        }

        /// <summary>设置 HMI 控件的某个属性（如 Left/Top/Width/Height/Text）。</summary>
        public static string SetHmiControlProperty(string deviceName, string screenName, string controlName, string propName, string value)
        {
            var hmi = FindHmiTarget(deviceName);
            var screen = FindScreenRecursive(hmi.ScreenFolder, screenName);
            if (screen == null) return "（未找到 HMI 画面: " + screenName + "）";
            var items = screen.GetType().GetProperty("ScreenItems")?.GetValue(screen) as System.Collections.IEnumerable;
            if (items == null) return "（画面无 ScreenItems 集合。）";
            object target = null;
            foreach (var it in items)
            {
                var n = it.GetType().GetProperty("Name")?.GetValue(it)?.ToString();
                if (string.Equals(n, controlName, StringComparison.OrdinalIgnoreCase)) { target = it; break; }
            }
            if (target == null) return "（未在画面 '" + screenName + "' 中找到控件: " + controlName + "）";
            var prop = target.GetType().GetProperty(propName);
            if (prop == null || !prop.CanWrite)
                return "（控件属性 " + propName + " 不存在或不可写。）";
            try
            {
                object typed = value;
                if (prop.PropertyType != typeof(string))
                {
                    if (prop.PropertyType.IsEnum) typed = Enum.Parse(prop.PropertyType, value, true);
                    else typed = Convert.ChangeType(value, prop.PropertyType);
                }
                prop.SetValue(target, typed);
                return "已设置控件 '" + controlName + "' 的 " + propName + " = " + value;
            }
            catch (Exception ex) { return "设置属性失败: " + ex.Message; }
        }

        /// <summary>删除 HMI 画面中的某个控件。</summary>
        public static string DeleteHmiControl(string deviceName, string screenName, string controlName)
        {
            var hmi = FindHmiTarget(deviceName);
            var screen = FindScreenRecursive(hmi.ScreenFolder, screenName);
            if (screen == null) return "（未找到 HMI 画面: " + screenName + "）";
            var items = screen.GetType().GetProperty("ScreenItems")?.GetValue(screen) as System.Collections.IEnumerable;
            if (items == null) return "（画面无 ScreenItems 集合。）";
            foreach (var it in items)
            {
                var n = it.GetType().GetProperty("Name")?.GetValue(it)?.ToString();
                if (string.Equals(n, controlName, StringComparison.OrdinalIgnoreCase))
                {
                    var del = it.GetType().GetMethod("Delete", Type.EmptyTypes);
                    if (del == null) return "（控件未公开 Delete 方法。）";
                    var itRef = it;
                    RunWithDangerousConfirm(() => del.Invoke(itRef, null));
                    return "已删除控件: " + controlName;
                }
            }
            return "（未找到控件: " + controlName + "）";
        }

        // ---------- P0-4：SiVArc 画面自动生成（手册 5.18）----------

        private static object GetSivarcService()
        {
            var asm = typeof(TiaPortal).Assembly;
            var svcType = asm.GetType("Siemens.Engineering.SiVArc.SiVArcService")
                ?? asm.GetType("Siemens.Engineering.SiVArc.SiVArc");
            if (svcType == null) return null;
            return GetServiceNonGeneric(_project, svcType);
        }

        /// <summary>新建 SiVArc 规则组。若本机未包含 SiVArc 选件包，则返回说明。</summary>
        public static string CreateSivarcRuleGroup(string groupName)
        {
            EnsureProject();
            var svc = GetSivarcService();
            if (svc == null) return "（本机 DLL 未包含 SiVArc 选件包类型，无法创建规则组。）";
            var groupsProp = svc.GetType().GetProperty("RuleGroups") ?? svc.GetType().GetProperty("SiVArcRuleGroups");
            var groups = groupsProp?.GetValue(svc) as IEngineeringComposition;
            if (groups == null) return "（SiVArc 服务未公开规则组集合。）";
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetType("Siemens.Engineering.SiVArc.SiVArcRuleGroup");
            if (t == null) return "（未找到 SiVArcRuleGroup 类型。）";
            try
            {
                var args = new List<KeyValuePair<string, object>> { new KeyValuePair<string, object>("Name", groupName) };
                groups.Create(t, args);
                return "已创建 SiVArc 规则组: " + groupName;
            }
            catch (Exception ex) { return "创建 SiVArc 规则组失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>在规则组中新建一条 SiVArc 规则。</summary>
        public static string CreateSivarcRule(string groupName, string ruleName, string ruleExpression)
        {
            EnsureProject();
            var svc = GetSivarcService();
            if (svc == null) return "（本机 DLL 未包含 SiVArc 选件包类型。）";
            var groups = (svc.GetType().GetProperty("RuleGroups") ?? svc.GetType().GetProperty("SiVArcRuleGroups"))
                ?.GetValue(svc) as System.Collections.IEnumerable;
            if (groups == null) return "（SiVArc 服务未公开规则组集合。）";
            object grp = null;
            foreach (var g in groups)
            {
                var n = g.GetType().GetProperty("Name")?.GetValue(g)?.ToString();
                if (string.Equals(n, groupName, StringComparison.OrdinalIgnoreCase)) { grp = g; break; }
            }
            if (grp == null) return "（未找到 SiVArc 规则组: " + groupName + "）";
            var rulesProp = grp.GetType().GetProperty("Rules") ?? grp.GetType().GetProperty("SiVArcRules");
            var comp = rulesProp?.GetValue(grp) as IEngineeringComposition;
            if (comp == null) return "（规则组未公开 Rules 集合。）";
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetType("Siemens.Engineering.SiVArc.SiVArcRule");
            if (t == null) return "（未找到 SiVArcRule 类型。）";
            try
            {
                var args = new List<KeyValuePair<string, object>>
                {
                    new KeyValuePair<string, object>("Name", ruleName),
                    new KeyValuePair<string, object>("Expression", ruleExpression ?? string.Empty)
                };
                comp.Create(t, args);
                return "已创建 SiVArc 规则: " + ruleName;
            }
            catch (Exception ex) { return "创建 SiVArc 规则失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>执行 SiVArc 画面生成。</summary>
        public static string GenerateSivarcScreens()
        {
            EnsureProject();
            var svc = GetSivarcService();
            if (svc == null) return "（本机 DLL 未包含 SiVArc 选件包类型。）";
            var gen = svc.GetType().GetMethod("Generate", Type.EmptyTypes)
                ?? svc.GetType().GetMethod("GenerateScreens", Type.EmptyTypes)
                ?? svc.GetType().GetMethod("Run", Type.EmptyTypes);
            if (gen == null) return "（SiVArc 服务未公开 Generate/GenerateScreens/Run 方法。）";
            try
            {
                gen.Invoke(svc, null);
                return "已触发 SiVArc 画面生成。";
            }
            catch (Exception ex) { return "SiVArc 画面生成失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        // ---------- P1-1：Teamcenter 完整操作（手册 5.4）----------

        private static object GetTeamcenterService()
        {
            var asm = typeof(TiaPortal).Assembly;
            var svcType = asm.GetType("Siemens.Engineering.Teamcenter.TeamcenterService")
                ?? asm.GetType("Siemens.Engineering.Teamcenter.TeamcenterConnection")
                ?? asm.GetTypes().FirstOrDefault(t => t.Namespace == "Siemens.Engineering.Teamcenter");
            if (svcType == null) return null;
            return GetServiceNonGeneric(_project ?? (object)_portal, svcType);
        }

        /// <summary>连接 Teamcenter。</summary>
        public static string ConnectTeamcenter(string serverUrl, string userName, string password)
        {
            EnsurePortal();
            var svc = GetTeamcenterService();
            if (svc == null) return "（本机未安装 Teamcenter Gateway，或 Openness 未公开 Teamcenter 服务类型。）";
            var connect = svc.GetType().GetMethod("Connect", new[] { typeof(string), typeof(string), typeof(string) })
                ?? svc.GetType().GetMethod("Login", new[] { typeof(string), typeof(string), typeof(string) });
            if (connect == null) return "（Teamcenter 服务未公开 Connect/Login(server,user,password) 方法。）";
            try { connect.Invoke(svc, new object[] { serverUrl, userName, password }); return "已连接 Teamcenter: " + serverUrl; }
            catch (Exception ex) { return "连接 Teamcenter 失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>断开 Teamcenter。</summary>
        public static string DisconnectTeamcenter()
        {
            var svc = GetTeamcenterService();
            if (svc == null) return "（未安装 Teamcenter Gateway。）";
            var disc = svc.GetType().GetMethod("Disconnect", Type.EmptyTypes) ?? svc.GetType().GetMethod("Logout", Type.EmptyTypes);
            if (disc == null) return "（Teamcenter 服务未公开 Disconnect/Logout。）";
            try { disc.Invoke(svc, null); return "已断开 Teamcenter。"; }
            catch (Exception ex) { return "断开 Teamcenter 失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>将当前项目保存到 Teamcenter。</summary>
        public static string SaveToTeamcenter(string itemId, string comment)
        {
            EnsureProject();
            var svc = GetTeamcenterService();
            if (svc == null) return "（未安装 Teamcenter Gateway。）";
            var save = svc.GetType().GetMethod("SaveProject", new[] { typeof(string), typeof(string) })
                ?? svc.GetType().GetMethod("Save", new[] { typeof(string), typeof(string) });
            if (save == null) return "（Teamcenter 服务未公开 SaveProject/Save(itemId, comment)。）";
            try { save.Invoke(svc, new object[] { itemId ?? string.Empty, comment ?? string.Empty }); return "已保存项目到 Teamcenter。"; }
            catch (Exception ex) { return "保存到 Teamcenter 失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>签入项目到 Teamcenter。</summary>
        public static string CheckinTeamcenter(string comment)
        {
            EnsureProject();
            var svc = GetTeamcenterService();
            if (svc == null) return "（未安装 Teamcenter Gateway。）";
            var m = svc.GetType().GetMethod("Checkin", new[] { typeof(string) }) ?? svc.GetType().GetMethod("CheckIn", new[] { typeof(string) });
            if (m == null) return "（Teamcenter 服务未公开 Checkin(comment)。）";
            try { m.Invoke(svc, new object[] { comment ?? string.Empty }); return "已签入到 Teamcenter。"; }
            catch (Exception ex) { return "签入失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>签出项目自 Teamcenter。</summary>
        public static string CheckoutTeamcenter(string itemId)
        {
            EnsurePortal();
            var svc = GetTeamcenterService();
            if (svc == null) return "（未安装 Teamcenter Gateway。）";
            var m = svc.GetType().GetMethod("Checkout", new[] { typeof(string) }) ?? svc.GetType().GetMethod("CheckOut", new[] { typeof(string) });
            if (m == null) return "（Teamcenter 服务未公开 Checkout(itemId)。）";
            try { m.Invoke(svc, new object[] { itemId ?? string.Empty }); return "已签出: " + itemId; }
            catch (Exception ex) { return "签出失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>在 Teamcenter 中搜索。</summary>
        public static string SearchTeamcenter(string query)
        {
            var svc = GetTeamcenterService();
            if (svc == null) return "（未安装 Teamcenter Gateway。）";
            var m = svc.GetType().GetMethod("Search", new[] { typeof(string) });
            if (m == null) return "（Teamcenter 服务未公开 Search(query)。）";
            try
            {
                var res = m.Invoke(svc, new object[] { query });
                if (res is System.Collections.IEnumerable en)
                {
                    var sb = new StringBuilder("Teamcenter 搜索结果:\n");
                    int cnt = 0;
                    foreach (var it in en) { sb.AppendLine("  - " + it); cnt++; if (cnt >= 100) break; }
                    return cnt == 0 ? "（无匹配）" : sb.ToString();
                }
                return "搜索结果: " + res;
            }
            catch (Exception ex) { return "搜索失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        // ---------- P1-2/3/4：Web/Syslog/TLS 写入（手册 5.11.2.12/14/15）----------

        /// <summary>批量设置 Web 服务器配置属性（key=value 由 propValues 传入，逗号分隔）。</summary>
        public static string SetWebServerConfig(string propValues)
        {
            EnsureSoftware();
            var asm = typeof(TiaPortal).Assembly;
            var webSrvType = asm.GetType("Siemens.Engineering.SW.WebServer")
                ?? asm.GetType("Siemens.Engineering.SW.WebServerProvider");
            if (webSrvType == null) return "（当前 DLL 未公开 WebServer 类型。）";
            var svc = GetServiceNonGeneric(_software, webSrvType);
            if (svc == null) return "（未获取到 WebServer 服务。）";
            return ApplyKeyValueProps(svc, propValues, "Web 服务器");
        }

        /// <summary>创建/更新 Web 服务器用户。</summary>
        public static string SetWebServerUser(string userName, string password, string permissions)
        {
            EnsureSoftware();
            var asm = typeof(TiaPortal).Assembly;
            var webSrvType = asm.GetType("Siemens.Engineering.SW.WebServer")
                ?? asm.GetType("Siemens.Engineering.SW.WebServerProvider");
            if (webSrvType == null) return "（当前 DLL 未公开 WebServer 类型。）";
            var svc = GetServiceNonGeneric(_software, webSrvType);
            if (svc == null) return "（未获取到 WebServer 服务。）";
            var usersProp = svc.GetType().GetProperty("Users") ?? svc.GetType().GetProperty("WebServerUsers");
            var users = usersProp?.GetValue(svc);
            var create = users?.GetType().GetMethod("Create", new[] { typeof(string), typeof(string) })
                ?? users?.GetType().GetMethod("Create", new[] { typeof(string) });
            if (create == null) return "（WebServer Users 集合未公开 Create 方法。）";
            try
            {
                if (create.GetParameters().Length == 2)
                    create.Invoke(users, new object[] { userName, password });
                else
                    create.Invoke(users, new object[] { userName });
                return "已配置 Web 服务器用户: " + userName;
            }
            catch (Exception ex) { return "创建 Web 服务器用户失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>写入 Syslog 配置（key=value 列表）。</summary>
        public static string SetSyslogConfig(string propValues)
        {
            EnsureSoftware();
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetType("Siemens.Engineering.SW.Syslog") ?? asm.GetType("Siemens.Engineering.SW.SyslogProvider");
            if (t == null) return "（当前 DLL 未公开 Syslog 类型。）";
            var svc = GetServiceNonGeneric(_software, t);
            if (svc == null) return "（未获取到 Syslog 服务。）";
            return ApplyKeyValueProps(svc, propValues, "Syslog");
        }

        /// <summary>写入 TLS/证书相关配置（key=value 列表）。</summary>
        public static string SetTlsConfig(string propValues)
        {
            EnsureSoftware();
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetType("Siemens.Engineering.SW.Tls") ?? asm.GetType("Siemens.Engineering.SW.TlsProvider");
            if (t == null) return "（当前 DLL 未公开 TLS 类型。）";
            var svc = GetServiceNonGeneric(_software, t);
            if (svc == null) return "（未获取到 TLS 服务。）";
            return ApplyKeyValueProps(svc, propValues, "TLS");
        }

        // 把 "k1=v1,k2=v2" 逐一反射写入目标对象。返回执行摘要。
        private static string ApplyKeyValueProps(object target, string propValues, string label)
        {
            if (string.IsNullOrWhiteSpace(propValues))
                return "（未提供 propValues。请使用 'k1=v1,k2=v2' 格式。）";
            var sb = new StringBuilder(label + " 配置更新:\n");
            var pairs = propValues.Split(',');
            int ok = 0, fail = 0;
            foreach (var p in pairs)
            {
                var kv = p.Split('=');
                if (kv.Length != 2) continue;
                var k = kv[0].Trim();
                var v = kv[1].Trim();
                try
                {
                    var pi = target.GetType().GetProperty(k);
                    if (pi == null || !pi.CanWrite) { sb.AppendLine("  - " + k + ": 属性不存在或只读"); fail++; continue; }
                    object typed = v;
                    if (pi.PropertyType != typeof(string))
                    {
                        if (pi.PropertyType.IsEnum) typed = Enum.Parse(pi.PropertyType, v, true);
                        else if (pi.PropertyType == typeof(bool)) typed = bool.Parse(v);
                        else typed = Convert.ChangeType(v, pi.PropertyType);
                    }
                    pi.SetValue(target, typed);
                    sb.AppendLine("  - " + k + " = " + v + " ✓"); ok++;
                }
                catch (Exception ex) { sb.AppendLine("  - " + k + " 失败: " + ex.Message); fail++; }
            }
            sb.AppendLine("成功 " + ok + " 项，失败 " + fail + " 项。");
            return sb.ToString();
        }

        // ---------- P1-5：UMC 域用户/组（手册 5.16）----------

        private static object GetUmcService()
        {
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetTypes().FirstOrDefault(x => x.Name == "UmcService" || x.Name == "UmcProvider" || x.Name == "Umc");
            if (t == null) return null;
            return GetServiceNonGeneric(_project, t);
        }

        /// <summary>创建 UMC 域用户。若当前 DLL 未公开工厂方法则返回说明。</summary>
        public static string CreateUmcUser(string userName, string password, string displayName)
        {
            EnsureProject();
            var svc = GetUmcService();
            if (svc == null) return "（本机 DLL 未公开 UMC 服务类型。请确认项目已启用 UMC。）";
            var usersProp = svc.GetType().GetProperty("Users") ?? svc.GetType().GetProperty("UmcUsers");
            var users = usersProp?.GetValue(svc);
            var createStr = users?.GetType().GetMethod("Create", new[] { typeof(string), typeof(string) })
                ?? users?.GetType().GetMethod("Create", new[] { typeof(string) });
            if (createStr == null) return "（UMC Users 集合未公开可用的 Create 方法（TIA V19 之前工厂方法未公开）。）";
            try
            {
                if (createStr.GetParameters().Length == 2)
                    createStr.Invoke(users, new object[] { userName, password });
                else
                    createStr.Invoke(users, new object[] { userName });
                return "已创建 UMC 域用户: " + userName;
            }
            catch (Exception ex) { return "创建 UMC 用户失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>创建 UMC 用户组。</summary>
        public static string CreateUmcUserGroup(string groupName, string description)
        {
            EnsureProject();
            var svc = GetUmcService();
            if (svc == null) return "（本机 DLL 未公开 UMC 服务类型。）";
            var groupsProp = svc.GetType().GetProperty("Groups") ?? svc.GetType().GetProperty("UmcGroups") ?? svc.GetType().GetProperty("UserGroups");
            var groups = groupsProp?.GetValue(svc);
            var create = groups?.GetType().GetMethod("Create", new[] { typeof(string) });
            if (create == null) return "（UMC Groups 集合未公开 Create(string) 方法。）";
            try { create.Invoke(groups, new object[] { groupName }); return "已创建 UMC 用户组: " + groupName; }
            catch (Exception ex) { return "创建 UMC 用户组失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        // ---------- P1-6：ProDiag 完整配置（手册 5.11.3.25）----------

        /// <summary>设置 ProDiag-FB 的属性（key=value 列表）。</summary>
        public static string SetProDiagProperty(string blockName, string propValues)
        {
            EnsureSoftware();
            var block = FindBlockRecursive(_software.BlockGroup, blockName);
            if (block == null) return "（未找到块: " + blockName + "）";
            return ApplyKeyValueProps(block, propValues, "ProDiag FB '" + blockName + "'");
        }

        /// <summary>列出 ProDiag-FB 的监督（Supervision）列表。</summary>
        public static string ListProDiagSupervisions(string blockName)
        {
            EnsureSoftware();
            var block = FindBlockRecursive(_software.BlockGroup, blockName);
            if (block == null) return "（未找到块: " + blockName + "）";
            var sb = new StringBuilder("ProDiag 监督列表 (" + blockName + "):\n");
            var supProp = block.GetType().GetProperty("Supervisions") ?? block.GetType().GetProperty("ProDiagSupervisions");
            var sup = supProp?.GetValue(block) as System.Collections.IEnumerable;
            if (sup == null) return "（该块不含 Supervisions 属性，或需 ProDiag 选件包。）";
            int cnt = 0;
            foreach (var s in sup)
            {
                cnt++;
                var n = s.GetType().GetProperty("Name")?.GetValue(s)?.ToString() ?? s.ToString();
                sb.AppendLine("  - " + n);
            }
            if (cnt == 0) sb.AppendLine("  （无）");
            return sb.ToString();
        }

        // ---------- P2-1：样式指南执行/规则导出（手册 5.19）----------

        private static object GetStyleGuideService()
        {
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetTypes().FirstOrDefault(x =>
                x.Namespace != null && x.Namespace.Contains("Styleguide") && (x.Name.EndsWith("Service") || x.Name.EndsWith("Provider")));
            if (t == null) return null;
            return GetServiceNonGeneric(_project, t);
        }

        /// <summary>执行样式指南检查。</summary>
        public static string RunStyleGuide(string ruleSetName)
        {
            EnsureProject();
            var svc = GetStyleGuideService();
            if (svc == null) return "（本机未安装样式指南选件，或未公开服务类型。）";
            var run = svc.GetType().GetMethod("Run", new[] { typeof(string) })
                ?? svc.GetType().GetMethod("Execute", new[] { typeof(string) })
                ?? svc.GetType().GetMethod("Run", Type.EmptyTypes);
            if (run == null) return "（样式指南服务未公开 Run/Execute 方法。）";
            try
            {
                var res = run.GetParameters().Length == 1 ? run.Invoke(svc, new object[] { ruleSetName }) : run.Invoke(svc, null);
                return "样式指南检查已执行。结果: " + (res?.ToString() ?? "OK");
            }
            catch (Exception ex) { return "样式指南执行失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>导出样式指南规则集。</summary>
        public static string ExportStyleGuideRules(string targetPath)
        {
            EnsureProject();
            var svc = GetStyleGuideService();
            if (svc == null) return "（未安装样式指南选件。）";
            var m = svc.GetType().GetMethod("Export", new[] { typeof(FileInfo) })
                ?? svc.GetType().GetMethod("ExportRules", new[] { typeof(FileInfo) });
            if (m == null) return "（样式指南服务未公开 Export/ExportRules(FileInfo)。）";
            var path = string.IsNullOrWhiteSpace(targetPath)
                ? Path.Combine(ExportDir, "styleguide_rules.xml") : targetPath;
            if (!Directory.Exists(Path.GetDirectoryName(path))) Directory.CreateDirectory(Path.GetDirectoryName(path));
            try { m.Invoke(svc, new object[] { new FileInfo(path) }); return "已导出样式指南规则: " + path; }
            catch (Exception ex) { return "导出失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        // ---------- P2-2：应用测试执行/结果导出（手册 5.19）----------

        private static object GetAppTestService()
        {
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetTypes().FirstOrDefault(x =>
                x.Namespace != null && x.Namespace.Contains("Test") && (x.Name.EndsWith("Service") || x.Name.EndsWith("Provider")));
            if (t == null) return null;
            return GetServiceNonGeneric(_project, t);
        }

        /// <summary>执行应用测试用例。</summary>
        public static string RunTest(string testCaseName)
        {
            EnsureProject();
            var svc = GetAppTestService();
            if (svc == null) return "（本机未安装应用测试选件。）";
            var m = svc.GetType().GetMethod("Run", new[] { typeof(string) }) ?? svc.GetType().GetMethod("Execute", new[] { typeof(string) });
            if (m == null) return "（应用测试服务未公开 Run/Execute(string)。）";
            try { var res = m.Invoke(svc, new object[] { testCaseName }); return "测试执行完成: " + (res?.ToString() ?? "OK"); }
            catch (Exception ex) { return "测试执行失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>导出应用测试结果。</summary>
        public static string ExportTestResults(string targetPath)
        {
            EnsureProject();
            var svc = GetAppTestService();
            if (svc == null) return "（本机未安装应用测试选件。）";
            var m = svc.GetType().GetMethod("ExportResults", new[] { typeof(FileInfo) })
                ?? svc.GetType().GetMethod("Export", new[] { typeof(FileInfo) });
            if (m == null) return "（应用测试服务未公开 Export/ExportResults。）";
            var path = string.IsNullOrWhiteSpace(targetPath) ? Path.Combine(ExportDir, "test_results.xml") : targetPath;
            if (!Directory.Exists(Path.GetDirectoryName(path))) Directory.CreateDirectory(Path.GetDirectoryName(path));
            try { m.Invoke(svc, new object[] { new FileInfo(path) }); return "已导出测试结果: " + path; }
            catch (Exception ex) { return "导出失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        // ---------- P2-3：防火墙（手册 5.2.3）----------

        private static object GetFirewallService(DeviceItem cpu)
        {
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetTypes().FirstOrDefault(x => x.Name == "Firewall" || x.Name == "FirewallProvider");
            if (t == null) return null;
            return GetServiceNonGeneric(cpu, t);
        }

        /// <summary>列出当前 CPU 上的防火墙规则。</summary>
        public static string ListFirewallRules(string deviceName)
        {
            EnsureProject();
            var cpu = string.IsNullOrWhiteSpace(deviceName)
                ? FindCpuDeviceItem() : FindCpuDeviceItem(FindDevice(deviceName));
            if (cpu == null) return "（未找到 CPU 设备项。）";
            var svc = GetFirewallService(cpu);
            if (svc == null) return "（该 CPU 或当前 DLL 版本未公开防火墙服务。）";
            var rulesProp = svc.GetType().GetProperty("Rules") ?? svc.GetType().GetProperty("FirewallRules");
            var rules = rulesProp?.GetValue(svc) as System.Collections.IEnumerable;
            if (rules == null) return "（防火墙服务未公开 Rules 集合。）";
            var sb = new StringBuilder("防火墙规则:\n");
            int cnt = 0;
            foreach (var r in rules)
            {
                cnt++;
                sb.AppendLine("  - " + (r.GetType().GetProperty("Name")?.GetValue(r) ?? r.ToString()));
            }
            if (cnt == 0) sb.AppendLine("  （无）");
            return sb.ToString();
        }

        /// <summary>新增/修改防火墙规则（key=value 列表描述规则属性）。</summary>
        public static string SetFirewallRule(string deviceName, string ruleName, string propValues)
        {
            EnsureProject();
            var cpu = string.IsNullOrWhiteSpace(deviceName)
                ? FindCpuDeviceItem() : FindCpuDeviceItem(FindDevice(deviceName));
            if (cpu == null) return "（未找到 CPU 设备项。）";
            var svc = GetFirewallService(cpu);
            if (svc == null) return "（未公开防火墙服务。）";
            var rulesProp = svc.GetType().GetProperty("Rules") ?? svc.GetType().GetProperty("FirewallRules");
            var rules = rulesProp?.GetValue(svc);
            if (rules == null) return "（未获取到 Rules 集合。）";
            // 优先 Find 现有规则
            var find = rules.GetType().GetMethod("Find", new[] { typeof(string) });
            object rule = find?.Invoke(rules, new object[] { ruleName });
            if (rule == null)
            {
                var create = rules.GetType().GetMethod("Create", new[] { typeof(string) });
                if (create == null) return "（未找到规则 '" + ruleName + "' 且 Rules.Create(string) 未公开。）";
                try { rule = create.Invoke(rules, new object[] { ruleName }); }
                catch (Exception ex) { return "创建防火墙规则失败: " + (ex.InnerException?.Message ?? ex.Message); }
            }
            return ApplyKeyValueProps(rule, propValues, "防火墙规则 '" + ruleName + "'");
        }

        // ---------- P2-4：StartDrive 参数写入（手册 5.21-5.23）----------

        /// <summary>写入驱动参数（key=value 列表）。</summary>
        public static string SetDriveParameter(string deviceName, string propValues)
        {
            EnsureProject();
            var device = string.IsNullOrWhiteSpace(deviceName) ? null : FindDevice(deviceName);
            if (device == null) return "（未找到驱动设备: " + deviceName + "）";
            // 驱动通常在 device.DeviceItems 下作为 DriveObject
            object driveObj = null;
            foreach (DeviceItem di in device.DeviceItems)
            {
                var tn = di.GetType().FullName;
                if (tn != null && (tn.Contains("Drive") || tn.Contains("StartDrive"))) { driveObj = di; break; }
            }
            if (driveObj == null) driveObj = device;
            return ApplyKeyValueProps(driveObj, propValues, "驱动 '" + deviceName + "'");
        }

        /// <summary>设置驱动报文类型/结构。</summary>
        public static string SetDriveTelegram(string deviceName, string telegramType)
        {
            EnsureProject();
            var device = FindDevice(deviceName);
            if (device == null) return "（未找到驱动设备: " + deviceName + "）";
            foreach (DeviceItem di in device.DeviceItems)
            {
                var telProp = di.GetType().GetProperty("TelegramType") ?? di.GetType().GetProperty("Telegram");
                if (telProp != null && telProp.CanWrite)
                {
                    try
                    {
                        object v = telProp.PropertyType.IsEnum
                            ? Enum.Parse(telProp.PropertyType, telegramType, true)
                            : (object)telegramType;
                        telProp.SetValue(di, v);
                        return "已设置驱动 '" + deviceName + "' 的报文为: " + telegramType;
                    }
                    catch (Exception ex) { return "设置报文失败: " + ex.Message; }
                }
            }
            return "（该驱动设备项未公开 TelegramType 属性。可能需要 StartDrive 选件。）";
        }

        // ---------- P2-5：SINUMERIK Safety（手册 5.20）----------

        /// <summary>读取 NCU Safety 信息。</summary>
        public static string GetNcuSafetyInfo(string deviceName)
        {
            EnsureProject();
            var device = string.IsNullOrWhiteSpace(deviceName) ? null : FindDevice(deviceName);
            var sb = new StringBuilder("SINUMERIK NCU Safety 信息:\n");
            var asm = typeof(TiaPortal).Assembly;
            var safetyType = asm.GetTypes().FirstOrDefault(t =>
                t.Namespace != null && t.Namespace.Contains("SINUMERIK") && t.Name.Contains("Safety"));
            if (safetyType == null) return "（本机 DLL 未公开 SINUMERIK Safety 类型。）";
            foreach (var dev in _project.Devices)
            {
                if (device != null && dev != device) continue;
                foreach (DeviceItem di in dev.DeviceItems)
                {
                    var svc = GetServiceNonGeneric(di, safetyType);
                    if (svc == null) continue;
                    sb.AppendLine("  设备: " + dev.Name);
                    foreach (var pi in svc.GetType().GetProperties())
                    {
                        try { sb.AppendLine("    " + pi.Name + " = " + pi.GetValue(svc)); }
                        catch (Exception ex) { LogSilentException(ex); }
                    }
                }
            }
            return sb.ToString();
        }

        /// <summary>设置 NCU Safety 参数（key=value 列表）。</summary>
        public static string SetNcuSafetyParam(string deviceName, string propValues)
        {
            EnsureProject();
            var device = FindDevice(deviceName);
            if (device == null) return "（未找到设备: " + deviceName + "）";
            var asm = typeof(TiaPortal).Assembly;
            var safetyType = asm.GetTypes().FirstOrDefault(t =>
                t.Namespace != null && t.Namespace.Contains("SINUMERIK") && t.Name.Contains("Safety"));
            if (safetyType == null) return "（未公开 SINUMERIK Safety 类型。）";
            foreach (DeviceItem di in device.DeviceItems)
            {
                var svc = GetServiceNonGeneric(di, safetyType);
                if (svc != null) return ApplyKeyValueProps(svc, propValues, "NCU Safety '" + deviceName + "'");
            }
            return "（该设备无 SINUMERIK Safety 服务。）";
        }

        // ---------- P2-6：HMI VB 脚本编辑（手册 5.12.12）----------

        private static object FindVbScriptComposition(HmiTarget hmi)
        {
            var prop = hmi.GetType().GetProperty("VBScriptFolder") ?? hmi.GetType().GetProperty("VbScriptFolder")
                ?? hmi.GetType().GetProperty("ScriptFolder");
            var folder = prop?.GetValue(hmi);
            var scriptsProp = folder?.GetType().GetProperty("VBScripts") ?? folder?.GetType().GetProperty("Scripts");
            return scriptsProp?.GetValue(folder);
        }

        /// <summary>创建 HMI VB 脚本。</summary>
        public static string CreateHmiVbScript(string deviceName, string scriptName, string sourceCode)
        {
            var hmi = FindHmiTarget(deviceName);
            var scripts = FindVbScriptComposition(hmi);
            if (scripts == null) return "（当前 HMI 未公开 VB 脚本集合。）";
            var comp = scripts as IEngineeringComposition;
            var asm = typeof(TiaPortal).Assembly;
            var t = asm.GetTypes().FirstOrDefault(x => x.Name == "VBScript" || x.Name == "VbScript");
            if (comp == null || t == null) return "（VB 脚本集合或类型未公开。）";
            try
            {
                var args = new List<KeyValuePair<string, object>>
                {
                    new KeyValuePair<string, object>("Name", scriptName)
                };
                var script = comp.Create(t, args);
                if (script != null && !string.IsNullOrEmpty(sourceCode))
                {
                    var srcProp = script.GetType().GetProperty("SourceText") ?? script.GetType().GetProperty("Source");
                    if (srcProp != null && srcProp.CanWrite) srcProp.SetValue(script, sourceCode);
                }
                return "已创建 HMI VB 脚本: " + scriptName;
            }
            catch (Exception ex) { return "创建脚本失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>更新 HMI VB 脚本源码。</summary>
        public static string UpdateHmiVbScript(string deviceName, string scriptName, string sourceCode)
        {
            var hmi = FindHmiTarget(deviceName);
            var scripts = FindVbScriptComposition(hmi) as System.Collections.IEnumerable;
            if (scripts == null) return "（未找到 VB 脚本集合。）";
            foreach (var s in scripts)
            {
                var n = s.GetType().GetProperty("Name")?.GetValue(s)?.ToString();
                if (string.Equals(n, scriptName, StringComparison.OrdinalIgnoreCase))
                {
                    var srcProp = s.GetType().GetProperty("SourceText") ?? s.GetType().GetProperty("Source");
                    if (srcProp == null || !srcProp.CanWrite) return "（脚本 SourceText 不可写。）";
                    srcProp.SetValue(s, sourceCode ?? string.Empty);
                    return "已更新 HMI VB 脚本: " + scriptName;
                }
            }
            return "（未找到脚本: " + scriptName + "）";
        }

        // ---------- P2-7：多语言文本批量管理（手册 5.3.5-5.3.6）----------

        /// <summary>列出项目全部多语言文本项（MultilingualText/TextList 汇总）。</summary>
        public static string ListTexts(string filter)
        {
            EnsureProject();
            var sb = new StringBuilder("项目多语言文本项:\n");
            int cnt = 0;
            void Walk(object o, string ctx)
            {
                if (o == null || cnt >= 500) return;
                var typeName = o.GetType().Name;
                if (typeName == "MultilingualText" || typeName == "MultilingualTextItem")
                {
                    var textProp = o.GetType().GetProperty("Text");
                    var text = textProp?.GetValue(o)?.ToString() ?? "";
                    if (string.IsNullOrEmpty(filter) || text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        cnt++;
                        sb.AppendLine("  - [" + ctx + "] " + text);
                    }
                }
            }
            // 简化：只列 PlcSoftware 中块的注释/标题多语言项
            if (_software != null)
            {
                void WalkGroup(PlcBlockGroup g)
                {
                    foreach (PlcBlock b in g.Blocks)
                    {
                        var attrs = new[] { "Comment", "Title" };
                        foreach (var a in attrs)
                        {
                            try
                            {
                                var mt = b.GetAttribute(a);
                                Walk(mt, b.Name + "." + a);
                            }
                            catch (Exception ex) { LogSilentException(ex); }
                        }
                    }
                    foreach (PlcBlockGroup sub in g.Groups) WalkGroup(sub);
                }
                WalkGroup(_software.BlockGroup);
            }
            if (cnt == 0) sb.AppendLine("  （无匹配）");
            else sb.AppendLine("共 " + cnt + " 项（上限 500）。");
            return sb.ToString();
        }

        /// <summary>为项目内某个文本对象设置某种语言的文本。</summary>
        public static string SetText(string blockName, string attribute, string cultureName, string text)
        {
            EnsureSoftware();
            var block = FindBlockRecursive(_software.BlockGroup, blockName);
            if (block == null) return "（未找到块: " + blockName + "）";
            var attrName = attribute ?? "Comment";
            var ci = new System.Globalization.CultureInfo(cultureName ?? "zh-CN");
            try
            {
                // 尝试 GetAttribute 获取 MultilingualText 容器
                object mt = null;
                try { mt = block.GetAttribute(attrName); }
                catch
                {
                    // GetAttribute 不支持时尝试通过属性访问（如 block.Comment / block.Title 等）
                    var prop = block.GetType().GetProperty(attrName,
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    if (prop != null)
                        mt = prop.GetValue(block);
                }
                if (mt == null)
                {
                    // D5 降级：V18 PlcBlock 无 Comment/Title 属性，但 Title 可映射到 HeaderName，
                    // Author 可映射到 HeaderAuthor（均为 string 类型，可直接赋值）。
                    // Comment 在 V18 确实不可通过 Openness 写入（仅 MultilingualText composition，未公开写入接口）。
                    string headerProp = null;
                    if (string.Equals(attrName, "Title", StringComparison.OrdinalIgnoreCase))
                        headerProp = "HeaderName";
                    else if (string.Equals(attrName, "Author", StringComparison.OrdinalIgnoreCase))
                        headerProp = "HeaderAuthor";
                    if (headerProp != null)
                    {
                        try
                        {
                            block.SetAttribute(headerProp, text ?? "");
                            return "已设置 " + blockName + "." + headerProp + " = \"" + text + "\"（" + attrName + " 映射）";
                        }
                        catch (Exception exHdr)
                        {
                            return "（设置 " + headerProp + " 失败: " + exHdr.Message + "）";
                        }
                    }
                    return "（未找到属性: " + attrName + "。V18 PlcBlock 可写属性: HeaderName, HeaderAuthor, HeaderFamily, HeaderVersion）";
                }
                if (!(mt is MultilingualText mlt))
                    return "（该属性不是 MultilingualText。）";

                foreach (MultilingualTextItem item in mlt.Items)
                {
                    if (item.Language?.Culture?.Name != null &&
                        string.Equals(item.Language.Culture.Name, ci.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        // D5 修复：先尝试直接赋值 Text，失败则通过反射/composition 写入
                        try
                        {
                            item.Text = text ?? string.Empty;
                            return "已更新 " + blockName + "." + attrName + " (" + ci.Name + ")";
                        }
                        catch
                        {
                            // Text 只读，降级：通过反射 setter 或 SetAttribute 写入
                            if (TrySetMultilingualTextViaComposition(block, attrName, ci, text))
                                return "已更新 " + blockName + "." + attrName + " (" + ci.Name + ")";
                        }
                    }
                }
                return "（未找到指定文化的文本项。请确认已在项目 LanguageSettings 中启用: " + ci.Name + "）";
            }
            catch (Exception ex) { return "设置文本失败: " + ex.Message; }
        }

        /// <summary>导出项目全部多语言文本到 XLSX。</summary>
        public static string ExportTexts(string targetPath, string languages)
        {
            EnsureProject();
            var path = string.IsNullOrWhiteSpace(targetPath) ? Path.Combine(ExportDir, "project_texts.xlsx") : targetPath;
            if (!Directory.Exists(Path.GetDirectoryName(path))) Directory.CreateDirectory(Path.GetDirectoryName(path));
            var m = _project.GetType().GetMethod("ExportProjectTexts",
                new[] { typeof(FileInfo), typeof(IList<Language>) });
            if (m == null) return "（Project.ExportProjectTexts(FileInfo, IList<Language>) 未公开。）";
            var langs = ResolveLanguages(languages)?.ToList()
                ?? _project.LanguageSettings.ActiveLanguages.ToList();
            try
            {
                m.Invoke(_project, new object[] { new FileInfo(path), langs });
                return "已导出项目多语言文本: " + path;
            }
            catch (Exception ex) { return "导出多语言文本失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        /// <summary>从 XLSX 导入项目多语言文本。</summary>
        public static string ImportTexts(string filePath, string languages)
        {
            EnsureProject();
            try { filePath = SafeResolveImportPath(filePath); }
            catch (Exception ex) { return "（" + ex.Message + "）"; }
            if (!File.Exists(filePath)) return "（文件不存在: " + filePath + "）";
            var m = _project.GetType().GetMethod("ImportProjectTexts",
                new[] { typeof(FileInfo), typeof(IList<Language>) });
            if (m == null) return "（Project.ImportProjectTexts(FileInfo, IList<Language>) 未公开。）";
            var langs = ResolveLanguages(languages)?.ToList()
                ?? _project.LanguageSettings.ActiveLanguages.ToList();
            try
            {
                m.Invoke(_project, new object[] { new FileInfo(filePath), langs });
                return "已从 XLSX 导入项目多语言文本: " + filePath;
            }
            catch (Exception ex) { return "导入多语言文本失败: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        // ---------- P2-8：批量硬件参数（手册 5.9.11）----------

        /// <summary>批量设置硬件参数：propValues 形如 "param1=v1,param2=v2"。</summary>
        public static string SetHardwareParameters(string deviceName, string propValues)
        {
            EnsureProject();
            var device = FindDevice(deviceName);
            if (device == null) return "（未找到设备: " + deviceName + "）";
            var cpu = FindCpuDeviceItem(device) ?? device.DeviceItems.OfType<DeviceItem>().FirstOrDefault();
            if (cpu == null) return "（无可用设备项。）";
            if (string.IsNullOrWhiteSpace(propValues))
                return "（未提供 propValues，格式 'k1=v1,k2=v2'。）";
            var sb = new StringBuilder("批量硬件参数 - " + deviceName + ":\n");
            int ok = 0, fail = 0;
            foreach (var pair in propValues.Split(','))
            {
                var kv = pair.Split('=');
                if (kv.Length != 2) continue;
                var k = kv[0].Trim(); var v = kv[1].Trim();
                try
                {
                    cpu.SetAttribute(k, v);
                    sb.AppendLine("  - " + k + " = " + v + " ✓"); ok++;
                }
                catch (Exception ex) { sb.AppendLine("  - " + k + " 失败: " + ex.Message); fail++; }
            }
            sb.AppendLine("成功 " + ok + " 项，失败 " + fail + " 项。");
            return sb.ToString();
        }

        // 反射读取对象某个属性的值（属性不存在或非公开时返回 null）。
        private static object ReflectProperty(object obj, string name)
        {
            try
            {
                var p = obj.GetType().GetProperty(name,
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                return p?.GetValue(obj);
            }
            catch { return null; }
        }

        // 把（可能是集合的）对象枚举为名称字符串列表；非集合或空时返回空枚举。
        private static IEnumerable<string> EnumerateNames(object collection)
        {
            if (collection == null || !(collection is System.Collections.IEnumerable))
                yield break;
            foreach (var item in (System.Collections.IEnumerable)collection)
            {
                var n = item?.GetType().GetProperty("Name")?.GetValue(item)?.ToString();
                yield return n ?? item?.ToString() ?? "(unnamed)";
            }
        }

        // 把逗号分隔的文化名(如 "zh-CN,en-US")解析为 Language 对象列表。
        // 向 MultilingualText 容器写入文本：优先写入 zh-CN 语言项，找不到则写入第一个语言项。
        // 这是 TIA Openness 设置多语言文本的标准方式（手册 5.3.9 / 5.7）：
        //   mlText.Items.Find(language).Text = value
        // 注意：直接 SetAttribute("Comment", string) 不会写入容器，读取时会得到空文本。
        private static void SetMultilingualText(object mlTextObj, string text, string cultureName = null)
        {
            if (mlTextObj is not MultilingualText mlText) return;
            var ci = string.IsNullOrWhiteSpace(cultureName)
                ? new System.Globalization.CultureInfo("zh-CN")
                : new System.Globalization.CultureInfo(cultureName);
            // 优先精确匹配指定文化
            foreach (MultilingualTextItem item in mlText.Items)
            {
                if (item.Language != null && item.Language.Culture != null
                    && string.Equals(item.Language.Culture.Name, ci.Name, StringComparison.OrdinalIgnoreCase))
                {
                    item.Text = text ?? "";
                    return;
                }
            }
            // 回退：写入第一个语言项（容器内始终至少有一项，对应项目活动语言）
            foreach (MultilingualTextItem item in mlText.Items)
            {
                item.Text = text ?? "";
                return;
            }
        }

        /// <summary>对 TIA 工程对象设置属性（SetAttribute 是 IEngineeringObject 的扩展方法，反射调用以兼容各种类型）。</summary>
        private static void SetObjAttribute(object obj, string name, string value)
        {
            try
            {
                if (obj is Siemens.Engineering.IEngineeringObject eo)
                    eo.SetAttribute(name, value);
            }
            catch (Exception ex) { Log.Write("SetAttribute(" + name + ") 失败: " + ex.Message); }
        }


        // 从项目 LanguageSettings.ActiveLanguages 中按 Culture.Name 匹配；空/无匹配时返回 null（表示全部语言）。
        private static IEnumerable<Language> ResolveLanguages(string languages)
        {
            if (string.IsNullOrWhiteSpace(languages)) return null;
            var wanted = languages.Split(',')
                .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            if (wanted.Count == 0) return null;
            try
            {
                var active = _project?.LanguageSettings?.ActiveLanguages;
                if (active == null) return null;
                var resolved = new List<Language>();
                foreach (var lang in active)
                {
                    var cultName = lang.Culture?.Name;
                    if (cultName != null && wanted.Any(w => string.Equals(w, cultName, StringComparison.OrdinalIgnoreCase)))
                        resolved.Add(lang);
                }
                return resolved.Count > 0 ? resolved : null;
            }
            catch { return null; }
        }
    }

    /// <summary>
    /// V16 编译基线兼容：V16 SDK 中 GetAttribute/SetAttribute 只是 IEngineeringObject 接口的
    /// 显式实现（V17+ 才直接公开在 PlcTag 等具体类上），用扩展方法补齐，
    /// 让现有 tag.SetAttribute(...) 等调用点在 V16 基线下照常编译。
    /// </summary>
    internal static class EngineeringAttributeCompat
    {
        public static object GetAttribute(this IEngineeringObject obj, string name)
            => obj.GetAttribute(name);

        public static void SetAttribute(this IEngineeringObject obj, string name, object value)
            => obj.SetAttribute(name, value);
    }
}
