using System.Windows;
using System.Windows.Controls;
using PlcHmi.Framework.UI.Services;
using PlcHmi.Framework.UI.ViewModels;

namespace PlcHmi.Framework.UI.Views;

/// <summary>
/// 诊断/通信监控页面 —— 框架级可复用 UserControl。
///
/// 嵌入方式：
///   &lt;ui:DiagnosticsView x:Name="DiagPanel" /&gt;
///   // code-behind 注入快照提供委托：
///   DiagPanel.SetSnapshotProvider(() => new DiagnosticsSnapshot { ... });
///
/// 框架层不依赖 IPlcService/TcpServer 等具体类型，
/// 宿主通过 SetSnapshotProvider 委托定时返回诊断快照。
/// </summary>
public partial class DiagnosticsView : UserControl
{
    private DiagnosticsViewModel? _viewModel;

    public DiagnosticsView()
    {
        InitializeComponent();
        TouchScrollHelper.EnableTouchScroll(LayoutRoot);
    }

    /// <summary>注入快照提供委托（宿主负责把运行时对象映射到 DiagnosticsSnapshot）。</summary>
    public void SetSnapshotProvider(Func<DiagnosticsSnapshot> provider)
    {
        _viewModel?.Dispose();
        _viewModel = new DiagnosticsViewModel { SnapshotProvider = provider };
        LayoutRoot.DataContext = _viewModel;
    }

    private void DiagnosticsView_Unloaded(object sender, RoutedEventArgs e)
    {
        _viewModel?.Dispose();
        _viewModel = null;
    }
}
