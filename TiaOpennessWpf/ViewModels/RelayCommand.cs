using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Input;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 轻量 ICommand 实现（支持同步/异步执行与 CanExecute）。
/// CanExecuteChanged 采用弱引用订阅，避免命令（常为长生命周期 VM 字段）持续强引用订阅方导致内存泄漏。
/// </summary>
public sealed class RelayCommand : ICommand
{
    private readonly Func<Task?>? _executeAsync;
    private readonly Action? _execute;
    private readonly Func<bool>? _canExecute;
    private bool _isRunning;
    private readonly List<WeakReference<EventHandler>> _canExecuteChanged = new();

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public RelayCommand(Func<Task?> executeAsync, Func<bool>? canExecute = null)
    {
        _executeAsync = executeAsync;
        _canExecute = canExecute;
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (_isRunning != value)
            {
                _isRunning = value;
                RaiseCanExecuteChangedEvent();
            }
        }
    }

    public event EventHandler? CanExecuteChanged
    {
        add { if (value is not null) lock (_canExecuteChanged) _canExecuteChanged.Add(new WeakReference<EventHandler>(value)); }
        remove { if (value is not null) lock (_canExecuteChanged) _canExecuteChanged.RemoveAll(w => !w.TryGetTarget(out var t) || ReferenceEquals(t, value)); }
    }

    public bool CanExecute(object? parameter)
        => !_isRunning && (_canExecute?.Invoke() ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
            return;

        if (_execute != null)
        {
            _execute();
            return;
        }

        if (_executeAsync != null)
        {
            IsRunning = true;
            try
            {
                await _executeAsync();
            }
            catch (Exception ex)
            {
                // 兜底：避免 async void 中未捕获异常冒泡导致进程崩溃。
                Trace.TraceError($"[RelayCommand] 命令执行异常: {ex}");
            }
            finally
            {
                IsRunning = false;
            }
        }
    }

    public void RaiseCanExecuteChanged() => RaiseCanExecuteChangedEvent();

    private void RaiseCanExecuteChangedEvent()
    {
        EventHandler[] handlers;
        lock (_canExecuteChanged)
        {
            handlers = _canExecuteChanged
                .Select(w => w.TryGetTarget(out var h) ? h : null)
                .Where(h => h is not null)
                .Select(h => h!)
                .ToArray();
            _canExecuteChanged.RemoveAll(w => !w.TryGetTarget(out _));
        }
        foreach (var h in handlers) h(this, EventArgs.Empty);
    }
}

/// <summary>
/// 带参数的轻量 ICommand 实现（用于导航等需要传递参数的场景）。
/// 支持同步与异步执行：异步重载（Func&lt;T?, Task&gt;）会启用 IsRunning 重入保护与异常兜底，
/// 避免异步 lambda（如 name =&gt; LoadTableAsync(name)）的异常冒泡导致进程崩溃。
/// CanExecuteChanged 采用弱引用订阅，避免内存泄漏。
/// </summary>
public sealed class RelayCommand<T> : ICommand
{
    private readonly Action<T?>? _execute;
    private readonly Func<T?, Task>? _executeAsync;
    private readonly Func<T?, bool>? _canExecute;
    private bool _isRunning;
    private readonly List<WeakReference<EventHandler>> _canExecuteChanged = new();

    public RelayCommand(Action<T?> execute, Func<T?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public RelayCommand(Func<T?, Task> executeAsync, Func<T?, bool>? canExecute = null)
    {
        _executeAsync = executeAsync;
        _canExecute = canExecute;
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (_isRunning != value)
            {
                _isRunning = value;
                RaiseCanExecuteChangedEvent();
            }
        }
    }

    public event EventHandler? CanExecuteChanged
    {
        add { if (value is not null) lock (_canExecuteChanged) _canExecuteChanged.Add(new WeakReference<EventHandler>(value)); }
        remove { if (value is not null) lock (_canExecuteChanged) _canExecuteChanged.RemoveAll(w => !w.TryGetTarget(out var t) || ReferenceEquals(t, value)); }
    }

    public bool CanExecute(object? parameter)
        => !_isRunning && (_canExecute?.Invoke((T?)parameter) ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
            return;

        if (_execute != null)
        {
            _execute((T?)parameter);
            return;
        }

        if (_executeAsync != null)
        {
            IsRunning = true;
            try
            {
                await _executeAsync((T?)parameter);
            }
            catch (Exception ex)
            {
                // 兜底：避免 async void 中未捕获异常冒泡导致进程崩溃。
                Trace.TraceError($"[RelayCommand<T>] 命令执行异常: {ex}");
            }
            finally
            {
                IsRunning = false;
            }
        }
    }

    public void RaiseCanExecuteChanged() => RaiseCanExecuteChangedEvent();

    private void RaiseCanExecuteChangedEvent()
    {
        EventHandler[] handlers;
        lock (_canExecuteChanged)
        {
            handlers = _canExecuteChanged
                .Select(w => w.TryGetTarget(out var h) ? h : null)
                .Where(h => h is not null)
                .Select(h => h!)
                .ToArray();
            _canExecuteChanged.RemoveAll(w => !w.TryGetTarget(out _));
        }
        foreach (var h in handlers) h(this, EventArgs.Empty);
    }
}
