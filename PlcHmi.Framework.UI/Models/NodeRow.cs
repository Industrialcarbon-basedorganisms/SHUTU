namespace PlcHmi.Framework.UI.Models;

/// <summary>
/// 设备节点的一行显示内容，最多 <see cref="MaxCells"/> 个单元格。
/// 由 ProcessNodeItem.Rows 列表持有，XAML 外层 ItemsControl 逐行渲染。
/// </summary>
public sealed class NodeRow
{
    /// <summary>每行最大单元格数。</summary>
    public const int MaxCells = 4;

    /// <summary>内部可变列表（同程序集内通过 AddCell/ReplaceCell 操作，禁止外部直接修改）。</summary>
    private readonly List<NodeMetric> _cells = new(MaxCells);

    /// <summary>
    /// 本行的单元格只读视图（每格一个 NodeMetric）。最多 <see cref="MaxCells"/> 个。
    /// 外部代码应仅读取本属性；如需增删单元格请使用 <see cref="AddCell"/> / <see cref="ReplaceCell"/>。
    /// </summary>
    public IReadOnlyList<NodeMetric> Cells => _cells;

    /// <summary>第一格。无内容时返回 null。</summary>
    public NodeMetric? Cell0 => _cells.Count > 0 ? _cells[0] : null;

    /// <summary>第二格。无内容时返回 null。</summary>
    public NodeMetric? Cell1 => _cells.Count > 1 ? _cells[1] : null;

    /// <summary>第三格。无内容时返回 null。</summary>
    public NodeMetric? Cell2 => _cells.Count > 2 ? _cells[2] : null;

    /// <summary>第四格（CompactLed 阀门紧凑模式用）。无内容时返回 null。</summary>
    public NodeMetric? Cell3 => _cells.Count > 3 ? _cells[3] : null;

    /// <summary>本行单元格数（0-<see cref="MaxCells"/>），供 XAML 决定列数。</summary>
    public int CellCount => _cells.Count;

    /// <summary>构造一个空行。</summary>
    public NodeRow() { }

    /// <summary>构造一行，依次填入给定单元格（自动忽略 null，超出上限截断）。</summary>
    public NodeRow(params NodeMetric?[] cells)
    {
        foreach (var c in cells)
        {
            if (c is null) continue;
            if (_cells.Count >= MaxCells) break;
            _cells.Add(c);
        }
    }

    /// <summary>
    /// 添加一个单元格。已满 <see cref="MaxCells"/> 时忽略。
    /// </summary>
    /// <param name="metric">要添加的单元格，不能为 null。</param>
    public void AddCell(NodeMetric metric)
    {
        ArgumentNullException.ThrowIfNull(metric);
        if (_cells.Count >= MaxCells) return;
        _cells.Add(metric);
    }

    /// <summary>
    /// 替换指定位置的单元格。索引越界时抛出 <see cref="ArgumentOutOfRangeException"/>。
    /// 旧单元格会自动被 Dispose（释放文本源订阅等资源），调用方无需手动处理。
    /// </summary>
    /// <param name="index">要替换的位置（0 到 <see cref="CellCount"/>-1）。</param>
    /// <param name="metric">新单元格，不能为 null。</param>
    public void ReplaceCell(int index, NodeMetric metric)
    {
        ArgumentNullException.ThrowIfNull(metric);
        if ((uint)index >= (uint)_cells.Count)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"索引 {index} 越界（当前 {_cells.Count} 格）。");
        // 容器负责清理旧单元格资源，避免调用方遗忘 Dispose 导致泄漏
        _cells[index].Dispose();
        _cells[index] = metric;
    }

    /// <summary>
    /// 移除指定位置的单元格。被移除的单元格会自动 Dispose。
    /// 索引越界时抛出 <see cref="ArgumentOutOfRangeException"/>。
    /// </summary>
    /// <param name="index">要移除的位置（0 到 <see cref="CellCount"/>-1）。</param>
    public void RemoveCellAt(int index)
    {
        if ((uint)index >= (uint)_cells.Count)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"索引 {index} 越界（当前 {_cells.Count} 格）。");
        _cells[index].Dispose();
        _cells.RemoveAt(index);
    }

    /// <summary>
    /// 清空所有单元格。每个单元格会自动 Dispose。
    /// </summary>
    public void Clear()
    {
        foreach (var cell in _cells)
            cell.Dispose();
        _cells.Clear();
    }
}
