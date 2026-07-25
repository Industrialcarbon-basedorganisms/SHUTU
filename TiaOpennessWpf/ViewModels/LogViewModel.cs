using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 运行日志 页面视图模型：展示操作日志（来自 MainViewModel）并轮询服务器日志文件。
/// </summary>
public sealed class LogViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private string _serverLog = string.Empty;
    private readonly DispatcherTimer _timer;

    public LogViewModel() : this(App.MainVm) { }

    public LogViewModel(MainViewModel main)
    {
        _main = main;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += async (_, _) => await RefreshServerLogAsync();
        _ = RefreshServerLogAsync();
    }

    /// <summary>页面加载时启动轮询（BaseDialog 打开 / 导航进入时由 View 调用）。</summary>
    public void Start()
    {
        if (!_timer.IsEnabled)
        {
            _timer.Start();
            _ = RefreshServerLogAsync();
        }
    }

    /// <summary>页面卸载（对话框关闭 / 导航离开）时停止轮询，避免 DispatcherTimer 泄漏累积。</summary>
    public void Stop()
    {
        _timer.Stop();
    }

    public ObservableCollection<string> OperationLog => _main.Log;

    public string ServerLog
    {
        get => _serverLog;
        set => Set(ref _serverLog, value);
    }

    /// <summary>在后台线程读取日志文件，仅最终赋值在 UI 线程执行，避免文件 I/O 阻塞界面。</summary>
    private async Task RefreshServerLogAsync()
    {
        try
        {
            var text = await Task.Run(() =>
            {
                // MCP 服务器日志写到 %LOCALAPPDATA%\TiaOpennessMcp\TiaOpennessMcp.log，
                // 避免部署到 Program Files 时普通用户无写权限。此处必须与服务器端保持一致。
                var path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TiaOpennessMcp", "TiaOpennessMcp.log");
                if (!File.Exists(path))
                    return "（服务器日志文件尚未生成）";

                // 使用 FileShare.ReadWrite 允许与服务器的 StreamWriter 共存，避免 IOException。
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs, System.Text.Encoding.UTF8);
                var allText = reader.ReadToEnd();
                var lines = allText.Split('\n');
                // 最新在前：取末尾 400 行后反转
                var tail = lines.Skip(Math.Max(0, lines.Length - 400)).Reverse();
                return string.Join("\n", tail);
            });
            ServerLog = text;
        }
        catch (Exception ex)
        {
            ServerLog = "! 读取服务器日志失败: " + ex.Message;
        }
    }
}
