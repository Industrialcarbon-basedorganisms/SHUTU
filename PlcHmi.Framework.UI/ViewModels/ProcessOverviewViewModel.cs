using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Prism.Commands;
using Prism.Mvvm;
using PlcHmi.Framework.UI.Models;
using PlcHmi.Framework.UI.Services;

namespace PlcHmi.Framework.UI.ViewModels;

/// <summary>
/// 工艺流程总览 ViewModel —— 框架级可复用组件。
/// 支持编辑模式：拖拽设备、添加管道、拖拽管道端点、编辑设备名、设置背景色。
/// </summary>
public sealed class ProcessOverviewViewModel : BindableBase
{
    public Func<IReadOnlyList<ProcessNodeItem>>? NodeSource { get; set; }
    public Func<IReadOnlyList<ProcessPipeItem>>? PipeSource { get; set; }
    public Action<string>? DeviceNavigateCallback { get; set; }

    /// <summary>
    /// 布局保存后回调（服务器用：保存后广播给客户端）。
    /// 参数：布局 JSON 字符串。
    /// </summary>
    public Action<string>? LayoutSavedCallback { get; set; }

    /// <summary>
    /// 已知设备类型节点工厂回调（可选）。
    /// 当用户在编辑模式下"添加设备"选了罐/离心机/混合机/水箱时调用，
    /// 宿主按 nodeType 调用 ProcessNodeBuilder.FillRows 构建带 PLC 绑定的标准行布局。
    /// 参数：deviceKey、displayName、nodeType（Source/Centrifuge/MixTank/WaterTank）。
    /// 返回 null 则由框架构造空行布局节点（变量显示"—"）。
    /// </summary>
    public Func<string, string, string, ProcessNodeItem?>? NodeFactory { get; set; }

    /// <summary>
    /// 阀门节点工厂回调（可选）。
    /// 当用户添加阀门节点时调用，宿主用 hostKey+instance 从 VariableStore 查阀门变量并构建带绑定的节点。
    /// 参数：deviceKey（节点键，如 Custom3）、displayName、hostKey（阀门所属设备，如 TankA）、
    /// instance（阀门实例名，如 6#阀）、hasFeedback（true=带反馈阀门/CheckValve，false=无反馈/HubValve）。
    /// 返回 null 则创建空阀门节点（变量显示"—"）。
    /// </summary>
    public Func<string, string, string, string, bool, ProcessNodeItem?>? ValveNodeFactory { get; set; }

    /// <summary>
    /// 获取设备可用变量列表的回调。
    /// 参数：deviceKey, nodeType；返回：(varName, label, unit, liveVariable) 列表。
    /// 用于双击节点编辑时的指标勾选面板 + 重建 Metrics。
    /// nodeType 用于按设备类型过滤候选变量（罐/离心机/混合机等各自不同的候选集）。
    /// </summary>
    public Func<string, string, List<(string varName, string label, string unit, PlcHmi.Framework.Runtime.LiveVariable? lv)>>? AvailableMetricsProvider { get; set; }

    public ObservableCollection<ProcessNodeItem> Nodes { get; } = new();
    public ObservableCollection<ProcessPipeItem> Pipes { get; } = new();

    /// <summary>编辑模式下 Ctrl+点击多选的节点集合。用于批量对齐操作。</summary>
    public List<ProcessNodeItem> SelectedNodes { get; } = new();

    // ===== 撤销历史栈 =====
    private readonly Stack<string> _undoStack = new();
    private const int MaxUndoDepth = 30;

    /// <summary>保存当前布局快照到撤销栈（在破坏性操作前调用）。</summary>
    public void PushUndoSnapshot()
    {
        var json = JsonSerializer.Serialize(new
        {
            nodes = Nodes.Select(n => new
            {
                key = n.DeviceKey, x = n.CanvasX, y = n.CanvasY,
                w = n.Width, h = n.Height, name = n.DisplayName,
                color = n.CategoryColor, nodeType = n.NodeType
            }),
            pipes = Pipes.Select(p => new
            {
                fromKey = p.FromKey, toKey = p.ToKey,
                startX = p.StartX, startY = p.StartY,
                endX = p.EndX, endY = p.EndY,
                label = p.Label, material = p.Material.ToString(), isDashed = p.IsDashed
            })
        });
        _undoStack.Push(json);
        if (_undoStack.Count > MaxUndoDepth)
        {
            var temp = _undoStack.ToArray();
            _undoStack.Clear();
            foreach (var item in temp.Take(MaxUndoDepth).Reverse())
                _undoStack.Push(item);
        }
    }

