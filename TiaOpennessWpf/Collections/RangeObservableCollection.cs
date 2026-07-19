using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace TiaOpennessWpf.Collections;

/// <summary>
/// 支持 AddRange/Reset 批量替换的 ObservableCollection。
/// 标准 ObservableCollection 每次 Add/Clear 都触发一次 CollectionChanged 通知，
/// 大集合（如 5000 条硬件目录）批量加载会产生数千次通知，导致 WPF Binding 反复重排、卡顿。
/// 本类在批量操作结束时只触发一次 Reset 通知。
/// 注意：批量修改期间不要读取，UI 线程外修改仍需自行 Dispatcher 切换。
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    public RangeObservableCollection() { }
    public RangeObservableCollection(IEnumerable<T> collection) : base(collection) { }

    /// <summary>批量追加元素，只触发一次 Reset 通知。</summary>
    public void AddRange(IEnumerable<T> items)
    {
        CheckReentrancy();
        foreach (var item in items)
            Items.Add(item);
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>用新内容整体替换当前集合，只触发一次 Reset 通知。等价于 Clear()+逐个 Add() 的高效版。</summary>
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
            Items.Add(item);
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
