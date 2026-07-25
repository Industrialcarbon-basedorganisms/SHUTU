using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using MaterialDesignThemes.Wpf;
using PlcHmi.Framework.UI.Themes;
using TiaOpennessWpf.ViewModels;

namespace TiaOpennessWpf;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel mainVm)
    {
        InitializeComponent();
        DataContext = mainVm;
        // 标题拼接版本号，便于用户在标题栏直接看到当前版本。
        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        Title = "枢途 v" + (ver?.ToString(3) ?? "1.0.1");
        // 主题图标跟随当前模式（覆盖冷启动恢复与设置页切换场景）
        ThemeManager.ThemeChanged += UpdateThemeGlyph;
        UpdateThemeGlyph(ThemeManager.IsDarkMode);
    }

    // 窗口关闭时 Dispose 主 VM（退订事件、停日志等），避免悬空事件回调。
    protected override void OnClosed(EventArgs e)
    {
        ThemeManager.ThemeChanged -= UpdateThemeGlyph;
        if (DataContext is IDisposable disposable)
        {
            try { disposable.Dispose(); } catch { /* 关闭时忽略清理异常 */ }
        }
        base.OnClosed(e);
    }

    private void ThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.Toggle(Application.Current);
    }

    // 图标表示“点击后切换到的模式”：浅色显示月亮，深色显示太阳
    private void UpdateThemeGlyph(bool dark)
    {
        ThemeGlyph.Kind = dark ? PackIconKind.WeatherSunny : PackIconKind.WeatherNight;
    }

    // 自定义标题栏的窗口控制按钮
    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    // 最大化时调整边框并确保不被任务栏遮挡
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Maximized)
        {
            winChrome.ResizeBorderThickness = new Thickness(0);
        }
        else
        {
            winChrome.ResizeBorderThickness = new Thickness(6);
        }
        RestoreIcon.Kind = WindowState == WindowState.Maximized ? PackIconKind.WindowRestore : PackIconKind.WindowMaximize;
    }

    // ── WM_GETMINMAXINFO：限制最大化窗口为屏幕工作区（排除任务栏） ──
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(WndProc);
    }

    private const int WM_GETMINMAXINFO = 0x0024;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var wa = info.rcWork;
                mmi.ptMaxPosition = new POINT(wa.Left, wa.Top);
                mmi.ptMaxSize = new POINT(wa.Right - wa.Left, wa.Bottom - wa.Top);
            }
            Marshal.StructureToPtr(mmi, lParam, true);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    // 点击状态栏"运行环境"区域，重新检测 Openness 运行环境并展开弹窗。
    private void EnvToggle_Checked(object sender, RoutedEventArgs e)
    {
        App.MainVm.RefreshEnv();
    }

    // 点击"发现新版本"徽章：跳转到「关于」页，用户可在此查看更新日志并下载。
    private void UpdateBadge_Click(object sender, RoutedEventArgs e)
    {
        var vm = App.MainVm;
        var about = vm.NavItems.FirstOrDefault(n => n.View == "AboutView");
        if (about != null)
        {
            vm.CurrentNav = about;
        }
    }

    // ── Native interop ──────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
        public POINT(int x, int y) { X = x; Y = y; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}