    /// <summary>撤销：回退到上一个快照。返回 true 表示成功。</summary>
    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;
        var json = _undoStack.Pop();
        using var doc = JsonDocument.Parse(json);

        // 恢复节点坐标/尺寸
        var nodesArr = doc.RootElement.GetProperty("nodes");
        var nodeMap = nodesArr.EnumerateArray().ToDictionary(n => n.GetProperty("key").GetString()!, n => n);
        foreach (var node in Nodes)
        {
            if (nodeMap.TryGetValue(node.DeviceKey, out var info))
            {
                node.CanvasX = info.GetProperty("x").GetDouble();
                node.CanvasY = info.GetProperty("y").GetDouble();
                if (info.TryGetProperty("w", out var w)) node.Width = w.GetDouble();
                if (info.TryGetProperty("h", out var h)) node.Height = h.GetDouble();
            }
        }

        // 恢复管道
        var pipesArr = doc.RootElement.GetProperty("pipes");
        var pipeList = pipesArr.EnumerateArray().ToList();
        while (Pipes.Count > pipeList.Count)
            Pipes.RemoveAt(Pipes.Count - 1);
        for (int i = 0; i < pipeList.Count; i++)
        {
            var pd = pipeList[i];
            if (i < Pipes.Count)
            {
                Pipes[i].StartX = pd.GetProperty("startX").GetDouble();
                Pipes[i].StartY = pd.GetProperty("startY").GetDouble();
                Pipes[i].EndX = pd.GetProperty("endX").GetDouble();
                Pipes[i].EndY = pd.GetProperty("endY").GetDouble();
                Pipes[i].IsDashed = pd.GetProperty("isDashed").GetBoolean();
            }
        }

