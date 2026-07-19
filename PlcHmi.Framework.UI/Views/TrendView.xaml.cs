using System.Windows.Controls;
using PlcHmi.Framework.UI.ViewModels;

namespace PlcHmi.Framework.UI.Views;

/// <summary>
/// 历史趋势/曲线页面 —— 框架级可复用 UserControl。
///
/// 嵌入方式：
///   &lt;ui:TrendView x:Name="TrendPanel" /&gt;
///   TrendPanel.SetVariableSource(() => store.ForEach(...).Select(v => new TrendVariableItem(...)));
///
/// 不依赖外部图表库（OxyPlot/LiveCharts 等），
/// 用原生 WPF Canvas + Polyline 绘制曲线，Viewbox 自动缩放。
/// </summary>
public partial class TrendView : UserControl
{
    private TrendViewModel? _viewModel;

    public TrendView()
    {
        InitializeComponent();
    }

    /// <summary>注入变量源提供委托（宿主返回可监测的数值型变量列表）。</summary>
    public void SetVariableSource(Func<IReadOnlyList<TrendVariableItem>> provider)
    {
        _viewModel?.Dispose();
        _viewModel = new TrendViewModel { VariableSourceProvider = provider };
        LayoutRoot.DataContext = _viewModel;
        _viewModel.RefreshVariableList();
    }
}
