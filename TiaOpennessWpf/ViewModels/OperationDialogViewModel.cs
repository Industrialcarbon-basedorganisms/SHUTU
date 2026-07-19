using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 弹窗中的一个动态字段定义。页面 ViewModel 按操作需要构建字段列表，
/// OperationDialog 用 ItemsControl 动态渲染。
/// </summary>
public sealed class DialogField : INotifyPropertyChanged
{
    private string _value = string.Empty;

    /// <summary>字段标签文本。</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>字段键名（对应 MCP 工具参数名）。</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>提示文本（显示在输入框下方）。</summary>
    public string Hint { get; init; } = string.Empty;

    /// <summary>是否为密码字段（渲染为 PasswordBox）。</summary>
    public bool IsPassword { get; init; }

    /// <summary>是否必填（留空时弹窗阻止执行）。</summary>
    public bool IsRequired { get; init; }

    /// <summary>可选的下拉选项；非空时渲染为 ComboBox。</summary>
    public ObservableCollection<string>? Options { get; init; }

    /// <summary>当前值（双向绑定）。</summary>
    public string Value
    {
        get => _value;
        set { if (_value != value) { _value = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? n = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>
/// 通用操作弹窗的视图模型：持有标题、字段列表、执行回调。
/// OperationDialog 窗口以此为 DataContext。
/// </summary>
public sealed class OperationDialogViewModel : INotifyPropertyChanged
{
    private bool _isBusy;
    private string _errorText = string.Empty;

    /// <summary>弹窗标题。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>弹窗副标题/说明。</summary>
    public string Subtitle { get; init; } = string.Empty;

    /// <summary>动态字段列表。</summary>
    public ObservableCollection<DialogField> Fields { get; } = new();

    /// <summary>执行回调：接收字段字典(键→值)，返回(结果文本, 是否出错)。</summary>
    public Func<Dictionary<string, string?>, Task<(string text, bool isError)>>? ExecuteAsync { get; init; }

    /// <summary>执行成功后是否自动关闭弹窗。</summary>
    public bool AutoCloseOnSuccess { get; init; } = true;

    public bool IsBusy
    {
        get => _isBusy;
        set { if (_isBusy != value) { _isBusy = value; OnPropertyChanged(); } }
    }

    public string ErrorText
    {
        get => _errorText;
        set { if (_errorText != value) { _errorText = value; OnPropertyChanged(); } }
    }

    /// <summary>执行按钮被点击时由窗口 code-behind 调用。</summary>
    public async Task Execute(Window owner)
    {
        // 校验必填
        foreach (var f in Fields)
        {
            if (f.IsRequired && string.IsNullOrWhiteSpace(f.Value))
            {
                ErrorText = "请填写：" + f.Label;
                return;
            }
        }
        if (ExecuteAsync == null) return;

        IsBusy = true;
        ErrorText = string.Empty;
        try
        {
            var dict = Fields.ToDictionary(f => f.Key, f => (string?)f.Value);
            var (text, isError) = await ExecuteAsync(dict);
            if (isError)
            {
                ErrorText = text;
            }
            else
            {
                // 成功：关闭弹窗，结果由调用页处理
                owner.DialogResult = true;
                owner.Close();
            }
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? n = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}