        SaveLayout();
        return true;
    }

    /// <summary>是否有可撤销的操作。</summary>
    public bool CanUndo => _undoStack.Count > 0;

    public DelegateCommand ToggleEditModeCommand { get; }
    public DelegateCommand ResetLayoutCommand { get; }
    public DelegateCommand ClearCanvasCommand { get; }
    public DelegateCommand AddPipeCommand { get; }
    public DelegateCommand AddNodeCommand { get; }
    public DelegateCommand<string> ExportLayoutCommand { get; }
    public DelegateCommand<string> ImportLayoutCommand { get; }

    private bool _isEditMode;
    public bool IsEditMode
    {
        get => _isEditMode;
        set => SetProperty(ref _isEditMode, value);
    }

    /// <summary>
    /// 是否允许编辑（客户端只读 = false，服务器可编辑 = true）。
    /// 绑定到编辑按钮的 Visibility，客户端不显示编辑入口。
    /// </summary>
    private bool _canEdit = true;
    public bool CanEdit
    {
        get => _canEdit;
        set => SetProperty(ref _canEdit, value);
    }

    private bool _isSnapEnabled = true;
    /// <summary>拖拽时是否启用智能吸附（磁铁）。工具栏开关控制。</summary>
    public bool IsSnapEnabled
    {
        get => _isSnapEnabled;
        set => SetProperty(ref _isSnapEnabled, value);
    }

    /// <summary>是否处于"添加管道"模式（编辑模式下子模式）。</summary>
    private bool _isAddingPipe;
    public bool IsAddingPipe
    {
        get => _isAddingPipe;
        set => SetProperty(ref _isAddingPipe, value);
    }

    /// <summary>添加管道提示文字。</summary>
    private string _addPipeHint = "";
    public string AddPipeHint
    {
        get => _addPipeHint;
        set => SetProperty(ref _addPipeHint, value);
    }

    /// <summary>添加管道时的临时起点 X。</summary>
    public double PendingPipeStartX { get; set; }
    public double PendingPipeStartY { get; set; }
    public bool HasPendingPipeStart { get; set; }

    /// <summary>添加管道时累积的拐点列表（中间点击的点）。</summary>
    internal readonly List<(double x, double y)> _pendingPipeWaypoints = new();

    /// <summary>画布背景色。</summary>
    private string _canvasBackground = "#F3F3F3";
    public string CanvasBackground
    {
        get => _canvasBackground;
        set { SetProperty(ref _canvasBackground, value); RaisePropertyChanged(nameof(CanvasBackgroundBrush)); }
    }

    public System.Windows.Media.Brush CanvasBackgroundBrush
    {
        get
        {
            try
            {
                var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(CanvasBackground);
                return new System.Windows.Media.SolidColorBrush(color);
            }
            catch { return System.Windows.Media.Brushes.LightGray; }
        }
    }

    // 预设背景色选项
    public static string[] BackgroundColorOptions { get; } = {
        "#F3F3F3", "#FFFFFF", "#1E1E1E", "#2D2D30", "#E8F4FD", "#FFF8E1", "#F1F8E9", "#FCE4EC"
    };

    public ProcessOverviewViewModel()
    {
        // 不再使用 CanExecute 过滤 — 禁用的 Button 不接收鼠标事件，会导致拖拽失败。
        // 编辑模式的导航屏蔽在 OnNodeClick 内部判断。
        ToggleEditModeCommand = new DelegateCommand(() => IsEditMode = !IsEditMode);
        ResetLayoutCommand = new DelegateCommand(ResetLayout);
        ClearCanvasCommand = new DelegateCommand(ClearCanvas);
        AddPipeCommand = new DelegateCommand(ToggleAddPipeMode);
        AddNodeCommand = new DelegateCommand(AddNode);
        ExportLayoutCommand = new DelegateCommand<string>(path => ExportLayout(path));
        ImportLayoutCommand = new DelegateCommand<string>(path => ImportLayout(path));
    }

    /// <summary>将操作封送到 UI 线程执行。ObservableCollection 只能在创建它的线程（UI 线程）上修改，
    /// 导入布局等场景可能在后台线程调用 Reload，故统一在此封送，避免跨线程修改集合抛异常。</summary>
    private static void RunOnUiThread(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.Invoke(action);
    }

    /// <summary>重新加载节点/管道并应用已保存布局。集合操作统一封送到 UI 线程，
    /// 允许从后台线程（如导入布局）安全调用。</summary>
    public void Reload()
    {
        RunOnUiThread(() =>
        {
            // 释放旧节点的 LiveVariable 订阅，避免泄漏
            foreach (var n in Nodes)
                n.Dispose();

            Nodes.Clear();
            Pipes.Clear();

            if (NodeSource is not null)
                foreach (var node in NodeSource())
                    Nodes.Add(node);
            if (PipeSource is not null)
                foreach (var pipe in PipeSource())
                    Pipes.Add(pipe);

            LoadLayout();
            RefreshPipeFlow();
        });
    }

    /// <summary>刷新所有管道的流动状态（由 PLC 变量驱动）。</summary>
    public void RefreshPipeFlow()
    {
        foreach (var pipe in Pipes)
            pipe.RefreshFlowing();
    }

    /// <summary>切换"添加管道"模式。</summary>
    public void ToggleAddPipeMode()
    {
        if (!IsEditMode)
            IsEditMode = true;

        if (IsAddingPipe)
        {
            // 取消添加管道
            IsAddingPipe = false;
            HasPendingPipeStart = false;
            _pendingPipeWaypoints.Clear();
            AddPipeHint = "";
        }
        else
        {
            IsAddingPipe = true;
            HasPendingPipeStart = false;
            _pendingPipeWaypoints.Clear();
            AddPipeHint = "点击画布选择管道起点（按 Esc 取消）";
        }
    }

    /// <summary>
    /// 处理画布点击（添加管道模式）。
    /// 第一次点击 = 起点，第二次点击 = 终点，自动计算90°正交路径。
    /// 返回 true 表示事件已处理。
    /// </summary>
    public bool HandleCanvasClick(double x, double y)
    {
        if (!IsAddingPipe) return false;

        if (!HasPendingPipeStart)
        {
            PendingPipeStartX = x;
            PendingPipeStartY = y;
            HasPendingPipeStart = true;
            AddPipeHint = "点击画布选择管道终点（自动90°布线，Esc 取消）";
            return true;
        }
        else
        {
            // 第二击 = 终点，自动计算正交路径
            var pipe = new ProcessPipeItem(null, PendingPipeStartX, PendingPipeStartY,
                null, x, y, "新管道", PipeMaterial.Liquid);
            ApplyOrthoRouting(pipe);
            Pipes.Add(pipe);

            IsAddingPipe = false;
            HasPendingPipeStart = false;
            AddPipeHint = "";
            SaveLayout();
            return true;
        }
    }

    /// <summary>
    /// 自动正交布线：根据起终点位置计算90°路径。
    /// 同轴（水平/垂直）→ 直线；
    /// 有偏移 → L弯（1个拐点）。
    /// </summary>
    public static void ApplyOrthoRouting(ProcessPipeItem pipe)
    {
        double sx = pipe.StartX, sy = pipe.StartY;
        double ex = pipe.EndX, ey = pipe.EndY;
        double dx = ex - sx, dy = ey - sy;

        if (Math.Abs(dx) < 1 || Math.Abs(dy) < 1)
            return; // 已对齐，直线

        if (Math.Abs(dx) >= Math.Abs(dy))
            pipe.Waypoints.Add(new PipeWaypoint(ex, sy));
        else
            pipe.Waypoints.Add(new PipeWaypoint(sx, ey));
    }

    /// <summary>
    /// 重新正交布线：清空现有拐点，根据当前起终点重新计算90°路径。
    /// </summary>
    public static void ReRouteOrthogonal(ProcessPipeItem pipe)
    {
        pipe.Waypoints.Clear();
        ApplyOrthoRouting(pipe);
    }

    /// <summary>
    /// 龙门弯自动调整：当拐点恰好 2 个时，拖动端点后自动更新拐点位置，保持龙门形状。
    /// 水平龙门：WP1(StartX, gantryY) → WP2(EndX, gantryY)
    /// 垂直龙门：WP1(gantryX, StartY) → WP2(gantryX, EndY)
    /// gantryY/gantryX 取自现有拐点的共享坐标，保持高度不变。
    /// </summary>
    public static void ReRouteGantry(ProcessPipeItem pipe)
    {
        if (pipe.Waypoints.Count != 2) return;
        var wp1 = pipe.Waypoints[0];
        var wp2 = pipe.Waypoints[1];

        if (Math.Abs(wp1.Y - wp2.Y) < 1)
        {
            // 水平龙门：两端点 X 变化时，拐点跟随
            wp1.X = pipe.StartX;
            wp2.X = pipe.EndX;
        }
        else if (Math.Abs(wp1.X - wp2.X) < 1)
        {
            // 垂直龙门：两端点 Y 变化时，拐点跟随
            wp1.Y = pipe.StartY;
            wp2.Y = pipe.EndY;
        }
    }

    /// <summary>删除指定管道。</summary>
    public void RemovePipe(ProcessPipeItem pipe)
    {
        PushUndoSnapshot();
        Pipes.Remove(pipe);
        SaveLayout();
    }

    /// <summary>删除节点及其关联管道。</summary>
    public void RemoveNode(ProcessNodeItem node)
    {
        PushUndoSnapshot();
        // 移除关联管道
        for (int i = Pipes.Count - 1; i >= 0; i--)
        {
            if (Pipes[i].FromKey == node.DeviceKey || Pipes[i].ToKey == node.DeviceKey)
                Pipes.RemoveAt(i);
        }
        SelectedNodes.Remove(node);
        node.Dispose();
        Nodes.Remove(node);
        SaveLayout();
    }

    /// <summary>
    /// 添加新设备节点到 Canvas 中心。
    /// 弹出 NodeEditDialog 让用户输入名称、选择颜色。
    /// deviceKey 自动生成 CustomN（N 为自增序号），避免与预定义设备冲突。
    /// </summary>
    public void AddNode()
    {
        if (!IsEditMode)
            IsEditMode = true;

        // 生成唯一 deviceKey
        int seq = 1;
        var existingKeys = Nodes.Select(n => n.DeviceKey).ToHashSet();
        while (existingKeys.Contains($"Custom{seq}")) seq++;

        var deviceKey = $"Custom{seq}";
        var defaultName = $"自定义设备{seq}";

        // 弹出编辑对话框让用户选择设备类型（罐/离心机/混合机/水箱/阀门）
        // placeholder 默认类型用 Source（罐），对话框内可改
        var placeholder = new ProcessNodeItem(deviceKey, defaultName, "Source", 500, 350);
        var result = Views.NodeEditDialog.Show(placeholder,
            AvailableMetricsProvider?.Invoke(deviceKey, "Source") ?? new(), new());
        if (result is null) return;   // 用户取消

        var displayName = string.IsNullOrWhiteSpace(result.DisplayName) ? defaultName : result.DisplayName;
        var nodeType = result.NodeType;
        var isValve = nodeType is "CheckValve" or "HubValve";

        ProcessNodeItem? node = null;
        if (isValve && ValveNodeFactory is not null && result.ValveHost is not null && result.ValveInstance is not null)
        {
            // 阀门：交给宿主用 hostKey+instance 查变量构建
            node = ValveNodeFactory(deviceKey, displayName,
                result.ValveHost, result.ValveInstance,
                nodeType == "CheckValve");
        }
        else if (!isValve && NodeFactory is not null)
        {
            // 罐/离心机/混合机/水箱：交给宿主按 nodeType 用 FillRows 构建标准行布局
            node = NodeFactory(deviceKey, displayName, nodeType);
        }

        // Fallback：宿主未注入工厂或返回 null 时，构造空行布局节点（变量显示"—"）
        node ??= new ProcessNodeItem(deviceKey, displayName, nodeType, 500, 350);

        // 应用对话框选择的颜色（未选则用类型默认色）
        node.CategoryColor = !string.IsNullOrEmpty(result.CategoryColor)
            ? result.CategoryColor
            : ProcessNodeItem.GetColorByType(nodeType);

        // 放到 Canvas 中心
        node.CanvasX = 500;
        node.CanvasY = 350;

        Nodes.Add(node);
        SaveLayout();
    }

    public void ShiftPipesForNode(string deviceKey, double dx, double dy)
    {
        foreach (var pipe in Pipes)
        {
            if (pipe.FromKey == deviceKey)
            {
                pipe.StartX += dx;
                pipe.StartY += dy;
            }
            if (pipe.ToKey == deviceKey)
            {
                pipe.EndX += dx;
                pipe.EndY += dy;
            }
        }
    }

    /// <summary>
    /// 缩放节点后重新对齐关联管道端点：把端点吸附到节点四边中点中离原端点最近的那个。
    /// 在 ResizeHandle_MouseLeftButtonUp（缩放结束）时调用，避免改尺寸后管道端点漂离节点边缘。
    /// </summary>
    public void ResnapPipesForNode(ProcessNodeItem node)
    {
        var (nx, ny, nw, nh) = (node.CanvasX, node.CanvasY, node.Width, node.Height);
        foreach (var pipe in Pipes)
        {
            if (pipe.FromKey == node.DeviceKey)
                (pipe.StartX, pipe.StartY) = NearestEdgeMid(pipe.StartX, pipe.StartY, nx, ny, nw, nh);
            if (pipe.ToKey == node.DeviceKey)
                (pipe.EndX, pipe.EndY) = NearestEdgeMid(pipe.EndX, pipe.EndY, nx, ny, nw, nh);
        }
    }

    /// <summary>计算点 (x,y) 到节点四边中点中最近的一个，返回该中点坐标。</summary>
    private static (double x, double y) NearestEdgeMid(double x, double y,
        double nx, double ny, double nw, double nh)
    {
        var mids = new (double mx, double my)[]
        {
            (nx + nw / 2, ny),       // 上
            (nx + nw, ny + nh / 2),  // 右
            (nx + nw / 2, ny + nh),  // 下
            (nx, ny + nh / 2),       // 左
        };
        var best = mids[0];
        var bestDist = double.MaxValue;
        foreach (var (mx, my) in mids)
        {
            var d = (x - mx) * (x - mx) + (y - my) * (y - my);
            if (d < bestDist) { bestDist = d; best = (mx, my); }
        }
        return best;
    }

    public bool SaveLayout()
    {
        return ProcessLayoutService.SaveFullLayout(Nodes, Pipes, CanvasBackground);
    }

    /// <summary>
    /// 保存布局并推送给所有客户端（由"发送布局"按钮触发）。
    /// </summary>
    public void PushLayoutToClients()
    {
        if (!SaveLayout()) return;
        var json = ProcessLayoutService.GetLayoutJson();
        LayoutSavedCallback?.Invoke(json);
    }

    public void LoadLayout()
    {
        var layout = ProcessLayoutService.LoadFullLayout();
        if (layout is null) return;

        // 应用背景色
        if (!string.IsNullOrEmpty(layout.Background))
            CanvasBackground = layout.Background;

        // 移除被用户删除的预定义节点（布局文件中不存在 = 已清空/删除）
        var layoutKeys = layout.Nodes.Keys.ToHashSet();
        for (int i = Nodes.Count - 1; i >= 0; i--)
        {
            if (!layoutKeys.Contains(Nodes[i].DeviceKey))
            {
                Nodes[i].Dispose();
                Nodes.RemoveAt(i);
            }
        }

        // 应用节点坐标、名称、尺寸、颜色。
        // 注意：预定义设备节点（罐/离心机/混合/水箱）的 Rows + Metrics 由 BuildProcessNodes 的
        // FillRows 按设备类型固定生成，这里不再用持久化的 metrics 覆盖（会破坏 Rows 一致性）。
        // 自定义/阀门节点的指标恢复见下方单独循环。
        foreach (var node in Nodes)
        {
            if (layout.Nodes.TryGetValue(node.DeviceKey, out var info))
            {
                node.CanvasX = info.X;
                node.CanvasY = info.Y;
                // 尺寸迁移：旧布局（140×82）小于新下限时重置为类型默认尺寸
                if (info.W.HasValue)
                    node.Width = info.W.Value < ProcessNodeItem.MinWidth
                        ? ProcessNodeItem.GetDefaultSize(node.NodeType).w : info.W.Value;
                if (info.H.HasValue)
                    node.Height = info.H.Value < ProcessNodeItem.MinHeight
                        ? ProcessNodeItem.GetDefaultSize(node.NodeType).h : info.H.Value;

                // 阀门尺寸自动适配：旧布局中的阀门尺寸与新默认不一致时，统一修正
                if (node.HasValveGlyph)
                {
                    var (vw, vh) = ProcessNodeItem.GetDefaultSize(node.NodeType);
                    if (node.Width != vw)
                        node.Width = vw;
                    if (node.Height != vh)
                        node.Height = vh;
                }
                if (!string.IsNullOrEmpty(info.Name))
                    node.DisplayName = info.Name;
                if (!string.IsNullOrEmpty(info.Color))
                    node.CategoryColor = ProcessNodeItem.MigrateLegacyColor(info.Color);
            }
        }

        // 恢复自定义节点（JSON 中有但不在预定义 Nodes 里的，Custom 前缀）
        var existingKeys = Nodes.Select(n => n.DeviceKey).ToHashSet();
        foreach (var (key, info) in layout.Nodes)
        {
            if (existingKeys.Contains(key)) continue;
            if (!key.StartsWith("Custom")) continue;

            // 优先用保存的 NodeType（阀门恢复需要），缺失则回退 Source（罐）
            var nt = !string.IsNullOrEmpty(info.NodeType) ? info.NodeType : "Source";

            ProcessNodeItem node;
            if (NodeFactory is not null)
            {
                var created = NodeFactory(key, info.Name ?? key, nt);
                node = created ?? new ProcessNodeItem(key, info.Name ?? key, nt, info.X, info.Y);
            }
            else
            {
                node = new ProcessNodeItem(key, info.Name ?? key, nt, info.X, info.Y);
                node.CategoryColor = ProcessNodeItem.GetColorByType(nt);
            }

            node.CanvasX = info.X;
            node.CanvasY = info.Y;
            if (info.W.HasValue) node.Width = info.W.Value;
            if (info.H.HasValue) node.Height = info.H.Value;

            // 阀门尺寸自动适配
            if (node.HasValveGlyph)
            {
                var (vw, vh) = ProcessNodeItem.GetDefaultSize(node.NodeType);
                if (node.Width != vw) node.Width = vw;
                if (node.Height != vh) node.Height = vh;
            }

            if (!string.IsNullOrEmpty(info.Color))
                node.CategoryColor = ProcessNodeItem.MigrateLegacyColor(info.Color);

            // 恢复指标（按保存的 NodeType 过滤候选）
            if (info.Metrics is { Count: > 0 } && AvailableMetricsProvider is not null)
            {
                var available = AvailableMetricsProvider(node.DeviceKey, nt);
                foreach (var saved in info.Metrics)
                {
                    if (string.IsNullOrEmpty(saved.VarName)) continue;
                    var match = available.FirstOrDefault(a => a.varName == saved.VarName);
                    if (match.lv is not null)
                        node.Metrics.Add(new NodeMetric(
                            string.IsNullOrEmpty(saved.Label) ? match.label : saved.Label,
                            match.lv, match.unit));
                }
            }

            Nodes.Add(node);
        }

        // 管道：布局保存数 < 当前预定义数 → 移除被删除的多余管道
        while (Pipes.Count > layout.CustomPipes.Count)
        {
            Pipes.RemoveAt(Pipes.Count - 1);
        }

        // 按索引覆盖现有管道坐标
        for (int i = 0; i < layout.CustomPipes.Count && i < Pipes.Count; i++)
        {
            var pd = layout.CustomPipes[i];
            Pipes[i].StartX = pd.StartX;
            Pipes[i].StartY = pd.StartY;
            Pipes[i].EndX = pd.EndX;
            Pipes[i].EndY = pd.EndY;
            Pipes[i].IsDashed = pd.IsDashed;
            Pipes[i].ShowArrow = pd.ShowArrow;
            Pipes[i].ShowArrowAtStart = pd.ShowArrowAtStart;
            // 恢复拐点
            Pipes[i].Waypoints.Clear();
            foreach (var wp in pd.Waypoints)
                Pipes[i].Waypoints.Add(new PipeWaypoint(wp[0], wp[1]));
        }

        // 布局管道数 > 当前 → 追加自定义管道
        if (layout.CustomPipes.Count > Pipes.Count)
        {
            for (int i = Pipes.Count; i < layout.CustomPipes.Count; i++)
            {
                var pd = layout.CustomPipes[i];
                var pipe = new ProcessPipeItem(
                    pd.FromKey, pd.StartX, pd.StartY,
                    pd.ToKey, pd.EndX, pd.EndY,
                    pd.Label, pd.Material);
                pipe.IsDashed = pd.IsDashed;
                pipe.ShowArrow = pd.ShowArrow;
                pipe.ShowArrowAtStart = pd.ShowArrowAtStart;
                foreach (var wp in pd.Waypoints)
                    pipe.Waypoints.Add(new PipeWaypoint(wp[0], wp[1]));
                Pipes.Add(pipe);
            }
        }
    }

    /// <summary>
    /// 重置：撤销未保存的改动，回到最近一次保存的状态。
    /// 重新从布局文件加载（若文件不存在则回到预定义默认拓扑）。
    /// 不删除布局文件——与"清空画布"不同。
    /// </summary>
    private void ResetLayout()
    {
        Reload();
    }

    /// <summary>
    /// 清空画布：移除所有节点和管道（释放订阅防泄漏），并立即保存空布局。
    /// </summary>
    public void ClearCanvas()
    {
        PushUndoSnapshot();
        foreach (var n in Nodes)
            n.Dispose();
        Nodes.Clear();
        Pipes.Clear();
        // 持久化空布局，防止重新打开时恢复旧节点
        SaveLayout();
    }

    // ===== 导出/导入 =====

    /// <summary>导出当前布局到指定路径（文件对话框在 View 层选择路径）。</summary>
    private void ExportLayout(string targetPath)
    {
        // 先保存当前布局到本地，确保文件是最新的
        SaveLayout();
        ProcessLayoutService.ExportToFile(targetPath);
    }

    /// <summary>从指定路径导入布局，导入后自动刷新页面。</summary>
    private void ImportLayout(string sourcePath)
    {
        ProcessLayoutService.ImportFromFile(sourcePath);
        Reload();
    }

}