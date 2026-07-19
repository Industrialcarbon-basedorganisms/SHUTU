using System.Collections.ObjectModel;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 操作列表中的一项：标题 + 描述 + 字段定义工厂 + 是否需要弹窗。
/// 页面用 ItemsControl 渲染为按钮列表；点击时若 NeedDialog 则弹出 OperationDialog，
/// 否则直接执行。
/// </summary>
public sealed class OperationItem
{
    /// <summary>操作标题（显示在按钮上）。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>操作描述（显示在按钮下方或 tooltip）。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>分组标签（可选，用于在列表中按组分段显示）。</summary>
    public string Group { get; init; } = string.Empty;

    /// <summary>是否需要弹窗填参。纯只读操作设为 false，直接执行。</summary>
    public bool NeedDialog { get; init; } = true;

    /// <summary>
    /// 构建弹窗字段列表（仅在 NeedDialog=true 时调用）。
    /// </summary>
    public Func<List<DialogField>>? BuildFields { get; init; }

    /// <summary>
    /// 执行回调：接收字段字典（键→值），返回 (工具名, 参数字典, 显示标签)。
    /// 页面 VM 拿到后调 _main.RunAsync(tool, args, label) 并写结果。
    /// 对于无弹窗操作，dict 为空字典。
    /// </summary>
    public Func<Dictionary<string, string?>, (string tool, Dictionary<string, object?> args, string label)> BuildRequest { get; init; } = _ => ("", new(), "");
}

/// <summary>
/// 操作列表页面的通用基类：提供操作列表渲染、弹窗打开、结果写入的统一逻辑。
/// 6 个改造页面继承此类，只需定义 Operations 列表即可。
/// </summary>
public abstract class OperationListViewModelBase : ViewModelBase
{
    private readonly MainViewModel _main;
    private string _resultText = string.Empty;
    private bool _isBusy;

    /// <summary>共享主视图模型（子类通过它访问 BlockNames/TagTableNames/Devices 等下拉数据源）。</summary>
    protected MainViewModel Main => _main;

    protected OperationListViewModelBase(MainViewModel main)
    {
        _main = main;
        ClickCmd = new RelayCommand<OperationItem?>(item => ClickItemAsync(item), item => !IsBusy && item != null);
    }

    /// <summary>操作列表（页面渲染为按钮网格）。</summary>
    public ObservableCollection<OperationItem> Operations { get; } = new();

    /// <summary>操作列表的分组顺序（用于排列）。</summary>
    public virtual List<string> GroupOrder => new();

    public string ResultText
    {
        get => _resultText;
        set => Set(ref _resultText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set { if (!Set(ref _isBusy, value)) return; ClickCmd.RaiseCanExecuteChanged(); }
    }

    public RelayCommand<OperationItem?> ClickCmd { get; }

    /// <summary>初始结果区占位文本，子类可覆盖。</summary>
    protected virtual string InitialResult => "点击上方操作按钮执行。需要参数的操作会弹出对话框。";

    protected void InitOperations() => ResultText = InitialResult;

    private async Task ClickItemAsync(OperationItem? item)
    {
        if (IsBusy || item == null) return;

        Dictionary<string, string?> fieldValues = new();
        string dialogTitle = item.Title;
        string dialogSubtitle = item.Description;

        // 需要弹窗的操作：打开 OperationDialog 收集参数
        if (item.NeedDialog && item.BuildFields != null)
        {
            var fields = item.BuildFields();
            if (fields.Count == 0)
            {
                // 字段列表为空，直接执行
            }
            else
            {
                var dialogVm = new OperationDialogViewModel
                {
                    Title = dialogTitle,
                    Subtitle = dialogSubtitle,
                };
                foreach (var f in fields) dialogVm.Fields.Add(f);

                var dialog = new Views.OperationDialog(dialogVm);
                dialog.Owner = System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>()
                    .FirstOrDefault(w => w.IsActive);
                _main.ShowDialogWithMask(dialog);

                // 用户取消（未返回 true）则中止
                if (dialog.DialogResult != true) return;

                fieldValues = dialogVm.Fields.ToDictionary(f => f.Key, f => (string?)f.Value);
            }
}

        // 构建请求
        var (tool, args, label) = item.BuildRequest(fieldValues);
        if (string.IsNullOrEmpty(tool)) return;

        IsBusy = true;
        try
        {
            var (text, isError) = await _main.RunAsync(tool, args, label);
            ResultText = isError ? "操作失败：" + text : text;
        }
        finally { IsBusy = false; }
    }

    /// <summary>辅助：空字符串→null（用于可选参数）。</summary>
    protected static string? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    /// <summary>辅助：创建文本字段。</summary>
    protected static DialogField Txt(string label, string key, string hint = "", bool required = false)
        => new() { Label = label, Key = key, Hint = hint, IsRequired = required };

    /// <summary>辅助：创建密码字段。</summary>
    protected static DialogField Pwd(string label, string key, string hint = "")
        => new() { Label = label, Key = key, Hint = hint, IsPassword = true, IsRequired = true };

    /// <summary>辅助：创建下拉字段。</summary>
    protected static DialogField Cbo(string label, string key, ObservableCollection<string> options, string hint = "")
        => new() { Label = label, Key = key, Hint = hint, Options = options };
}
