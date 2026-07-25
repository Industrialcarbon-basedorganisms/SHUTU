using System.Collections.ObjectModel;
using MaterialDesignThemes.Wpf;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 高级功能中心页视图模型：提供卡片列表，点击后以 BaseDialog 承载对应的二级页面。
/// 替代原侧边栏 4 个高级功能导航项，精简导航栏。
/// </summary>
public sealed class AdvancedHubViewModel : ViewModelBase
{
    private readonly MainViewModel _main;

    /// <summary>卡片信息：标题、描述、字体图标、对应的 View 类型与对话框尺寸。</summary>
    public ObservableCollection<HubCard> Cards { get; } = new();

    public RelayCommand<HubCard?> OpenCardCmd { get; }

    public AdvancedHubViewModel() : this(App.MainVm) { }

    public AdvancedHubViewModel(MainViewModel main)
    {
        _main = main;
        OpenCardCmd = new RelayCommand<HubCard?>(OpenCard);

        Cards.Add(new HubCard
        {
            IconKind = PackIconKind.MonitorDashboard,
            Title = "HMI 管理 (WinCC)",
            Description = "列出/导出 HMI 画面，创建空白画面与文件夹，管理 HMI 变量",
            ViewType = typeof(HmiView),
            DialogWidth = 920,
            DialogHeight = 720,
        });
        Cards.Add(new HubCard
        {
            IconKind = PackIconKind.Bookshelf,
            Title = "库 / 主副本",
            Description = "打开全局库，复用其中标准化的块与类型",
            ViewType = typeof(LibraryView),
            DialogWidth = 920,
            DialogHeight = 680,
        });
        Cards.Add(new HubCard
        {
            IconKind = PackIconKind.AccountMultiple,
            Title = "协作与集成",
            Description = "项目归档/元数据、UMAC 用户权限、OPC UA、版本控制、多用户、SiVArc",
            ViewType = typeof(CollaborationView),
            DialogWidth = 960,
            DialogHeight = 760,
        });
        Cards.Add(new HubCard
        {
            IconKind = PackIconKind.SwapHorizontal,
            Title = "导入导出中心",
            Description = "CAx/AML、块/UDT/变量表、HMI 数据、报警、OPC UA XML、SimaticML 的导入导出",
            ViewType = typeof(ImportExportView),
            DialogWidth = 900,
            DialogHeight = 680,
        });
    }

    private void OpenCard(HubCard? card)
    {
        if (card == null) return;
        // 通过反射创建 View 实例（无参构造），再以 BaseDialog 承载。
        var view = (System.Windows.UIElement)System.Activator.CreateInstance(card.ViewType)!;
        _main.ShowDialogWithMask(new Views.BaseDialog(card.Title, view, card.DialogWidth, card.DialogHeight));
    }
}

/// <summary>高级功能卡片数据模型。</summary>
public sealed class HubCard
{
    public PackIconKind IconKind { get; init; } = PackIconKind.CircleOutline;
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public Type ViewType { get; init; } = null!;
    public double DialogWidth { get; init; } = 880;
    public double DialogHeight { get; init; } = 640;
}
