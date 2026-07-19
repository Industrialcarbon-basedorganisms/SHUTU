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
        _timer.Tick += (_, _) => RefreshServerLog();
        RefreshServerLog();
    }

    /// <summary>页面加载时启动轮询（BaseDialog 打开 / 导航进入时由 View 调用）。</summary>
    public void Start()
    {
        if (!_timer.IsEnabled)
        {
            _timer.Start();
            RefreshServerLog();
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

    public void RefreshServerLog()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Server", "TiaOpennessMcp.log");
            if (File.Exists(path))
            {
                var lines = File.ReadAllLines(path);
                // 最新在前：取末尾 400 行后反转，使最新日志显示在顶部
                var tail = lines.Skip(Math.Max(0, lines.Length - 400)).Reverse();
                ServerLog = string.Join("\n", tail);
            }
            else
            {
                ServerLog = "（服务器日志文件尚未生成）";
            }
        }
        catch (Exception ex)
        {
            ServerLog = "! 读取服务器日志失败: " + ex.Message;
        }
    }
}
