using Prism.Commands;
using Prism.Mvvm;

namespace PlcHmi.Framework.UI.ViewModels;

/// <summary>
/// 系统参数设置 ViewModel —— 框架级可复用组件。
///
/// 设计理念：
///   框架层不知道 NumericDebounceOptions/AlarmTrackerOptions/appsettings.json 等具体类型，
///   宿主通过两个委托注入：
///   - LoadCallback：返回当前系统设置快照（SystemSettingsSnapshot）
///   - SaveCallback：接收编辑后的快照，持久化到配置文件/运行时对象
///
/// 数据流：
///   View 加载 → LoadCallback() → 填充可编辑属性 → 用户修改 → Save 命令 → SaveCallback(新值)
/// </summary>
public sealed class SettingsViewModel : BindableBase
{
    private SystemSettingsSnapshot? _original;  // 用于 Reset 对比

    /// <summary>加载当前设置的委托（宿主注入）。</summary>
    public Func<SystemSettingsSnapshot>? LoadCallback { get; set; }

    /// <summary>保存设置的委托（宿主注入）。返回 null=成功，非空=错误消息。</summary>
    public Func<SystemSettingsSnapshot, string?>? SaveCallback { get; set; }

    // ===== 数值去抖 =====
    private string _relativeEpsilon = "0.00001";
    public string RelativeEpsilon { get => _relativeEpsilon; set => SetProperty(ref _relativeEpsilon, value); }

    private string _absoluteEpsilon = "0.000001";
    public string AbsoluteEpsilon { get => _absoluteEpsilon; set => SetProperty(ref _absoluteEpsilon, value); }

    // ===== 报警系统 =====
    private int _alarmHistoryRetentionDays = 30;
    public int AlarmHistoryRetentionDays { get => _alarmHistoryRetentionDays; set => SetProperty(ref _alarmHistoryRetentionDays, value); }

    private int _alarmMaxActiveDisplay = 1000;
    public int AlarmMaxActiveDisplay { get => _alarmMaxActiveDisplay; set => SetProperty(ref _alarmMaxActiveDisplay, value); }

    // ===== 日志 =====
    private int _logRetentionDays = 14;
    public int LogRetentionDays { get => _logRetentionDays; set => SetProperty(ref _logRetentionDays, value); }

    // ===== UI =====
    private int _uiRefreshIntervalMs = 1000;
    public int UiRefreshIntervalMs { get => _uiRefreshIntervalMs; set => SetProperty(ref _uiRefreshIntervalMs, value); }

    // ===== 状态反馈 =====
    private string _statusMessage = string.Empty;
    public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }

    private bool _hasError;
    public bool HasError { get => _hasError; set => SetProperty(ref _hasError, value); }

    public DelegateCommand SaveCommand { get; }
    public DelegateCommand ResetCommand { get; }

    public SettingsViewModel()
    {
        SaveCommand = new DelegateCommand(ExecuteSave, CanExecuteSave);
        ResetCommand = new DelegateCommand(ExecuteReset);
    }

    /// <summary>加载当前设置（宿主的 LoadCallback 填充 UI）。</summary>
    public void Load()
    {
        var snapshot = LoadCallback?.Invoke();
        if (snapshot is null) return;
        ApplySnapshot(snapshot);
        _original = snapshot;
    }

    private void ApplySnapshot(SystemSettingsSnapshot s)
    {
        RelativeEpsilon = s.RelativeEpsilon.ToString("G");
        AbsoluteEpsilon = s.AbsoluteEpsilon.ToString("G");
        AlarmHistoryRetentionDays = s.AlarmHistoryRetentionDays;
        AlarmMaxActiveDisplay = s.AlarmMaxActiveDisplay;
        LogRetentionDays = s.LogRetentionDays;
        UiRefreshIntervalMs = s.UiRefreshIntervalMs;
        StatusMessage = string.Empty;
        HasError = false;
    }

    private bool CanExecuteSave() => SaveCallback is not null;

    private void ExecuteSave()
    {
        if (SaveCallback is null) return;

        // 验证输入
        if (!double.TryParse(RelativeEpsilon, out var relEps) || relEps < 0)
        {
            ShowError("相对阈值必须是非负数字");
            return;
        }
        if (!double.TryParse(AbsoluteEpsilon, out var absEps) || absEps < 0)
        {
            ShowError("绝对阈值必须是非负数字");
            return;
        }
        if (AlarmHistoryRetentionDays < 0)
        {
            ShowError("报警历史保留天数不能为负");
            return;
        }
        if (AlarmMaxActiveDisplay < 10)
        {
            ShowError("最大显示报警数至少为 10");
            return;
        }
        if (LogRetentionDays < 1)
        {
            ShowError("日志保留天数至少为 1");
            return;
        }
        if (UiRefreshIntervalMs < 100 || UiRefreshIntervalMs > 60000)
        {
            ShowError("UI 刷新周期范围为 100-60000ms");
            return;
        }

        var snapshot = new SystemSettingsSnapshot
        {
            RelativeEpsilon = relEps,
            AbsoluteEpsilon = absEps,
            AlarmHistoryRetentionDays = AlarmHistoryRetentionDays,
            AlarmMaxActiveDisplay = AlarmMaxActiveDisplay,
            LogRetentionDays = LogRetentionDays,
            UiRefreshIntervalMs = UiRefreshIntervalMs,
        };

        var error = SaveCallback(snapshot);
        if (error is null)
        {
            _original = snapshot;
            StatusMessage = "设置已保存。部分参数重启后生效。";
            HasError = false;
        }
        else
        {
            ShowError(error);
        }
    }

    private void ExecuteReset()
    {
        if (_original is not null)
            ApplySnapshot(_original);
    }

    private void ShowError(string msg)
    {
        StatusMessage = msg;
        HasError = true;
    }
}
