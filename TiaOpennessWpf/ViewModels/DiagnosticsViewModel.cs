using System.Collections.ObjectModel;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 诊断与信息 页面视图模型（操作列表模式，纯只读无需弹窗）。
/// 手册 5.2.13 / 5.2.16 / 5.2.18 / 5.11.2.2 / 5.11.2.5。
/// </summary>
public sealed class DiagnosticsViewModel : OperationListViewModelBase
{
    public DiagnosticsViewModel() : this(App.MainVm) { }

    public DiagnosticsViewModel(MainViewModel main) : base(main)
    {
        foreach (var (title, tool) in new (string, string)[]
        {
            ("门户诊断信息", "tia_get_portal_diagnostics"),
            ("事件类型列表", "tia_list_portal_events"),
            ("TIA Portal 版本", "tia_get_tia_portal_version"),
            ("PLC 校验和", "tia_get_checksum"),
            ("在线连接参数", "tia_get_online_connection_parameters"),
            ("项目只读状态", "tia_get_project_readonly"),
            ("项目元数据", "tia_get_project_metadata"),
        })
        {
            var t = tool;
            Operations.Add(new OperationItem
            {
                Title = title, Group = "诊断查询", NeedDialog = false,
                Description = "只读查询，无需参数",
                BuildRequest = _ => (t, new(), title),
            });
        }
        InitOperations();
    }

    public override List<string> GroupOrder => new() { "诊断查询" };

    protected override string InitialResult =>
        "诊断与信息中心。点击上方按钮查询诊断信息。\n\n"
        + "· 门户诊断/事件/版本（手册 5.2.13/16/18）\n"
        + "· PLC 校验和/在线连接参数（手册 5.11.2.2/5）\n"
        + "· 项目只读状态/元数据（手册 5.3.5）";
}
