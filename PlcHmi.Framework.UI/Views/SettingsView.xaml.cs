using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PlcHmi.Framework.UI.Services;
using PlcHmi.Framework.UI.Themes;
using PlcHmi.Framework.UI.ViewModels;

namespace PlcHmi.Framework.UI.Views;

/// <summary>
/// 系统参数设置页面 —— 框架级可复用 UserControl。
///
/// 嵌入方式：
///   &lt;ui:SettingsView x:Name="SettingsPanel" /&gt;
///   // code-behind 注入加载/保存委托：
///   SettingsPanel.SetCallbacks(
///       load: () => new SystemSettingsSnapshot { ... },
///       save: snapshot => { ... return null; });
///
/// 框架层不依赖 NumericDebounceOptions/AlarmTrackerOptions/appsettings.json，
/// 宿主通过 SetCallbacks 注入加载和保存逻辑。
/// 外观（主题切换）卡片始终显示，不依赖 SetCallbacks。
/// </summary>
public partial class SettingsView : UserControl
{
    private SettingsViewModel? _viewModel;

    public SettingsView()
    {
        InitializeComponent();
        // 触摸滚动：设置页 TextBox/Button 密集，PanningMode 会被吃手势，改用 TouchScrollHelper
        TouchScrollHelper.EnableTouchScroll(LayoutRoot);
        Loaded += (_, _) => UpdateThemeButtonHighlight();
    }

    /// <summary>注入加载/保存委托（宿主负责把运行时配置映射到 SystemSettingsSnapshot）。</summary>
    public void SetCallbacks(
        Func<SystemSettingsSnapshot> load,
        Func<SystemSettingsSnapshot, string?> save)
    {
        _viewModel = new SettingsViewModel
        {
            LoadCallback = load,
            SaveCallback = save,
        };
        LayoutRoot.DataContext = _viewModel;
        BusinessSettingsPanel.Visibility = Visibility.Visible;
        _viewModel.Load();
    }

    // ===== 主题切换 =====

    private void LightTheme_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.ApplyTheme(Application.Current, false);
        UpdateThemeButtonHighlight();
    }

    private void DarkTheme_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.ApplyTheme(Application.Current, true);
        UpdateThemeButtonHighlight();
    }

    /// <summary>根据当前主题高亮对应按钮（选中=强调色底白字）。</summary>
    private void UpdateThemeButtonHighlight()
    {
        var accentBrush = TryFindResource("AccentBrush") as Brush;
        var defaultBg = TryFindResource("SecondarySurfaceBrush") as Brush;

        if (ThemeManager.IsDarkMode)
        {
            DarkThemeBtn.Background = accentBrush;
            DarkThemeBtn.Foreground = Brushes.White;
            LightThemeBtn.Background = defaultBg;
            LightThemeBtn.Foreground = TryFindResource("TextPrimaryBrush") as Brush;
        }
        else
        {
            LightThemeBtn.Background = accentBrush;
            LightThemeBtn.Foreground = Brushes.White;
            DarkThemeBtn.Background = defaultBg;
            DarkThemeBtn.Foreground = TryFindResource("TextPrimaryBrush") as Brush;
        }
    }
}
