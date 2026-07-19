using System.Windows;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// Git 设置弹窗视图模型：配置远程仓库地址并持久化到 settings.json。
/// 保存时同步绑定到当前项目的 git 仓库（若已初始化）。
/// </summary>
public sealed class GitSettingsViewModel : ViewModelBase
{
    private string _remoteUrl = "";
    private string _hintText = "";
    private bool _canSave = true;

    // 关闭窗口的回调（由 VersionControlViewModel 设置）
    public Action? CloseAction { get; set; }

    // 保存成功后的回调（通知调用方刷新状态）
    public Action<string>? SavedAction { get; set; }

    // 初始化 Git 仓库的回调（由 VersionControlViewModel 设置；仅未初始化时可见）
    public Action? InitRepoAction { get; set; }

    private bool _isRepoInitialized;

    /// <summary>是否已初始化 Git 仓库（未初始化时弹窗显示「初始化」按钮）。</summary>
    public bool IsRepoInitialized
    {
        get => _isRepoInitialized;
        set
        {
            if (Set(ref _isRepoInitialized, value))
                OnPropertyChanged(nameof(CanInitRepo));
        }
    }

    /// <summary>「初始化 Git 仓库」按钮是否可见（未安装 git 或已初始化时隐藏）。</summary>
    public bool CanInitRepo => InitRepoAction != null && !IsRepoInitialized;

    public string RemoteUrl
    {
        get => _remoteUrl;
        set
        {
            if (Set(ref _remoteUrl, value))
                CanSave = !string.IsNullOrWhiteSpace(value);
        }
    }

    public string HintText { get => _hintText; set => Set(ref _hintText, value); }
    public bool CanSave { get => _canSave; set => Set(ref _canSave, value); }

    public RelayCommand SaveCmd { get; }
    public RelayCommand CloseCmd { get; }
    public RelayCommand InitRepoCmd { get; }

    public GitSettingsViewModel()
    {
        SaveCmd = new RelayCommand(Save);
        CloseCmd = new RelayCommand(() => CloseAction?.Invoke());
        InitRepoCmd = new RelayCommand(() => InitRepoAction?.Invoke());
        RemoteUrl = SettingsViewModel.Current.GitRemoteUrl;
    }

    private void Save()
    {
        var url = RemoteUrl?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(url))
        {
            HintText = "请输入远程仓库地址";
            return;
        }

        // 持久化到 settings.json
        SettingsViewModel.Current.GitRemoteUrl = url;

        HintText = "已保存到配置";
        SavedAction?.Invoke(url);
        CloseAction?.Invoke();
    }
}
