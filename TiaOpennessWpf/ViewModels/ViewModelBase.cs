using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 极简 INotifyPropertyChanged 基类（与 PlcHmi.Framework.UI 的 BindableBase 风格一致）。
/// 实现 IDisposable：订阅了外部事件（如 MainViewModel.PropertyChanged）的子类
/// 应重写 <see cref="Dispose(bool)"/> 退订，避免长生命周期对象（MainViewModel）通过事件引用
/// 持续持有短生命周期子 VM（如对话框/页面 VM），造成累积内存泄漏。
/// </summary>
public abstract class ViewModelBase : INotifyPropertyChanged, IDisposable
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private bool _disposed;

    /// <summary>释放资源：子类重写以退订外部事件。务必遵循 dispose 模式。</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <param name="disposing">true 表示由 Dispose() 调用（可访问托管对象）；false 表示由终结器调用。</param>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;
        _disposed = true;
        // 基类无托管事件订阅；子类在此退订 _main.PropertyChanged 等。
    }
}
