using System.IO;
using System.Text.Json;
using System.Windows;

namespace PlcHmi.Framework.UI.Themes;

/// <summary>
/// 主题管理器：在浅色/深色之间动态切换，并将偏好持久化到本地文件。
///
/// 原理：
/// - SharedStyles.xaml 中所有颜色引用使用 DynamicResource
/// - Application.Resources.MergedDictionaries 包含 SharedColors.xaml（色板）和 SharedStyles.xaml（样式）
/// - 切换时，把 SharedColors.xaml 替换为 SharedColors.Dark.xaml（或反过来）
/// - DynamicResource 自动跟踪资源变化，所有 UI 元素即时更新
/// - 主题偏好持久化到 %LOCALAPPDATA%\PostFermentation\{AppName}\theme.json
///   每个宿主应用（Server/Client）通过 Initialize 时传入不同 appName 实现独立存储。
/// </summary>
public static class ThemeManager
{
    private const string LightUri = "pack://application:,,,/PlcHmi.Framework.UI;component/Themes/SharedColors.xaml";
    private const string DarkUri = "pack://application:,,,/PlcHmi.Framework.UI;component/Themes/SharedColors.Dark.xaml";

    private static string _appName = "Shared";
    private static string SettingsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PostFermentation", _appName);
    private static string SettingsFile => Path.Combine(SettingsDir, "theme.json");

    /// <summary>当前是否深色模式。</summary>
    public static bool IsDarkMode { get; private set; }

    /// <summary>主题切换事件（供 UI 更新按钮文本等）。</summary>
    public static event Action<bool>? ThemeChanged;

    /// <summary>切换深浅主题。</summary>
    public static void Toggle(Application app)
    {
        ApplyTheme(app, !IsDarkMode);
    }

    /// <summary>应用指定主题，并持久化偏好。</summary>
    public static void ApplyTheme(Application app, bool dark)
    {
        IsDarkMode = dark;

        var uri = new Uri(dark ? DarkUri : LightUri, UriKind.Absolute);
        var mergedDicts = app.Resources.MergedDictionaries;
        var newColors = new ResourceDictionary { Source = uri };

        // 找到并替换色板字典
        var replaced = false;
        for (int i = 0; i < mergedDicts.Count; i++)
        {
            var md = mergedDicts[i];
            if (md.Source != null &&
                (md.Source.OriginalString.Contains("SharedColors") && !md.Source.OriginalString.Contains("Dark") ||
                 md.Source.OriginalString.Contains("SharedColors.Dark")))
            {
                mergedDicts[i] = newColors;
                replaced = true;
                break;
            }
        }

        // 如果没找到，添加到最前面
        if (!replaced)
        {
            mergedDicts.Insert(0, newColors);
        }

        SaveTheme(dark);
        ThemeChanged?.Invoke(dark);
    }

    /// <summary>
    /// 初始化主题：从本地文件加载偏好，失败或不存在时用默认值（浅色）。
    /// 应在 App 启动时（RegisterTypes 中）调用。
    /// </summary>
    /// <param name="appName">应用标识（如 "Server"、"Client"），用于隔离主题文件存储路径。</param>
    /// <param name="dark">无已保存偏好时的默认值。</param>
    public static void Initialize(Application app, string appName = "Shared", bool dark = false)
    {
        _appName = appName;
        var saved = LoadTheme();
        ApplyTheme(app, saved ?? dark);
    }

    // ===== 持久化 =====

    /// <summary>保存主题偏好到 %LOCALAPPDATA%\PostFermentation\{AppName}\theme.json。</summary>
    private static void SaveTheme(bool dark)
    {
        try
        {
            Directory.CreateDirectory(SettingsDir);
            var json = JsonSerializer.Serialize(new { dark });
            File.WriteAllText(SettingsFile, json);
        }
        catch
        {
            // 持久化失败不影响运行时切换
        }
    }

    /// <summary>从本地文件加载主题偏好。返回 null 表示文件不存在或读取失败。</summary>
    private static bool? LoadTheme()
    {
        try
        {
            if (!File.Exists(SettingsFile))
                return null;

            var json = File.ReadAllText(SettingsFile);
            var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("dark", out var el) && el.GetBoolean();
        }
        catch
        {
            return null;
        }
    }
}
