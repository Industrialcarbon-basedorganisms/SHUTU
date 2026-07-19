using System.Windows.Controls;

namespace TiaOpennessWpf.Views;

/// <summary>
/// 变量表管理合并页：将原「PLC 变量」（在线编辑）与「变量表编辑」（离线导入）
/// 两个入口合并为单页双模式，通过顶部分段切换在两种工作流之间切换，
/// 内嵌复用 VariablesView / TagEditorView 及其各自的 ViewModel，消除导航入口分裂。
/// </summary>
public partial class TagManagementView : UserControl
{
    public TagManagementView()
    {
        InitializeComponent();
    }
}
