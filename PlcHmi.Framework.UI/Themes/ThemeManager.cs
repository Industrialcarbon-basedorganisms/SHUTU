using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;

namespace PlcHmi.Framework.UI.Themes;

/// <summary>
/// 主题管理器：在浅色/深色之间动态切换，并将偏好持久化到本地文件。
///
/// 原理：
/// - 使用 MaterialDesignInXAML 的 PaletteHelper 切换 BaseTheme（Light / Dark）
/// - 同时切换自定义 ClinicalColors 字典（领域语义色/桥接键随深浅变化）
/// - 主题偏好持久化到 %LOCALAPPDATA%\PostFermentation\{AppName}\theme.json
/// </summary>
public static class ThemeManager
{
    private const string LightUri = "pack://application:,,,/PlcHmi.Framework.UI;component/Themes/ClinicalColors.xaml";
    private const string DarkUri = "pack://application:,,,/PlcHmi.Framework.UI;component/Themes/ClinicalColors.Dark.xaml";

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

        // 1. 切换 MD 基础主题
        var helper = new PaletteHelper();
        var theme = helper.GetTheme();
        theme.SetBaseTheme(dark ? BaseTheme.Dark : BaseTheme.Light);
        // 保持自定义冷淡风 Primary/Secondary 色（宝石蓝 #0358D2 / 电光青 #00DBFC）
        theme.SetPrimaryColor(Color.FromRgb(0x03, 0x58, 0xD2));
        theme.SetSecondaryColor(Color.FromRgb(0x00, 0xDB, 0xFC));
        helper.SetTheme(theme);

        // 2. 切换领域色板字典
        SwapClinicalColors(app, dark);

        SaveTheme(dark);
        ThemeChanged?.Invoke(dark);
    }

    /// <summary>
    /// 初始化主题：从本地文件加载偏好，失败或不存在时用默认值（浅色）。
    /// 应在 App 启动时（RegisterTypes 中）调用。
    /// </summary>
    public static void Initialize(Application app, string appName = "Shared", bool dark = false)
    {
        _appName = appName;
        var saved = LoadTheme();
        ApplyTheme(app, saved ?? dark);
    }

    // ===== 领域色板切换 =====

    private static void SwapClinicalColors(Application app, bool dark)
    {
        var uri = new Uri(dark ? DarkUri : LightUri, UriKind.Absolute);
        var mergedDicts = app.Resources.MergedDictionaries;
        var newColors = new ResourceDictionary { Source = uri };

        // 找到并替换 ClinicalColors 字典
        for (int i = 0; i < mergedDicts.Count; i++)
        {
            var md = mergedDicts[i];
            if (md.Source != null && md.Source.OriginalString.Contains("ClinicalColors"))
            {
                mergedDicts[i] = newColors;
                return;
            }
        }
        // 如果没找到，插入到 MD 字典之后
        mergedDicts.Add(newColors);
    }

    // ===== 持久化 =====

    private static void SaveTheme(bool dark)
    {
        try
        {
            Directory.CreateDirectory(SettingsDir);
            var json = JsonSerializer.Serialize(new { dark });
            File.WriteAllText(SettingsFile, json);
        }
        catch { }
    }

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
