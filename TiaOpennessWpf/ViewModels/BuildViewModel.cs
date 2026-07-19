namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 编译 / 保存 页面视图模型：编译软件或指定块、保存项目、关闭并断开。
/// </summary>
public sealed class BuildViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private string _compileTarget = string.Empty;
    private bool _isBusy;

    public BuildViewModel() : this(App.MainVm) { }

    public BuildViewModel(MainViewModel main)
    {
        _main = main;
        CompileCmd = new RelayCommand(CompileAsync, CanCompile);
        CompileProjectCmd = new RelayCommand(CompileProjectAsync);
        SaveCmd = new RelayCommand(SaveAsync);
        CloseCmd = new RelayCommand(CloseAsync);
    }

    /// <summary>编译目标：空或 "software" 编译整个软件；否则填块名称。</summary>
    public string CompileTarget { get => _compileTarget; set => Set(ref _compileTarget, value); }

    /// <summary>忙态：操作期间为 true，驱动弹窗内进度遮罩（BaseDialog 绑定 Child.DataContext.IsBusy）。
    /// 必须暴露此属性——否则 BaseDialog 的 Visibility 绑定因找不到属性而停留在默认值 Visible，导致“打开即转圈”。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (Set(ref _isBusy, value))
            {
                CompileCmd.RaiseCanExecuteChanged();
                CompileProjectCmd.RaiseCanExecuteChanged();
                SaveCmd.RaiseCanExecuteChanged();
                CloseCmd.RaiseCanExecuteChanged();
            }
        }
    }

    public RelayCommand CompileCmd { get; }
    public RelayCommand CompileProjectCmd { get; }
    public RelayCommand SaveCmd { get; }
    public RelayCommand CloseCmd { get; }

    private async Task CompileAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_compile",
                new() { ["target"] = (object?)CompileTarget ?? "" },
                string.IsNullOrWhiteSpace(CompileTarget) ? "编译整个软件" : "编译 " + CompileTarget, showBusy: false);
            if (!err) _main.Notify.Success(string.IsNullOrWhiteSpace(CompileTarget) ? "编译整个软件完成" : "编译完成：" + CompileTarget);
            else if (text != "MCP 服务未启动") _main.Notify.Warning("编译失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task CompileProjectAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_compile",
                new() { ["target"] = "project" }, "编译整个项目", showBusy: false);
            if (!err) _main.Notify.Success("编译整个项目完成");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("编译失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task SaveAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_save", new(), "保存项目", showBusy: false);
            if (!err) _main.Notify.Success("项目已保存");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("保存失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task CloseAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_close", new(), "关闭并断开", showBusy: false);
            if (!err) { _main.SetConnected(false, "已关闭项目并断开 TIA Portal 连接"); _main.Notify.Success("已关闭项目并断开 TIA Portal 连接"); }
            else if (text != "MCP 服务未启动") _main.Notify.Warning("关闭失败：" + text);
        }
        finally { IsBusy = false; }
    }

    // Fix #7: CanExecute - 仅当未忙且已连接且有选中的 PLC 时允许编译
    private bool CanCompile() => !IsBusy && _main.IsConnected && !string.IsNullOrWhiteSpace(CompileTarget);
}
