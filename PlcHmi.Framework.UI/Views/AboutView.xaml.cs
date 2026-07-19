using System.Windows.Controls;
using PlcHmi.Framework.UI.Services;
using PlcHmi.Framework.UI.ViewModels;

namespace PlcHmi.Framework.UI.Views;

/// <summary>
/// 关于/版本信息页面 —— 框架级可复用 UserControl。
///
/// 嵌入方式：
///   &lt;ui:AboutView x:Name="AboutPanel" /&gt;
///   AboutPanel.SetInfoProvider(() => new AboutInfo { AppName = "...", AppVersion = "..." });
///
/// 框架层自动填充运行环境信息（.NET 版本/OS/计算机名等），
/// 宿主只需通过 SetInfoProvider 注入应用层信息（名称/版本/厂商/配置版本）。
/// </summary>
public partial class AboutView : UserControl
{
    private AboutViewModel? _viewModel;

    public AboutView()
    {
        InitializeComponent();
        TouchScrollHelper.EnableTouchScroll(LayoutRoot);
        _viewModel = new AboutViewModel();
        LayoutRoot.DataContext = _viewModel;
    }

    /// <summary>注入应用信息提供委托（宿主填充应用名称/版本/厂商等）。</summary>
    public void SetInfoProvider(Func<AboutInfo> provider)
    {
        if (_viewModel is null) return;
        _viewModel.InfoProvider = provider;
        _viewModel.LoadAppInfo();
    }
}
