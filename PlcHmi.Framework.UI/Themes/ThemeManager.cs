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
        // 深色下启用 MD 官方对比度自适应：主色/次色自动提亮到与背景达标（默认 4.5:1）
        theme.ColorAdjustment = dark ? new ColorAdjustment() : null;
        // 保持自定义冷淡风 Primary/Secondary 色（宝石蓝 #0358D2 / 电光青 #00DBFC）
        theme.SetPrimaryColor(Color.FromRgb(0x03, 0x58, 0xD2));
        theme.SetSecondaryColor(Color.FromRgb(0x00, 0xDB, 0xFC));
        helper.SetTheme(theme);

        // 2. 切换领域色板字典
        SwapClinicalColors(app, dark);

        // 3. 深色下表面/文本桥接键跟随 MD 官方深色色板（浅色保持临床冷淡风自定义值）
        SyncBridgeKeysWithMd(app, theme, dark);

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

    // ===== MD 深色色板同步 =====

    /// <summary>
    /// 深色模式下由 MD 主题对象驱动的桥接键；
    /// 切回浅色时移除直接项，让 ClinicalColors.xaml（合并字典）重新生效。
    /// </summary>
    private static readonly string[] MdSyncedKeys =
    {
        "ApplicationBackgroundBrush", "CardBackgroundBrush", "CardBackgroundBrushPointerOver",
        "SidebarBackgroundBrush", "CaptionBarBackgroundBrush", "CaptionButtonHoverBackgroundBrush",
        "TextPrimaryBrush", "TextSecondaryBrush", "TextDisabledBrush",
        "StrokeBrush", "StrokeStrongBrush",
        "InputBackgroundBrush", "InputFocusBackgroundBrush",
        "DataGridHeaderBackgroundBrush", "DataGridAltRowBackgroundBrush",
        "SecondarySurfaceBrush", "RowHoverBrush", "AccentBrush",
    };

    private static void SyncBridgeKeysWithMd(Application app, Theme theme, bool dark)
    {
        if (!dark)
        {
            foreach (var key in MdSyncedKeys)
                app.Resources.Remove(key);
            return;
        }

        void Set(string key, Color? color)
        {
            if (color is null) return; // 理论上 Theme.Create 会填满，防御性跳过
            var brush = new SolidColorBrush(color.Value);
            brush.Freeze();
            app.Resources[key] = brush;
        }

        // MD Dark 惯例：白色低透明度叠加表示层级（5% / 10%）
        var overlay5 = Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF);
        var overlay10 = Color.FromArgb(0x19, 0xFF, 0xFF, 0xFF);

        Set("ApplicationBackgroundBrush", theme.Background.Color);
        Set("CardBackgroundBrush", theme.Cards.Background.Color);
        Set("CardBackgroundBrushPointerOver", Lighten(theme.Cards.Background.Color, 0.08));
        Set("SidebarBackgroundBrush", theme.ToolBars.Background.Color);
        Set("CaptionBarBackgroundBrush", theme.ToolBars.Background.Color);
        Set("CaptionButtonHoverBackgroundBrush", Lighten(theme.ToolBars.Background.Color, 0.10));
        Set("TextPrimaryBrush", theme.Foreground.Color);
        Set("TextSecondaryBrush", theme.Headers.Foreground.Color);
        Set("TextDisabledBrush", theme.ForegroundLight.Color);
        Set("StrokeBrush", theme.DataGrids.Border.Color);
        Set("StrokeStrongBrush", theme.ComboBoxes.OutlineInactiveBorder.Color);
        Set("InputBackgroundBrush", theme.TextBoxes.FilledBackground.Color);
        Set("InputFocusBackgroundBrush", theme.TextBoxes.HoverBackground.Color);
        Set("DataGridHeaderBackgroundBrush", overlay10);
        Set("DataGridAltRowBackgroundBrush", overlay5);
        Set("SecondarySurfaceBrush", overlay5);
        Set("RowHoverBrush", theme.DataGrids.RowHoverBackground.Color);
        // 强调色与 MD 控件严格同源：读 SetTheme 写入资源的主色笔刷（已经过 ColorAdjustment 提亮），
        // Theme 对象上的 PrimaryMid 仍是未调整的原始色，不能直接用
        if (app.TryFindResource("MaterialDesign.Brush.Primary") is SolidColorBrush primary)
            Set("AccentBrush", primary.Color);
    }

    private static Color? Lighten(Color? c0, double amount)
    {
        if (c0 is null) return null;
        var c = c0.Value;
        return Color.FromRgb(
            (byte)(c.R + (255 - c.R) * amount),
            (byte)(c.G + (255 - c.G) * amount),
            (byte)(c.B + (255 - c.B) * amount));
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
