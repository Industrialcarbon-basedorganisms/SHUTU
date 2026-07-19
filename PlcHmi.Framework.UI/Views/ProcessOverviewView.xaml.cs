using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Data;
using System.Windows.Shapes;
using PlcHmi.Framework.UI.Models;
using PlcHmi.Framework.UI.Services;
using PlcHmi.Framework.UI.ViewModels;

namespace PlcHmi.Framework.UI.Views;

public partial class ProcessOverviewView : UserControl
{
    private readonly ProcessOverviewViewModel _viewModel = new();

    // 设备拖拽状态
    private ProcessNodeItem? _draggingNode;
    private Point _dragStartPoint;
    private bool _isDragging;
    private const double DragThreshold = 3.0;
    private const double SnapDistance = 25.0;  // 管道端点吸附距离
    // 节点默认尺寸（仅用于吸附计算 fallback）
    private const double DefaultNodeWidth = 140.0;
    private const double DefaultNodeHeight = 82.0;

    // 缩放手柄状态
    private ProcessNodeItem? _resizingNode;
    private Point _resizeStartPoint;
    private double _resizeStartW, _resizeStartH;

    // 管道拖拽状态
    private ProcessPipeItem? _draggingPipe;
    private bool _draggingPipeStart;
    // 拐点拖拽状态
    private PipeWaypoint? _draggingWaypoint;

    // 触摸拖拽状态（单指拖节点/长按；双指捏合缩放）
    private int _activeTouchId = -1;
    // 双指缩放状态
    private int _secondTouchId = -1;
    private double _pinchStartDistance;
    private double _pinchStartZoom;
    private Point _pinchCenter;
    private TouchDevice? _firstTouchDevice;
    private TouchDevice? _secondTouchDevice;

    // 画面平移状态（非编辑模式下，左键/手指拖动空白处 = 平移整个画面）
    private bool _panning;
    private Point _panStartPoint;          // 按下时的屏幕坐标
    private double _panStartOffsetX;       // 按下时的 ScrollViewer.HorizontalOffset
    private double _panStartOffsetY;       // 按下时的 ScrollViewer.VerticalOffset

    // 双击导航检测（触摸屏：单击节点不响应，双击同节点<300ms 才进设备页）
    // 自己实现而非依赖 e.ClickCount——后者对触摸提升链路不可靠
    private DateTime _lastTapTime = DateTime.MinValue;
    private Point _lastTapPoint;
    private string? _lastTapDeviceKey;     // 上次单击的设备键（双击必须命中同一节点）
    // 当前按下时命中的节点（Up 时若位移小，走双击判定；用于区分"点节点"和"点空白"）
    private ProcessNodeItem? _pendingTapNode;
    private Point _pendingTapStart;        // 当前按下起点（屏幕坐标，用于判定是否构成单击）

    // 长按检测（触摸替代右键）
    private System.Windows.Threading.DispatcherTimer? _holdTimer;
    private Point _holdStartPoint;
    private DependencyObject? _holdSource;

    // 复制粘贴剪贴板
    private List<ProcessNodeItem>? _clipboardNodes;

    // 自定义双击检测（500ms 内、移动 < 15px 均算双击）
    private DateTime _lastClickTime = DateTime.MinValue;
    private Point _lastClickPoint;

    // 方向键微调：连续按方向键只保存一次撤销快照
    private bool _arrowKeyUndoPushed;

    // 缓存的 ScrollViewer 引用（首次查找后缓存，避免每次 OnNodeFault 都遍历可视化树）
    private ScrollViewer? _cachedScrollViewer;

    // 缩放
    private double _zoom = 1.0;
    private const double ZoomMin = 0.3;
    private const double ZoomMax = 2.5;
    private const double ZoomStep = 0.15;
    private const double DesignWidth = 1100.0;
    private const double DesignHeight = 820.0;

    public ProcessOverviewView()
    {
        InitializeComponent();
        DataContext = _viewModel;

        // 缩放/双击/触摸事件注册在 ScrollViewer 上，确保缩小后空白区域也能响应
        ProcessCanvas.PreviewMouseLeftButtonDown += Canvas_PreviewMouseLeftButtonDown;
        ProcessCanvas.PreviewMouseMove += Canvas_PreviewMouseMove;
        ProcessCanvas.PreviewMouseLeftButtonUp += Canvas_PreviewMouseLeftButtonUp;
        ProcessCanvas.PreviewMouseRightButtonDown += Canvas_PreviewMouseRightButtonDown;

        // 滚轮：用 Preview 拦截，否则 ScrollViewer 自己会吞掉做滚动
        ZoomScrollViewer.PreviewMouseWheel += Canvas_MouseWheel;

        // 双击自适应：在 ScrollViewer 级 Preview 处理，覆盖 Canvas 外空白区域
        ZoomScrollViewer.PreviewMouseLeftButtonDown += ScrollViewer_DoubleClick;

        // 触摸事件也注册在 ScrollViewer 上
        ZoomScrollViewer.TouchDown += Canvas_TouchDown;
        ZoomScrollViewer.TouchMove += Canvas_TouchMove;
        ZoomScrollViewer.TouchUp += Canvas_TouchUp;

        // 键盘快捷键：Delete 删除选中 / Esc 取消选择或退出添加管道模式
        PreviewKeyDown += ProcessOverviewView_PreviewKeyDown;

        // 触摸事件（单指拖节点/长按，双指缩放）已注册在 ScrollViewer 上
        // WPF 会自动把 touch 提升成 mouse 事件，所以画面平移（在 PreviewMouseLeftButtonDown 里启动）
        // 对触摸也生效，无需在 touch 路径单独实现。

        // 加载后自适应屏幕分辨率
        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
        Unloaded += OnUnloaded;

        // 监听节点集合变化：为新节点挂接故障自动滚动
        _viewModel.Nodes.CollectionChanged += OnNodesCollectionChanged;

        // 补订阅预填充节点：Reload 可能在订阅前已注入节点，否则初始故障节点无法自动滚动
        foreach (var n in _viewModel.Nodes)
            n.FaultFlared += OnNodeFault;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
        => Dispatcher.BeginInvoke(AutoFit, System.Windows.Threading.DispatcherPriority.Loaded);

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => AutoFit();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // 重置所有交互状态
        ResetInteractionState();

        // 退订所有事件，防止多标签页场景下内存泄漏
        _viewModel.Nodes.CollectionChanged -= OnNodesCollectionChanged;
        foreach (var n in _viewModel.Nodes)
            n.FaultFlared -= OnNodeFault;
        _cachedScrollViewer = null;  // 下次 Loaded 时重新查找
    }

    private void OnNodesCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
    {
        if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
        {
            foreach (ProcessNodeItem n in args.NewItems!)
                n.FaultFlared += OnNodeFault;
        }
        else if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove
              && args.OldItems is not null)
        {
            foreach (ProcessNodeItem n in args.OldItems)
                n.FaultFlared -= OnNodeFault;
        }
    }

    /// <summary>故障节点自动滚动到视口中心。</summary>
    private void OnNodeFault(ProcessNodeItem node)
    {
        // 编辑模式不打扰用户操作
        if (_viewModel.IsEditMode) return;

        Dispatcher.BeginInvoke(() =>
        {
            // 使用缓存的 ScrollViewer，避免每次故障都遍历可视化树
            _cachedScrollViewer ??= FindScrollViewer(this);
            if (_cachedScrollViewer is null) return;

            // 计算节点中心点在缩放后的坐标
            var cx = (node.CanvasX + node.Width / 2) * _zoom;
            var cy = (node.CanvasY + node.Height / 2) * _zoom;

            // 滚动到使节点居中
            _cachedScrollViewer.ScrollToHorizontalOffset(cx - _cachedScrollViewer.ViewportWidth / 2);
            _cachedScrollViewer.ScrollToVerticalOffset(cy - _cachedScrollViewer.ViewportHeight / 2);
        });
    }

    /// <summary>
    /// 重置所有交互/拖拽状态，并释放鼠标/触摸捕获。
    /// 在 Unloaded 时调用，避免跳转到其它页面时按下的手势没正常 Up，回来后状态脏导致无响应。
    /// </summary>
    private void ResetInteractionState()
    {
        _holdTimer?.Stop();
        _activeTouchId = -1;
        _panning = false;
        _pendingTapNode = null;
        _lastTapDeviceKey = null;   // 清掉双击记忆，避免跨页面误触发
        _lastTapTime = DateTime.MinValue;
        _draggingNode = null;
        _draggingPipe = null;
        _isDragging = false;
        if (ProcessCanvas.IsMouseCaptured)
            ProcessCanvas.ReleaseMouseCapture();
    }

    /// <summary>
    /// 根据当前可用区域自动计算缩放比例，让流程图铺满整个显示区域。
    /// 先禁用滚动条获取干净的可视区域 → 缩放 → 恢复 Auto（内容已刚好放得下，不会触发滚动条）。
    /// </summary>
    private void AutoFit()
    {
        var scroll = FindScrollViewer(this);
        if (scroll is null) return;

        // 1. 先禁用滚动条，获取不含滚动条的干净可视区域
        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        scroll.UpdateLayout();

        // 2. ViewportWidth/Height 是真正的内容区域（不含滚动条厚度）
        double availW = scroll.ViewportWidth > 0 ? scroll.ViewportWidth : scroll.ActualWidth;
        double availH = scroll.ViewportHeight > 0 ? scroll.ViewportHeight : scroll.ActualHeight;

        // 3. 非等比缩放，各自填满，4px 余量防浮点误差
        double scaleX = Math.Clamp((availW - 4) / DesignWidth, ZoomMin, ZoomMax);
        double scaleY = Math.Clamp((availH - 4) / DesignHeight, ZoomMin, ZoomMax);

        ZoomTransform.ScaleX = scaleX;
        ZoomTransform.ScaleY = scaleY;
        _zoom = Math.Min(scaleX, scaleY);
        ZoomLabel.Text = $"{(int)(_zoom * 100)}%";

        // 4. 恢复 Auto：内容已缩小到放得下，不会触发滚动条
        scroll.ScrollToHome();
        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            var found = FindScrollViewer(child);
            if (found is not null) return found;
        }
        return null;
    }

    public void SetNodeSource(Func<IReadOnlyList<ProcessNodeItem>> source)
    {
        _viewModel.NodeSource = source;
    }

    /// <summary>设置是否允许编辑（客户端设为 false 隐藏编辑按钮，只读模式）。</summary>
    public void SetCanEdit(bool canEdit)
    {
        _viewModel.CanEdit = canEdit;
    }

    /// <summary>注入布局保存回调（服务器用：保存后广播给客户端）。</summary>
    public void SetLayoutSavedCallback(Action<string> callback)
    {
        _viewModel.LayoutSavedCallback = callback;
    }

    /// <summary>重新加载布局文件并刷新画布（客户端收到推送后调用）。</summary>
    public void ReloadLayout()
    {
        _viewModel.Reload();
    }

    /// <summary>注入已知设备类型节点工厂（添加罐/离心机/混合机/水箱时按 nodeType 填标准行布局）。</summary>
    public void SetNodeFactory(Func<string, string, string, ProcessNodeItem?> factory)
    {
        _viewModel.NodeFactory = factory;
    }

    /// <summary>注入阀门节点工厂（添加阀门时用 hostKey+instance 查变量构建）。</summary>
    public void SetValveNodeFactory(Func<string, string, string, string, bool, ProcessNodeItem?> factory)
    {
        _viewModel.ValveNodeFactory = factory;
    }

    public void SetPipeSource(Func<IReadOnlyList<ProcessPipeItem>> source)
    {
        _viewModel.PipeSource = source;
        _viewModel.Reload(); // 两者都设置完后只 Reload 一次
    }

    /// <summary>刷新所有管道的流动状态。</summary>
    public void RefreshPipeFlow() => _viewModel.RefreshPipeFlow();

    public void SetDeviceNavigateCallback(Action<string> callback)
    {
        _viewModel.DeviceNavigateCallback = callback;
    }

    /// <summary>
    /// 判定一次"单击节点"是否构成双击导航。
    /// 规则：与上一次单击间隔 &lt; 300ms、位移 &lt; 30px、且命中同一设备键 → 触发导航并重置状态；
    /// 否则记录为"第一次单击"，等待下一次。
    /// 返回 true 表示触发了导航（调用方应终止后续处理）。
    /// </summary>
    private bool IsDoubleClickNavigate(ProcessNodeItem node, Point tapPos)
    {
        var now = DateTime.Now;
        var sinceLast = now - _lastTapTime;
        var moved = (tapPos - _lastTapPoint).Length;

        if (sinceLast.TotalMilliseconds < 300
            && moved < 30
            && _lastTapDeviceKey == node.DeviceKey)
        {
            // 构成双击 → 导航，并重置等待状态
            _lastTapTime = DateTime.MinValue;
            _lastTapDeviceKey = null;
            _viewModel.DeviceNavigateCallback?.Invoke(node.DeviceKey);
            return true;
        }

        // 记录为第一次单击，等下一次
        _lastTapTime = now;
        _lastTapPoint = tapPos;
        _lastTapDeviceKey = node.DeviceKey;
        return false;
    }

public void SetAvailableMetricsProvider(
        Func<string, string, List<(string varName, string label, string unit, PlcHmi.Framework.Runtime.LiveVariable? lv)>> provider)
    {
        _viewModel.AvailableMetricsProvider = provider;
    }

    // ===== 可视树查找 =====

    private ProcessNodeItem? FindNodeAt(DependencyObject visual)
    {
        while (visual is not null)
        {
            if (visual is FrameworkElement fe && fe.DataContext is ProcessNodeItem node)
                return node;
            // Run/Inline 等文档元素不是 Visual，GetParent 会抛异常
            visual = visual is Visual
                ? VisualTreeHelper.GetParent(visual)
                : LogicalTreeHelper.GetParent(visual);
        }
        return null;
    }

    private ProcessPipeItem? FindPipeAt(DependencyObject visual)
    {
        while (visual is not null)
        {
            if (visual is FrameworkElement fe && fe.DataContext is ProcessPipeItem pipe)
                return pipe;
            visual = visual is Visual
                ? VisualTreeHelper.GetParent(visual)
                : LogicalTreeHelper.GetParent(visual);
        }
        return null;
    }

    /// <summary>在可视化树中查找拐点（PipeWaypoint）。</summary>
    private PipeWaypoint? FindWaypointAt(DependencyObject visual)
    {
        while (visual is not null)
        {
            if (visual is FrameworkElement fe && fe.DataContext is PipeWaypoint wp)
                return wp;
            visual = visual is Visual
                ? VisualTreeHelper.GetParent(visual)
                : LogicalTreeHelper.GetParent(visual);
        }
        return null;
    }

    // 注：UpdateNodeBorder / UpdateBorderInContainer 已移除——边框颜色由 XAML
    // DataTrigger（IsRunning/IsFault）直接驱动，无需代码遍历可视化树手动更新。

    // ===== Canvas 级 Preview 事件（隧道，最先收到）=====

    /// <summary>
    /// ScrollViewer 级 Preview 双击检测：在 Canvas Preview 之前触发，
    /// 覆盖 Canvas 外的空白区域。鼠标和触摸均适用。
    /// </summary>
    private void ScrollViewer_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var now = DateTime.Now;
        var pos = e.GetPosition(ZoomScrollViewer);
        var elapsed = (now - _lastClickTime).TotalMilliseconds;
        var moved = (pos - _lastClickPoint).Length;

        if (elapsed < 500 && moved < 15)
        {
            // 双击空白 → 自适应
            var src = (DependencyObject)e.OriginalSource;
            if (FindNodeAt(src) is null && FindPipeAt(src) is null)
            {
                AutoFit();
                _lastClickTime = DateTime.MinValue;
                e.Handled = true; // 拦截，不传给 Canvas
            }
        }
        else
        {
            _lastClickTime = now;
            _lastClickPoint = pos;
        }
    }

    private void Canvas_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 触摸的平移已在 Canvas_TouchDown/Move/Up 用原生 Touch 事件处理（避免提升延迟）。
        // 这里若收到来自触摸提升的 mouse 事件（StylusDevice != null）则跳过，避免重复启动平移导致抖动。
        if (e.StylusDevice != null) return;

        var pos = e.GetPosition(ProcessCanvas);

        // 0. 如果点击的是缩放手柄，跳过所有 Canvas 级处理，让 Rectangle 自己处理
        if (e.OriginalSource is Rectangle)
            return;

        // 1. 先找设备节点
        var node = FindNodeAt((DependencyObject)e.OriginalSource);
        if (node is not null)
        {
            if (_viewModel.IsEditMode)
            {
                // Ctrl+点击 = 多选/取消选择（不拖拽）
                if (Keyboard.Modifiers == ModifierKeys.Control)
                {
                    if (_viewModel.SelectedNodes.Contains(node))
                    {
                        _viewModel.SelectedNodes.Remove(node);
                        node.IsSelected = false;
                    }
                    else
                    {
                        _viewModel.SelectedNodes.Add(node);
                        node.IsSelected = true;
                    }
                    e.Handled = true;
                    return;
                }

                // 双击 = 编辑节点（名称/颜色/指标）
                if (e.ClickCount >= 2)
                {
                    ShowNodeEditDialog(node);
                    e.Handled = true;
                    return;
                }

                // 非 Ctrl 普通点击
                // 如果点击的节点已在多选集合中，保持多选状态，启动批量拖拽
                // 如果不在多选集合中，清除多选并开始单独拖拽
                if (!_viewModel.SelectedNodes.Contains(node) && _viewModel.SelectedNodes.Count > 0)
                {
                    foreach (var sel in _viewModel.SelectedNodes)
                        sel.IsSelected = false;
                    _viewModel.SelectedNodes.Clear();
                }

                _draggingNode = node;
                _dragStartPoint = pos;
                _isDragging = false;
                _draggingPipe = null;
                e.Handled = true;  // 关键：标记已处理
                ProcessCanvas.CaptureMouse();
                return;
            }
            // 非编辑模式：点节点不立即导航（防误触）。
            // 记录命中节点 + 启动平移（与点空白统一）。Up 时若位移小，走双击判定才导航。
            _pendingTapNode = node;
            var scroll0 = FindScrollViewer(this);
            if (scroll0 is not null)
                _pendingTapStart = e.GetPosition(scroll0);
            else
                _pendingTapStart = pos;
        }

        if (!_viewModel.IsEditMode)
        {
            // 非编辑模式空白处：启动画面平移（鼠标和触摸通用）
            // 用相对于 ScrollViewer 的屏幕坐标，避免 Canvas 坐标受缩放影响
            var scroll = FindScrollViewer(this);
            if (scroll is not null)
            {
                _panning = true;
                _panStartPoint = e.GetPosition(scroll);
                _panStartOffsetX = scroll.HorizontalOffset;
                _panStartOffsetY = scroll.VerticalOffset;
                ProcessCanvas.CaptureMouse();
                e.Handled = true;
            }
            return;
        }

        // 2. 再找管道（先检查拐点手柄）
        var waypoint = FindWaypointAt((DependencyObject)e.OriginalSource);
        if (waypoint is not null)
        {
            _draggingWaypoint = waypoint;
            e.Handled = true;
            ProcessCanvas.CaptureMouse();
            return;
        }

        var pipe = FindPipeAt((DependencyObject)e.OriginalSource);
        if (pipe is not null)
        {
            _draggingPipe = pipe;
            var distStart = Math.Sqrt(Math.Pow(pos.X - pipe.StartX, 2) + Math.Pow(pos.Y - pipe.StartY, 2));
            var distEnd = Math.Sqrt(Math.Pow(pos.X - pipe.EndX, 2) + Math.Pow(pos.Y - pipe.EndY, 2));
            _draggingPipeStart = distStart < distEnd;
            e.Handled = true;
            ProcessCanvas.CaptureMouse();
            return;
        }

        // 3. 空白区域：清除多选（双击自适应已在 ScrollViewer_DoubleClick 中处理）
        if (_viewModel.SelectedNodes.Count > 0)
        {
            foreach (var sel in _viewModel.SelectedNodes)
                sel.IsSelected = false;
            _viewModel.SelectedNodes.Clear();
        }

        // 添加管道模式
        if (_viewModel.HandleCanvasClick(pos.X, pos.Y))
        {
            e.Handled = true;
        }
    }

    /// <summary>统一的按下处理（鼠标和触摸共用）</summary>
    private void HandlePointerDown(Point pos, DependencyObject originalSource)
    {
        if (originalSource is Rectangle) return;

        var node = FindNodeAt(originalSource);
        if (node is not null)
        {
            if (_viewModel.IsEditMode)
            {
                _draggingNode = node;
                _dragStartPoint = pos;
                _isDragging = false;
                _draggingPipe = null;
            }
            else
            {
                _viewModel.DeviceNavigateCallback?.Invoke(node.DeviceKey);
            }
            return;
        }

        if (!_viewModel.IsEditMode) return;

        // 拐点拖拽（触摸路径）
        var waypoint = FindWaypointAt(originalSource);
        if (waypoint is not null)
        {
            _draggingWaypoint = waypoint;
            return;
        }

        var pipe = FindPipeAt(originalSource);
        if (pipe is not null)
        {
            _draggingPipe = pipe;
            var distStart = Math.Sqrt(Math.Pow(pos.X - pipe.StartX, 2) + Math.Pow(pos.Y - pipe.StartY, 2));
            var distEnd = Math.Sqrt(Math.Pow(pos.X - pipe.EndX, 2) + Math.Pow(pos.Y - pipe.EndY, 2));
            _draggingPipeStart = distStart < distEnd;
            return;
        }

        _viewModel.HandleCanvasClick(pos.X, pos.Y);
    }

    /// <summary>统一的移动处理</summary>
    private void HandlePointerMove(Point pos)
    {
        if (_draggingNode is not null)
        {
            var dx = pos.X - _dragStartPoint.X;
            var dy = pos.Y - _dragStartPoint.Y;
            if (!_isDragging)
            {
                if (Math.Abs(dx) < DragThreshold && Math.Abs(dy) < DragThreshold) return;
                _isDragging = true;
            }
            _draggingNode.CanvasX += dx;
            _draggingNode.CanvasY += dy;
            _viewModel.ShiftPipesForNode(_draggingNode.DeviceKey, dx, dy);
            _dragStartPoint = pos;
            return;
        }

        if (_draggingPipe is not null)
        {
            var (sx, sy, _) = TrySnapToNode(pos.X, pos.Y);
            if (_draggingPipeStart)
            {
                _draggingPipe.StartX = sx;
                _draggingPipe.StartY = sy;
            }
            else
            {
                _draggingPipe.EndX = sx;
                _draggingPipe.EndY = sy;
            }
            // 自动布线：拐点 ≤1 = L弯；拐点 = 2 = 龙门弯
            if (_draggingPipe.Waypoints.Count <= 1)
                ProcessOverviewViewModel.ReRouteOrthogonal(_draggingPipe);
            else if (_draggingPipe.Waypoints.Count == 2)
                ProcessOverviewViewModel.ReRouteGantry(_draggingPipe);
            return;
        }

        if (_draggingWaypoint is not null)
        {
            // 拐点自由拖拽（不吸附卡片），便于调整龙门高度等
            _draggingWaypoint.X = pos.X;
            _draggingWaypoint.Y = pos.Y;
        }
    }

    /// <summary>统一的抬起处理</summary>
    private void HandlePointerUp()
    {
        if (_draggingWaypoint is not null || _draggingPipe is not null)
            _viewModel.SaveLayout();
        _draggingNode = null;
        _isDragging = false;
        _draggingPipe = null;
        _draggingWaypoint = null;
    }

    /// <summary>
    /// 拖拽节点时的智能吸附：当边缘/中心与其他节点接近时自动对齐并显示参考线。
    /// 检查 X 轴（左边/中心/右边）和 Y 轴（顶部/中心/底部）共 6 条吸附线。
    /// 返回 snap 引起的额外偏移量（用于补偿 _dragStartPoint）。
    /// </summary>
    private (double snapDx, double snapDy) TrySnapDragNode(ProcessNodeItem dragging)
    {
        const double threshold = 5.0;
        AlignGuideH.Visibility = Visibility.Collapsed;
        AlignGuideV.Visibility = Visibility.Collapsed;

        double totalSnapDx = 0;
        double totalSnapDy = 0;

        foreach (var other in _viewModel.Nodes)
        {
            if (other == dragging) continue;

            // === 水平吸附（Y 轴）：顶部/中心/底部 ===
            double myTop = dragging.CanvasY;
            double myMid = dragging.CanvasY + dragging.Height / 2;
            double myBot = dragging.CanvasY + dragging.Height;
            double othTop = other.CanvasY;
            double othMid = other.CanvasY + other.Height / 2;
            double othBot = other.CanvasY + other.Height;

            double snapBeforeY = dragging.CanvasY;
            if (Math.Abs(myTop - othTop) < threshold) { dragging.CanvasY = othTop; ShowGuide(true, othTop); }
            else if (Math.Abs(myTop - othMid) < threshold) { dragging.CanvasY = othMid; ShowGuide(true, othMid); }
            else if (Math.Abs(myMid - othTop) < threshold) { dragging.CanvasY = othTop - dragging.Height / 2; ShowGuide(true, othTop); }
            else if (Math.Abs(myMid - othMid) < threshold) { dragging.CanvasY = othMid - dragging.Height / 2; ShowGuide(true, othMid); }
            else if (Math.Abs(myBot - othBot) < threshold) { dragging.CanvasY = othBot - dragging.Height; ShowGuide(true, othBot); }
            totalSnapDy += dragging.CanvasY - snapBeforeY;

            // === 垂直吸附（X 轴）：左边/中心/右边 ===
            double myLeft = dragging.CanvasX;
            double myCMid = dragging.CanvasX + dragging.Width / 2;
            double myRight = dragging.CanvasX + dragging.Width;
            double othLeft = other.CanvasX;
            double othCMid = other.CanvasX + other.Width / 2;
            double othRight = other.CanvasX + other.Width;

            double snapBeforeX = dragging.CanvasX;
            if (Math.Abs(myLeft - othLeft) < threshold) { dragging.CanvasX = othLeft; ShowGuide(false, othLeft); }
            else if (Math.Abs(myLeft - othCMid) < threshold) { dragging.CanvasX = othCMid; ShowGuide(false, othCMid); }
            else if (Math.Abs(myCMid - othLeft) < threshold) { dragging.CanvasX = othLeft - dragging.Width / 2; ShowGuide(false, othLeft); }
            else if (Math.Abs(myCMid - othCMid) < threshold) { dragging.CanvasX = othCMid - dragging.Width / 2; ShowGuide(false, othCMid); }
            else if (Math.Abs(myRight - othRight) < threshold) { dragging.CanvasX = othRight - dragging.Width; ShowGuide(false, othRight); }
            totalSnapDx += dragging.CanvasX - snapBeforeX;
        }

        return (totalSnapDx, totalSnapDy);
    }

    /// <summary>显示水平或垂直对齐参考线。</summary>
    private void ShowGuide(bool horizontal, double pos)
    {
        if (horizontal)
        {
            AlignGuideH.Y1 = pos;
            AlignGuideH.Y2 = pos;
            AlignGuideH.Visibility = Visibility.Visible;
        }
        else
        {
            AlignGuideV.X1 = pos;
            AlignGuideV.X2 = pos;
            AlignGuideV.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// 添加管道时显示辅助线 + 坐标提示。
    /// 鼠标位置与起点接近水平或垂直时显示参考线，便于画横平竖直的直线。
    /// </summary>
    private void ShowPipeDrawingGuide(Point mousePos)
    {
        AlignGuideH.Visibility = Visibility.Collapsed;
        AlignGuideV.Visibility = Visibility.Collapsed;

        if (!_viewModel.HasPendingPipeStart)
        {
            // 还没开始，只显示坐标
            CoordTipText.Text = $"({(int)mousePos.X}, {(int)mousePos.Y})";
            CoordTip.Visibility = Visibility.Visible;
            Canvas.SetLeft(CoordTip, mousePos.X + 10);
            Canvas.SetTop(CoordTip, mousePos.Y - 20);
            return;
        }

        // 有起点：以起点为参考
        double refX = _viewModel.PendingPipeStartX;
        double refY = _viewModel.PendingPipeStartY;

        // 辅助线：与起点的 X 或 Y 接近时显示
        const double orthoThreshold = 6.0;
        if (Math.Abs(mousePos.Y - refY) < orthoThreshold)
        {
            AlignGuideH.Y1 = refY;
            AlignGuideH.Y2 = refY;
            AlignGuideH.Visibility = Visibility.Visible;
            mousePos.Y = refY;
        }
        if (Math.Abs(mousePos.X - refX) < orthoThreshold)
        {
            AlignGuideV.X1 = refX;
            AlignGuideV.X2 = refX;
            AlignGuideV.Visibility = Visibility.Visible;
            mousePos.X = refX;
        }

        CoordTipText.Text = $"({(int)mousePos.X}, {(int)mousePos.Y})";
        CoordTip.Visibility = Visibility.Visible;
        Canvas.SetLeft(CoordTip, mousePos.X + 10);
        Canvas.SetTop(CoordTip, mousePos.Y - 20);
    }

    /// <summary>
    /// 计算管道端点吸附到最近设备节点的最近边中点。
    /// 设备节点 140x82，四边中点为吸附点。
    /// </summary>
    private (double x, double y, bool snapped) TrySnapToNode(double x, double y)
    {
        double bestDist = SnapDistance;
        double bestX = x, bestY = y;
        bool snapped = false;

        foreach (var node in _viewModel.Nodes)
        {
            double nw = node.Width;
            double nh = node.Height;
            // 四边中点 + 四个角点
            var points = new (double px, double py)[]
            {
                (node.CanvasX + nw / 2, node.CanvasY),              // 上边中点
                (node.CanvasX + nw, node.CanvasY + nh / 2),          // 右边中点
                (node.CanvasX + nw / 2, node.CanvasY + nh),          // 下边中点
                (node.CanvasX, node.CanvasY + nh / 2),               // 左边中点
                (node.CanvasX, node.CanvasY),                         // 左上角
                (node.CanvasX + nw, node.CanvasY),                    // 右上角
                (node.CanvasX + nw, node.CanvasY + nh),               // 右下角
                (node.CanvasX, node.CanvasY + nh),                    // 左下角
            };

            foreach (var (px, py) in points)
            {
                var dist = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestX = px;
                    bestY = py;
                    snapped = true;
                }
            }
        }

        // 捕捉其他管道的端点和拐点的中点
        foreach (var pipe in _viewModel.Pipes)
        {
            // 收集管道所有节点：起点 → 拐点们 → 终点
            var pipePoints = new List<(double px, double py)> { (pipe.StartX, pipe.StartY) };
            foreach (var wp in pipe.Waypoints)
                pipePoints.Add((wp.X, wp.Y));
            pipePoints.Add((pipe.EndX, pipe.EndY));

            // 每相邻两点的中点作为可捕捉点
            for (int i = 0; i < pipePoints.Count - 1; i++)
            {
                var mid = ((pipePoints[i].px + pipePoints[i + 1].px) / 2,
                           (pipePoints[i].py + pipePoints[i + 1].py) / 2);
                var dist = Math.Sqrt((x - mid.Item1) * (x - mid.Item1) + (y - mid.Item2) * (y - mid.Item2));
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestX = mid.Item1;
                    bestY = mid.Item2;
                    snapped = true;
                }
            }
        }

        return (bestX, bestY, snapped);
    }

    private void Canvas_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        // 触摸平移走 Canvas_TouchMove 原生事件，跳过触摸提升来的 mouse 事件（避免重复处理/抖动）
        if (e.StylusDevice != null) return;

        // 添加管道模式下：移动鼠标时显示坐标 + 辅助线（帮助横平竖直）
        if (_viewModel.IsAddingPipe && e.LeftButton != MouseButtonState.Pressed)
        {
            var pipePos = e.GetPosition(ProcessCanvas);
            ShowPipeDrawingGuide(pipePos);
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed && _activeTouchId == -1)
        {
            if (_isDragging) _isDragging = false;
            // 隐藏管道绘制辅助线
            if (!_viewModel.IsAddingPipe)
            {
                AlignGuideH.Visibility = Visibility.Collapsed;
                AlignGuideV.Visibility = Visibility.Collapsed;
                CoordTip.Visibility = Visibility.Collapsed;
            }
            return;
        }

        // 画面平移：改 ScrollViewer 偏移，使按下处的屏幕点跟随指针
        // 用 ScrollViewer 坐标算位移，避免 Canvas 坐标受缩放影响（拖 1 像素 = 滚 1 像素，真正跟手）
        if (_panning)
        {
            var scroll = FindScrollViewer(this);
            if (scroll is not null)
            {
                var cur = e.GetPosition(scroll);
                scroll.ScrollToHorizontalOffset(_panStartOffsetX - (cur.X - _panStartPoint.X));
                scroll.ScrollToVerticalOffset(_panStartOffsetY - (cur.Y - _panStartPoint.Y));
                e.Handled = true;
            }
            return;
        }

        var pos = e.GetPosition(ProcessCanvas);

        // 设备拖拽
        if (_draggingNode is not null)
        {
            var dx = pos.X - _dragStartPoint.X;
            var dy = pos.Y - _dragStartPoint.Y;

            if (!_isDragging)
            {
                if (Math.Abs(dx) < DragThreshold && Math.Abs(dy) < DragThreshold) return;
                _isDragging = true;
                // 拖拽开始时保存撤销快照（只保存一次）
                _viewModel.PushUndoSnapshot();
            }

            // 先记录拖动前位置，clamp 后用真实增量同步管道，避免撞边界时管道错位
            var prevX = _draggingNode.CanvasX;
            var prevY = _draggingNode.CanvasY;
            _draggingNode.CanvasX += dx;
            _draggingNode.CanvasY += dy;
            // 限制节点在画布范围内，防止拖出可视区后找不到
            _draggingNode.CanvasX = Math.Clamp(_draggingNode.CanvasX, 0, DesignWidth - _draggingNode.Width);
            _draggingNode.CanvasY = Math.Clamp(_draggingNode.CanvasY, 0, DesignHeight - _draggingNode.Height);

            // 智能吸附：与其他节点边缘/中心对齐（阈值 5px）
            // 返回 snap 偏移量用于补偿 _dragStartPoint，避免光标与节点漂移
            if (_viewModel.IsSnapEnabled)
            {
                var (snapDx, snapDy) = TrySnapDragNode(_draggingNode);
                _dragStartPoint = new Point(_dragStartPoint.X + snapDx, _dragStartPoint.Y + snapDy);
            }
            else
            {
                AlignGuideH.Visibility = Visibility.Collapsed;
                AlignGuideV.Visibility = Visibility.Collapsed;
            }

            // 用 clamp 后的真实增量同步管道端点
            var realDx = _draggingNode.CanvasX - prevX;
            var realDy = _draggingNode.CanvasY - prevY;
            _viewModel.ShiftPipesForNode(_draggingNode.DeviceKey, realDx, realDy);

            // 多选批量移动：其他选中的节点跟随同步偏移
            if (_viewModel.SelectedNodes.Count > 1)
            {
                foreach (var sel in _viewModel.SelectedNodes)
                {
                    if (sel == _draggingNode) continue;
                    var sPrevX = sel.CanvasX;
                    var sPrevY = sel.CanvasY;
                    sel.CanvasX = Math.Clamp(sel.CanvasX + realDx, 0, DesignWidth - sel.Width);
                    sel.CanvasY = Math.Clamp(sel.CanvasY + realDy, 0, DesignHeight - sel.Height);
                    _viewModel.ShiftPipesForNode(sel.DeviceKey,
                        sel.CanvasX - sPrevX, sel.CanvasY - sPrevY);
                }
            }

            _dragStartPoint = pos;

            // 显示拖拽坐标提示（跟随节点右上角）
            CoordTipText.Text = $"X:{(int)_draggingNode.CanvasX}  Y:{(int)_draggingNode.CanvasY}  W:{(int)_draggingNode.Width}×H:{(int)_draggingNode.Height}";
            CoordTip.Visibility = Visibility.Visible;
            Canvas.SetLeft(CoordTip, _draggingNode.CanvasX + _draggingNode.Width + 4);
            Canvas.SetTop(CoordTip, _draggingNode.CanvasY);

            e.Handled = true;
            return;
        }

        // 隐藏参考线
        AlignGuideH.Visibility = Visibility.Collapsed;
        AlignGuideV.Visibility = Visibility.Collapsed;

        // 管道端点拖拽（带吸附）
        if (_draggingPipe is not null)
        {
            var (sx, sy, snapped) = TrySnapToNode(pos.X, pos.Y);
            if (_draggingPipeStart)
            {
                _draggingPipe.StartX = sx;
                _draggingPipe.StartY = sy;
            }
            else
            {
                _draggingPipe.EndX = sx;
                _draggingPipe.EndY = sy;
            }
            // 自动布线：拐点 ≤1 = L弯；拐点 = 2 = 龙门弯
            if (_draggingPipe.Waypoints.Count <= 1)
                ProcessOverviewViewModel.ReRouteOrthogonal(_draggingPipe);
            else if (_draggingPipe.Waypoints.Count == 2)
                ProcessOverviewViewModel.ReRouteGantry(_draggingPipe);
            e.Handled = true;
        }
    }

    private void Canvas_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // 触摸平移的抬起走 Canvas_TouchUp，跳过触摸提升来的 mouse 事件
        if (e.StylusDevice != null) return;

        if (_panning)
        {
            _panning = false;
            ProcessCanvas.ReleaseMouseCapture();
            e.Handled = true;

            // 平移结束：若位移很小（实为单击，非拖动）且按下时命中了节点 → 走双击判定
            if (_pendingTapNode is not null)
            {
                var scroll = FindScrollViewer(this);
                var cur = scroll is not null ? e.GetPosition(scroll) : _pendingTapStart;
                if ((cur - _pendingTapStart).Length < DragThreshold)
                    IsDoubleClickNavigate(_pendingTapNode, cur);
            }
            _pendingTapNode = null;
            return;
        }

        if (_draggingNode is not null)
        {
            // 拖拽结束自动保存 + 隐藏参考线和坐标提示
            if (_isDragging)
                _viewModel.SaveLayout();
            AlignGuideH.Visibility = Visibility.Collapsed;
            AlignGuideV.Visibility = Visibility.Collapsed;
            CoordTip.Visibility = Visibility.Collapsed;
            _draggingNode = null;
            _isDragging = false;
            ProcessCanvas.ReleaseMouseCapture();
            e.Handled = true;
        }
        else if (_draggingPipe is not null)
        {
            // 管道拖拽结束自动保存
            _viewModel.SaveLayout();
            _draggingPipe = null;
            ProcessCanvas.ReleaseMouseCapture();
            e.Handled = true;
        }
        else if (_draggingWaypoint is not null)
        {
            _viewModel.SaveLayout();
            _draggingWaypoint = null;
            ProcessCanvas.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    /// <summary>键盘快捷键处理。</summary>
    private void ProcessOverviewView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_viewModel.IsEditMode) return;

        // Ctrl+A：全选节点
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            foreach (var sel in _viewModel.SelectedNodes)
                sel.IsSelected = false;
            _viewModel.SelectedNodes.Clear();
            foreach (var n in _viewModel.Nodes)
            {
                n.IsSelected = true;
                _viewModel.SelectedNodes.Add(n);
            }
            ShowToast($"已全选 {_viewModel.Nodes.Count} 个节点");
            e.Handled = true;
            return;
        }

        // Ctrl+Z：撤销
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (_viewModel.Undo())
                ShowToast("已撤销");
            else
                ShowToast("没有可撤销的操作");
            e.Handled = true;
            return;
        }

        // Ctrl+C：复制选中节点
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _viewModel.SelectedNodes.Count > 0)
        {
            _clipboardNodes = _viewModel.SelectedNodes.ToList();
            ShowToast($"已复制 {_clipboardNodes.Count} 个节点");
            e.Handled = true;
            return;
        }

        // Ctrl+V：粘贴节点
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && _clipboardNodes is { Count: > 0 })
        {
            _viewModel.PushUndoSnapshot();
            foreach (var src in _clipboardNodes)
            {
                int seq = 1;
                var existingKeys = _viewModel.Nodes.Select(n => n.DeviceKey).ToHashSet();
                while (existingKeys.Contains($"{src.DeviceKey}_copy{seq}")) seq++;
                var newKey = $"{src.DeviceKey}_copy{seq}";
                var newName = $"{src.DisplayName} {seq}";

                var clone = new ProcessNodeItem(newKey, newName, src.NodeType,
                    src.CanvasX + 20, src.CanvasY + 20)
                {
                    Width = src.Width,
                    Height = src.Height,
                    CategoryColor = src.CategoryColor,
                };
                _viewModel.Nodes.Add(clone);
            }
            _viewModel.SaveLayout();
            ShowToast($"已粘贴 {_clipboardNodes.Count} 个节点");
            e.Handled = true;
            return;
        }

        // 方向键：微调选中节点位置（Shift = 10px/次，普通 = 1px/次）
        if (_viewModel.SelectedNodes.Count > 0 &&
            (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down))
        {
            // 第一次按下时保存撤销快照（连续按方向键不重复保存）
            if (!_arrowKeyUndoPushed)
            {
                _viewModel.PushUndoSnapshot();
                _arrowKeyUndoPushed = true;
            }

            int step = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? 10 : 1;
            double dx = 0, dy = 0;
            if (e.Key == Key.Left) dx = -step;
            if (e.Key == Key.Right) dx = step;
            if (e.Key == Key.Up) dy = -step;
            if (e.Key == Key.Down) dy = step;

            foreach (var n in _viewModel.SelectedNodes)
            {
                n.CanvasX = Math.Clamp(n.CanvasX + dx, 0, DesignWidth - n.Width);
                n.CanvasY = Math.Clamp(n.CanvasY + dy, 0, DesignHeight - n.Height);
                _viewModel.ShiftPipesForNode(n.DeviceKey, dx, dy);
            }
            e.Handled = true;
            return;
        }

        // 方向键松开时重置标记，下次再按会重新保存快照
        if (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down)
            _arrowKeyUndoPushed = false;

        // Esc：取消多选 或 退出添加管道模式
        if (e.Key == Key.Escape)
        {
            if (_viewModel.IsAddingPipe)
            {
                _viewModel.ToggleAddPipeMode(); // 取消添加管道
                AlignGuideH.Visibility = Visibility.Collapsed;
                AlignGuideV.Visibility = Visibility.Collapsed;
                CoordTip.Visibility = Visibility.Collapsed;
            }
            else if (_viewModel.SelectedNodes.Count > 0)
            {
                foreach (var sel in _viewModel.SelectedNodes)
                    sel.IsSelected = false;
                _viewModel.SelectedNodes.Clear();
            }
            e.Handled = true;
            return;
        }

        // Delete：删除选中的节点
        if (e.Key == Key.Delete && _viewModel.SelectedNodes.Count > 0)
        {
            var count = _viewModel.SelectedNodes.Count;
            var confirm = MessageBox.Show(
                $"确认删除选中的 {count} 个节点？",
                "删除节点", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.OK) return;

            _viewModel.PushUndoSnapshot();
            foreach (var sel in _viewModel.SelectedNodes.ToList())
                _viewModel.RemoveNode(sel);
            _viewModel.SelectedNodes.Clear();
            e.Handled = true;
            return;
        }
    }

    private void Canvas_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 非编辑模式：右键节点弹出详情浮窗
        if (!_viewModel.IsEditMode)
        {
            var node = FindNodeAt((DependencyObject)e.OriginalSource);
            if (node is not null)
            {
                ShowNodeDetailPopup(node, e.GetPosition(this));
                e.Handled = true;
            }
            return;
        }

        // 编辑模式：右键节点弹出操作菜单
        var node2 = FindNodeAt((DependencyObject)e.OriginalSource);
        if (node2 is not null)
        {
            ShowNodeContextMenu(node2);
            e.Handled = true;
            return;
        }

        var pipe = FindPipeAt((DependencyObject)e.OriginalSource);
        if (pipe is not null)
        {
            ShowPipeContextMenu(pipe, e.GetPosition(this));
            e.Handled = true;
        }
    }

    /// <summary>查看模式下右键节点弹出设备详情浮窗。</summary>
    private void ShowNodeDetailPopup(ProcessNodeItem node, Point screenPos)
    {
        // 构建详情内容
        var panel = new StackPanel { Margin = new Thickness(0) };

        // 标题：设备名 + 类型
        panel.Children.Add(new TextBlock
        {
            Text = node.DisplayName,
            FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            Margin = new Thickness(0, 0, 0, 6),
        });

        var typeText = new TextBlock
        {
            FontSize = 11,
            Foreground = (Brush)FindResource("TextDisabledBrush"),
            Margin = new Thickness(0, 0, 0, 8),
        };
        typeText.Inlines.Add($"类型: {node.NodeType}  |  键: {node.DeviceKey}");
        panel.Children.Add(typeText);

        // 分隔线
        panel.Children.Add(new Border
        {
            Height = 1, Background = (Brush)FindResource("StrokeBrush"),
            Margin = new Thickness(0, 0, 0, 6),
        });

        // 状态行
        var statusColor = node.IsFault ? "StatusBadBrush" :
                          node.IsRunning ? "StatusGoodBrush" : "TextSecondaryBrush";
        var statusPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        statusPanel.Children.Add(new Ellipse
        {
            Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0),
            Fill = (Brush)FindResource(statusColor),
            VerticalAlignment = VerticalAlignment.Center,
        });
        statusPanel.Children.Add(new TextBlock
        {
            Text = $"状态: {node.StatusText}",
            FontSize = 12,
            Foreground = (Brush)FindResource(statusColor),
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(statusPanel);

        // 指标行
        foreach (var row in node.Rows)
        {
            foreach (var cell in row.Cells)
            {
                if (cell is null || cell.Var is null) continue;
                var label = cell.Label ?? "";
                var val = cell.Var.DisplayValue ?? "—";
                var unit = cell.Unit ?? "";
                var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
                rowPanel.Children.Add(new TextBlock
                {
                    Text = $"{label}: ",
                    FontSize = 11,
                    Foreground = (Brush)FindResource("TextDisabledBrush"),
                });
                rowPanel.Children.Add(new TextBlock
                {
                    Text = $"{val} {unit}",
                    FontSize = 12, FontFamily = new FontFamily("Consolas"),
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                });
                panel.Children.Add(rowPanel);
            }
        }

        // 阀门信号
        if (node.HasValveGlyph)
        {
            panel.Children.Add(new Border
            {
                Height = 1, Background = (Brush)FindResource("StrokeBrush"),
                Margin = new Thickness(0, 6, 0, 6),
            });
            panel.Children.Add(MakeDetailRow("开到位", node.ValveOpenSignal));
            panel.Children.Add(MakeDetailRow("关到位", node.ValveCloseSignal));
            panel.Children.Add(MakeDetailRow("屏蔽", node.ValveShieldSignal));
            panel.Children.Add(MakeDetailRow("输出", node.ValveOutputSignal));
        }

        // 浮窗内容容器
        var popupContent = new Border
        {
            Background = (Brush)FindResource("CardBackgroundBrush"),
            BorderBrush = (Brush)FindResource("StrokeStrongBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14),
            MaxWidth = 260,
            Child = panel,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black, BlurRadius = 16, ShadowDepth = 2, Opacity = 0.15,
            },
        };

        // 弹出浮窗（点击外部自动关闭）
        var pop = new Popup
        {
            Child = popupContent,
            Placement = PlacementMode.MousePoint,
            StaysOpen = false,
            AllowsTransparency = true,
            IsOpen = true,
        };
        pop.Closed += (_, _) => { /* Popup 自动从视觉树移除 */ };
    }

    /// <summary>构造一行信号详情（标签 + 值）。</summary>
    private StackPanel MakeDetailRow(string label, PlcHmi.Framework.Runtime.LiveVariable? var)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        sp.Children.Add(new TextBlock
        {
            Text = $"{label}: ",
            FontSize = 11,
            Foreground = (Brush)FindResource("TextDisabledBrush"),
        });
        sp.Children.Add(new TextBlock
        {
            Text = var?.BoolValue == true ? "✓" : "✗",
            FontSize = 12,
            Foreground = var?.BoolValue == true ?
                (Brush)FindResource("StatusGoodBrush") :
                (Brush)FindResource("TextDisabledBrush"),
        });
        return sp;
    }

    /// <summary>节点右键菜单：统一同类尺寸 + 多选对齐。</summary>
    private void ShowNodeContextMenu(ProcessNodeItem node)
    {
        var menu = new ContextMenu();

        // === 对齐操作（需多选 >= 2 才有意义）===
        if (_viewModel.SelectedNodes.Count >= 2)
        {
            var selected = _viewModel.SelectedNodes.ToList();

            // 水平对齐（让节点排成同一水平线，操作 Y 坐标）
            var alignTop = MakeAlignItem("顶部对齐", selected, n => n.CanvasY,
                (n, v) => n.CanvasY = v, useMax: false);
            var alignHCenter = MakeAlignItem("水平居中", selected,
                n => n.CanvasY + n.Height / 2,
                (n, v) => n.CanvasY = v - n.Height / 2, useMax: false);
            var alignBottom = MakeAlignItem("底部对齐", selected,
                n => n.CanvasY + n.Height,
                (n, v) => n.CanvasY = v - n.Height, useMax: true);

            // 垂直对齐（让节点排成同一垂直线，操作 X 坐标）
            var alignLeft = MakeAlignItem("左对齐", selected, n => n.CanvasX,
                (n, v) => n.CanvasX = v, useMax: false);
            var alignVCenter = MakeAlignItem("垂直居中", selected,
                n => n.CanvasX + n.Width / 2,
                (n, v) => n.CanvasX = v - n.Width / 2, useMax: false);
            var alignRight = MakeAlignItem("右对齐", selected,
                n => n.CanvasX + n.Width,
                (n, v) => n.CanvasX = v - n.Width, useMax: true);

            menu.Items.Add(alignTop);
            menu.Items.Add(alignHCenter);
            menu.Items.Add(alignBottom);
            menu.Items.Add(new Separator());
            menu.Items.Add(alignLeft);
            menu.Items.Add(alignVCenter);
            menu.Items.Add(alignRight);
            menu.Items.Add(new Separator());

            // === 等距分布（需多选 >= 3 才有意义）===
            if (_viewModel.SelectedNodes.Count >= 3)
            {
                var distH = new MenuItem { Header = "水平等距" };
                distH.Click += (_, _) =>
                {
                    _viewModel.PushUndoSnapshot();
                    // 第一个卡片右端到最后一个卡片左端之间的空间，中间卡片等间隙排列
                    var first = selected[0];
                    var last = selected[^1];
                    var availSpace = last.CanvasX - (first.CanvasX + first.Width);
                    // 减去中间卡片自身宽度，剩余空间平分给 N-1 个间隙
                    double middleWidth = 0;
                    for (int i = 1; i < selected.Count - 1; i++)
                        middleWidth += selected[i].Width;
                    var gap = (availSpace - middleWidth) / (selected.Count - 1);
                    var cursor = first.CanvasX + first.Width;
                    for (int i = 1; i < selected.Count - 1; i++)
                    {
                        cursor += gap;
                        selected[i].CanvasX = cursor;
                        cursor += selected[i].Width;
                    }
                    _viewModel.SaveLayout();
                };
                distH.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

                var distV = new MenuItem { Header = "垂直等距" };
                distV.Click += (_, _) =>
                {
                    _viewModel.PushUndoSnapshot();
                    // 第一个卡片底端到最后一个卡片顶端之间的空间，中间卡片等间隙排列
                    var first = selected[0];
                    var last = selected[^1];
                    var availSpace = last.CanvasY - (first.CanvasY + first.Height);
                    double middleHeight = 0;
                    for (int i = 1; i < selected.Count - 1; i++)
                        middleHeight += selected[i].Height;
                    var gap = (availSpace - middleHeight) / (selected.Count - 1);
                    var cursor = first.CanvasY + first.Height;
                    for (int i = 1; i < selected.Count - 1; i++)
                    {
                        cursor += gap;
                        selected[i].CanvasY = cursor;
                        cursor += selected[i].Height;
                    }
                    _viewModel.SaveLayout();
                };
                distV.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

                menu.Items.Add(distH);
                menu.Items.Add(distV);
                menu.Items.Add(new Separator());
            }
        }

        // === 统一同类尺寸 ===
        var sameTypeNodes = _viewModel.Nodes
            .Where(n => n.NodeType == node.NodeType)
            .ToList();
        var unifyItem = new MenuItem
        {
            Header = sameTypeNodes.Count > 1
                ? $"统一同类尺寸（{sameTypeNodes.Count}个{node.NodeType}）"
                : "统一同类尺寸"
        };
        unifyItem.Click += (_, _) =>
        {
            _viewModel.PushUndoSnapshot();
            foreach (var n in sameTypeNodes)
            {
                n.Width = node.Width;
                n.Height = node.Height;
            }
            _viewModel.SaveLayout();
        };
        unifyItem.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        menu.Items.Add(unifyItem);

        // === 删除节点 ===
        var deleteItem = new MenuItem { Header = "删除节点" };
        deleteItem.SetResourceReference(ForegroundProperty, "StatusBadBrush");
        deleteItem.Click += (_, _) =>
        {
            // 如果是多选操作，一起删除所有选中节点
            if (_viewModel.SelectedNodes.Count >= 2)
            {
                var count = _viewModel.SelectedNodes.Count;
                var confirm = MessageBox.Show($"确认删除选中的 {count} 个节点？",
                    "删除节点", MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (confirm != MessageBoxResult.OK) return;

                _viewModel.PushUndoSnapshot();
                foreach (var sel in _viewModel.SelectedNodes.ToList())
                    _viewModel.RemoveNode(sel);
                _viewModel.SelectedNodes.Clear();
            }
            else
            {
                var confirm = MessageBox.Show($"确认删除节点「{node.DisplayName}」？",
                    "删除节点", MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (confirm != MessageBoxResult.OK) return;

                _viewModel.RemoveNode(node);
            }
        };
        deleteItem.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        menu.Items.Add(new Separator());
        menu.Items.Add(deleteItem);
        menu.IsOpen = true;
    }

    /// <summary>创建一个对齐菜单项：根据选择器计算目标值，统一应用到所有选中节点。</summary>
    private MenuItem MakeAlignItem(
        string title,
        List<ProcessNodeItem> nodes,
        Func<ProcessNodeItem, double> selector,
        Action<ProcessNodeItem, double> setter,
        bool useMax)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) =>
        {
            _viewModel.PushUndoSnapshot();
            // 以第一个选中的节点为基准
            var target = selector(nodes[0]);
            foreach (var n in nodes)
                setter(n, target);
            _viewModel.SaveLayout();
        };
        item.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");
        return item;
    }

    /// <summary>管道右键菜单：切换线型 / 流动 / 删除。</summary>
    private void ShowPipeContextMenu(ProcessPipeItem pipe, Point screenPos)
    {
        var menu = new ContextMenu();

        // 切换实线/虚线
        var dashItem = new MenuItem { Header = pipe.IsDashed ? "切换为实线" : "切换为虚线" };
        dashItem.Click += (_, _) =>
        {
            pipe.IsDashed = !pipe.IsDashed;
            _viewModel.SaveLayout();
        };
        dashItem.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        // 方向箭头：循环切换 无→终点→起点→双端→无
        var arrowLabel = (pipe.ShowArrow, pipe.ShowArrowAtStart) switch
        {
            (false, false) => "方向箭头: 无 → 终点",
            (true, false)  => "方向箭头: 终点 → 起点",
            (false, true)  => "方向箭头: 起点 → 双端",
            (true, true)   => "方向箭头: 双端 → 无",
        };
        var arrowItem = new MenuItem { Header = arrowLabel };
        arrowItem.Click += (_, _) =>
        {
            // 循环状态机
            if (!pipe.ShowArrow && !pipe.ShowArrowAtStart)
            {
                pipe.ShowArrow = true; pipe.ShowArrowAtStart = false;       // 无 → 终点
            }
            else if (pipe.ShowArrow && !pipe.ShowArrowAtStart)
            {
                pipe.ShowArrow = false; pipe.ShowArrowAtStart = true;       // 终点 → 起点
            }
            else if (!pipe.ShowArrow && pipe.ShowArrowAtStart)
            {
                pipe.ShowArrow = true; pipe.ShowArrowAtStart = true;       // 起点 → 双端
            }
            else
            {
                pipe.ShowArrow = false; pipe.ShowArrowAtStart = false;     // 双端 → 无
            }
            _viewModel.SaveLayout();
        };
        arrowItem.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        // 添加拐弯（子菜单选择方向）
        var addWaypointItem = new MenuItem { Header = "添加拐弯" };

        // 判断最后一段是否还能加 L 弯（不在同一轴上）
        var fromX = pipe.Waypoints.Count > 0 ? pipe.Waypoints[^1].X : pipe.StartX;
        var fromY = pipe.Waypoints.Count > 0 ? pipe.Waypoints[^1].Y : pipe.StartY;
        bool canAddBend = Math.Abs(fromX - pipe.EndX) > 1 && Math.Abs(fromY - pipe.EndY) > 1;

        var bendHV = new MenuItem { Header = "先水平后垂直", IsEnabled = canAddBend };
        bendHV.Click += (_, _) =>
        {
            var fx = pipe.Waypoints.Count > 0 ? pipe.Waypoints[^1].X : pipe.StartX;
            var fy = pipe.Waypoints.Count > 0 ? pipe.Waypoints[^1].Y : pipe.StartY;
            if (Math.Abs(fx - pipe.EndX) > 1 && Math.Abs(fy - pipe.EndY) > 1)
            {
                pipe.Waypoints.Add(new PipeWaypoint(pipe.EndX, fy));
                _viewModel.SaveLayout();
            }
        };
        bendHV.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        var bendVH = new MenuItem { Header = "先垂直后水平", IsEnabled = canAddBend };
        bendVH.Click += (_, _) =>
        {
            var fx = pipe.Waypoints.Count > 0 ? pipe.Waypoints[^1].X : pipe.StartX;
            var fy = pipe.Waypoints.Count > 0 ? pipe.Waypoints[^1].Y : pipe.StartY;
            if (Math.Abs(fx - pipe.EndX) > 1 && Math.Abs(fy - pipe.EndY) > 1)
            {
                pipe.Waypoints.Add(new PipeWaypoint(fx, pipe.EndY));
                _viewModel.SaveLayout();
            }
        };
        bendVH.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        // Z型避让弯：适用于水平/垂直对齐的两点，中点处凸起绕过中间障碍
        bool isHorzAligned = Math.Abs(pipe.StartY - pipe.EndY) < 2;
        bool isVertAligned = Math.Abs(pipe.StartX - pipe.EndX) < 2;
        var bendZ = new MenuItem { Header = "Z型避让弯" };
        bendZ.Click += (_, _) =>
        {
            const double zOffset = 40;

            if (Math.Abs(pipe.StartY - pipe.EndY) < 2)
            {
                // 水平对齐 → 桥型 Z 弯（端点不动，中间拱起）
                // (SX,SY) → (SX, SY-off) → (EX, SY-off) → (EX,SY)
                pipe.Waypoints.Clear();
                pipe.Waypoints.Add(new PipeWaypoint(pipe.StartX, pipe.StartY - zOffset));
                pipe.Waypoints.Add(new PipeWaypoint(pipe.EndX, pipe.StartY - zOffset));
            }
            else if (Math.Abs(pipe.StartX - pipe.EndX) < 2)
            {
                // 垂直对齐 → 桥型 Z 弯（端点不动，中间侧移）
                pipe.Waypoints.Clear();
                pipe.Waypoints.Add(new PipeWaypoint(pipe.StartX - zOffset, pipe.StartY));
                pipe.Waypoints.Add(new PipeWaypoint(pipe.StartX - zOffset, pipe.EndY));
            }
            else
            {
                // 非对齐 → 标准 Z 弯：中间垂直/水平段连接两端
                // 先水平到中点，再垂直到终点Y，再水平到终点
                var midX = (pipe.StartX + pipe.EndX) / 2;
                pipe.Waypoints.Clear();
                pipe.Waypoints.Add(new PipeWaypoint(midX, pipe.StartY));
                pipe.Waypoints.Add(new PipeWaypoint(midX, pipe.EndY));
            }
            _viewModel.SaveLayout();
        };
        bendZ.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        // 龙门避让弯：起点和终点都不动，中间升起倒 U 形（□）跨过障碍
        var bendGantry = new MenuItem { Header = "龙门避让弯", IsEnabled = isHorzAligned || isVertAligned };
        bendGantry.Click += (_, _) =>
        {
            // 弹对话框让用户输入龙门高度（正值=向上/向左，负值=向下/向右）
            var input = SimpleInputDialog.Show("龙门避让弯", "龙门高度（像素，负值反向）", "40");
            if (!double.TryParse(input, out double gantryOffset) || gantryOffset == 0)
                return;

            if (Math.Abs(pipe.StartY - pipe.EndY) < 2)
            {
                // 水平对齐 → 垂直龙门弯
                pipe.Waypoints.Clear();
                var topY = pipe.StartY - gantryOffset;
                pipe.Waypoints.Add(new PipeWaypoint(pipe.StartX, topY));
                pipe.Waypoints.Add(new PipeWaypoint(pipe.EndX, topY));
            }
            else if (Math.Abs(pipe.StartX - pipe.EndX) < 2)
            {
                // 垂直对齐 → 水平龙门弯
                pipe.Waypoints.Clear();
                var sideX = pipe.StartX - gantryOffset;
                pipe.Waypoints.Add(new PipeWaypoint(sideX, pipe.StartY));
                pipe.Waypoints.Add(new PipeWaypoint(sideX, pipe.EndY));
            }
            _viewModel.SaveLayout();
        };
        bendGantry.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        addWaypointItem.Items.Add(bendHV);
        addWaypointItem.Items.Add(bendVH);
        addWaypointItem.Items.Add(new Separator());
        addWaypointItem.Items.Add(bendZ);
        addWaypointItem.Items.Add(bendGantry);
        addWaypointItem.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        // 两端对齐：对齐中间拐点（≥2个拐点时有效）
        // 水平对齐 = 两个拐点 Y 取平均；垂直对齐 = 两个拐点 X 取平均
        var alignEndpointItem = new MenuItem { Header = "两端对齐" };

        bool hasTwoWaypoints = pipe.Waypoints.Count >= 2;
        bool wpAlreadyHorz = hasTwoWaypoints && Math.Abs(pipe.Waypoints[0].Y - pipe.Waypoints[1].Y) < 1;
        bool wpAlreadyVert = hasTwoWaypoints && Math.Abs(pipe.Waypoints[0].X - pipe.Waypoints[1].X) < 1;

        var alignHorz = new MenuItem { Header = "两端水平对齐", IsEnabled = hasTwoWaypoints && !wpAlreadyHorz };
        alignHorz.Click += (_, _) =>
        {
            if (pipe.Waypoints.Count >= 2)
            {
                var midY = (pipe.Waypoints[0].Y + pipe.Waypoints[1].Y) / 2;
                pipe.Waypoints[0].Y = midY;
                pipe.Waypoints[1].Y = midY;
                _viewModel.SaveLayout();
            }
        };
        alignHorz.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        var alignVert = new MenuItem { Header = "两端垂直对齐", IsEnabled = hasTwoWaypoints && !wpAlreadyVert };
        alignVert.Click += (_, _) =>
        {
            if (pipe.Waypoints.Count >= 2)
            {
                var midX = (pipe.Waypoints[0].X + pipe.Waypoints[1].X) / 2;
                pipe.Waypoints[0].X = midX;
                pipe.Waypoints[1].X = midX;
                _viewModel.SaveLayout();
            }
        };
        alignVert.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        alignEndpointItem.Items.Add(alignHorz);
        alignEndpointItem.Items.Add(alignVert);
        alignEndpointItem.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        // 翻转拐弯方向：仅对 1 个拐点的 L 弯有效，把 (ex,sy) ↔ (sx,ey) 互换
        var flipBendItem = new MenuItem
        {
            Header = "翻转拐弯方向",
            IsEnabled = pipe.Waypoints.Count == 1
        };
        flipBendItem.Click += (_, _) =>
        {
            var wp = pipe.Waypoints[0];
            pipe.Waypoints.Clear();
            // 当前是 (ex, sy) → 翻转为 (sx, ey)；反之亦然
            if (Math.Abs(wp.X - pipe.EndX) < 1)
                pipe.Waypoints.Add(new PipeWaypoint(pipe.StartX, pipe.EndY));  // 先垂直后水平
            else
                pipe.Waypoints.Add(new PipeWaypoint(pipe.EndX, pipe.StartY));  // 先水平后垂直
            _viewModel.SaveLayout();
        };
        flipBendItem.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        // 删除所有拐点（恢复为直线）
        var clearWaypointsItem = new MenuItem
        {
            Header = "删除所有拐点",
            IsEnabled = pipe.Waypoints.Count > 0
        };
        clearWaypointsItem.Click += (_, _) =>
        {
            pipe.Waypoints.Clear();
            _viewModel.SaveLayout();
        };
        clearWaypointsItem.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        // 重新正交布线：清空拐点，按当前起终点重新计算90°路径
        var reRouteItem = new MenuItem { Header = "重新布线（90°）" };
        reRouteItem.Click += (_, _) =>
        {
            ProcessOverviewViewModel.ReRouteOrthogonal(pipe);
            _viewModel.SaveLayout();
        };
        reRouteItem.SetResourceReference(MenuItem.StyleProperty, "DefaultMenuItemStyle");

        // 删除
        var deleteItem = new MenuItem { Header = "删除管道" };
        deleteItem.SetResourceReference(ForegroundProperty, "StatusBadBrush");
        deleteItem.Click += (_, _) =>
        {
            var result = MessageBox.Show($"确认删除管道？", "删除管道",
                MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (result == MessageBoxResult.OK)
                _viewModel.RemovePipe(pipe);
        };

        menu.Items.Add(dashItem);
        menu.Items.Add(arrowItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(addWaypointItem);
        menu.Items.Add(alignEndpointItem);
        menu.Items.Add(flipBendItem);
        menu.Items.Add(clearWaypointsItem);
        menu.Items.Add(reRouteItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(deleteItem);
        menu.IsOpen = true;
    }

    private void Pipe_RightClick(object sender, MouseButtonEventArgs e)
    {
        // 由 Canvas_PreviewMouseRightButtonDown 统一处理
    }

    /// <summary>拐点手柄鼠标按下（由 XAML Ellipse.MouseLeftButtonDown 调用）。</summary>
    private void Waypoint_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // PreviewMouseLeftButtonDown 已统一处理拐点拖拽；此处防止事件下传。
        e.Handled = true;
    }

    // ===== 触摸事件 → 复用鼠标逻辑（单指拖节点/长按）；缩放走加减键/滚轮 =====

    private void Canvas_TouchDown(object sender, TouchEventArgs e)
    {
        var touch = e.GetTouchPoint(ProcessCanvas);
        var pos = touch.Position;

        // 第二根手指落下 → 启动双指缩放
        if (_activeTouchId != -1 && _secondTouchId == -1)
        {
            _secondTouchId = e.TouchDevice.Id;
            _secondTouchDevice = e.TouchDevice;
            _panning = false;   // 停止平移，切换到缩放模式
            var scroll = FindScrollViewer(this);
            var p1 = _firstTouchDevice is not null && scroll is not null
                ? _firstTouchDevice.GetTouchPoint(scroll).Position
                : pos;
            var p2 = scroll is not null ? e.GetTouchPoint(scroll).Position : pos;
            _pinchStartDistance = Math.Max(1, (p2 - p1).Length);
            _pinchStartZoom = _zoom;
            _pinchCenter = new Point((p1.X + p2.X) / 2, (p1.Y + p2.Y) / 2);
            e.Handled = true;
            return;
        }

        // 只跟踪第一根手指
        if (_activeTouchId == -1)
        {
            _activeTouchId = e.TouchDevice.Id;
            _firstTouchDevice = e.TouchDevice;
            var src = (DependencyObject)e.OriginalSource;

            // 非编辑模式：无论空白还是节点都启动平移（防误触：点节点不立即导航）。
            // 命中节点则额外记录，Up 时若位移小走双击判定才导航。
            // 坐标用 ScrollViewer 屏幕系，使拖 1 像素 = 滚 1 像素（跟手）。
            // 走 touch 原生事件，避免 touch→mouse 提升的延迟。
            if (!_viewModel.IsEditMode && src is not Rectangle)
            {
                var scroll = FindScrollViewer(this);
                if (scroll is not null)
                {
                    var p = e.GetTouchPoint(scroll).Position;
                    _panStartPoint = p;
                    _pendingTapStart = p;
                    _pendingTapNode = FindNodeAt(src);   // 命中节点则记录；空白为 null
                    if (FindPipeAt(src) is null)         // 管道留给长按菜单，不启动平移
                    {
                        _panning = true;
                        _panStartOffsetX = scroll.HorizontalOffset;
                        _panStartOffsetY = scroll.VerticalOffset;
                    }
                    e.Handled = true;
                    return;
                }
            }

            HandlePointerDown(pos, src);
            _holdStartPoint = pos;
            _holdSource = src;
            _holdTimer?.Stop();
            _holdTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _holdTimer.Tick += (_, _) =>
            {
                _holdTimer.Stop();
                var pipe = FindPipeAt(_holdSource!);
                if (pipe is not null)
                    Dispatcher.BeginInvoke(() => ShowPipeContextMenu(pipe, _holdStartPoint));
            };
            _holdTimer.Start();
        }
        e.Handled = true;
    }

    private void Canvas_TouchMove(object sender, TouchEventArgs e)
    {
        // 双指缩放：两根手指都在活动时
        if (_secondTouchId != -1 && _firstTouchDevice is not null && _secondTouchDevice is not null
            && (e.TouchDevice.Id == _activeTouchId || e.TouchDevice.Id == _secondTouchId))
        {
            var scroll = FindScrollViewer(this);
            var rel = (IInputElement)(scroll ?? (object)this);
            var p1 = _firstTouchDevice.GetTouchPoint(rel).Position;
            var p2 = _secondTouchDevice.GetTouchPoint(rel).Position;
            var dist = Math.Max(1, (p2 - p1).Length);
            var ratio = dist / _pinchStartDistance;
            var newZoom = Math.Clamp(_pinchStartZoom * ratio, ZoomMin, ZoomMax);
            // 以双指中点为中心缩放
            var center = new Point((p1.X + p2.X) / 2, (p1.Y + p2.Y) / 2);
            SetZoom(newZoom, center);
            e.Handled = true;
            return;
        }

        if (e.TouchDevice.Id != _activeTouchId) return;

        // 画面平移：走 touch 原生事件，不依赖 touch→mouse 提升（提升有几十 ms 延迟，不跟手）
        if (_panning)
        {
            var scroll = FindScrollViewer(this);
            if (scroll is not null)
            {
                var cur = e.GetTouchPoint(scroll).Position;
                scroll.ScrollToHorizontalOffset(_panStartOffsetX - (cur.X - _panStartPoint.X));
                scroll.ScrollToVerticalOffset(_panStartOffsetY - (cur.Y - _panStartPoint.Y));
            }
            e.Handled = true;
            return;
        }

        var pos = e.GetTouchPoint(ProcessCanvas).Position;

        if (_holdTimer?.IsEnabled == true)
        {
            var dx = pos.X - _holdStartPoint.X;
            var dy = pos.Y - _holdStartPoint.Y;
            if (Math.Sqrt(dx * dx + dy * dy) > DragThreshold)
                _holdTimer.Stop();
        }
        HandlePointerMove(pos);
        e.Handled = true;
    }

    private void Canvas_TouchUp(object sender, TouchEventArgs e)
    {
        // 第二根手指抬起 → 结束缩放
        if (e.TouchDevice.Id == _secondTouchId)
        {
            _secondTouchId = -1;
            _secondTouchDevice = null;
            e.Handled = true;
            return;
        }

        if (e.TouchDevice.Id != _activeTouchId) return;

        // 如果双指缩放期间第一根手指抬起，也清理
        if (_secondTouchId != -1)
        {
            _secondTouchId = -1;
            _secondTouchDevice = null;
        }

        if (_panning)
        {
            _panning = false;
            _activeTouchId = -1;
            e.Handled = true;

            var scroll = FindScrollViewer(this);
            var cur = scroll is not null ? e.GetTouchPoint(scroll).Position : _pendingTapStart;

            // 平移结束：若位移很小（实为单击，非拖动）
            if ((cur - _pendingTapStart).Length < DragThreshold)
            {
                if (_pendingTapNode is not null)
                {
                    // 点击了节点 → 走双击导航判定
                    IsDoubleClickNavigate(_pendingTapNode, cur);
                }
                else
                {
                    // 点击了空白 → 走双击自适应判定（触摸屏用手指，放宽到 800ms / 40px）
                    var now = DateTime.Now;
                    var elapsed = (now - _lastClickTime).TotalMilliseconds;
                    var moved = (cur - _lastClickPoint).Length;
                    if (elapsed < 800 && moved < 15)
                    {
                        AutoFit();
                        _lastClickTime = DateTime.MinValue;
                    }
                    else
                    {
                        _lastClickTime = now;
                        _lastClickPoint = cur;
                    }
                }
            }
            _pendingTapNode = null;
            return;
        }

        _holdTimer?.Stop();
        _activeTouchId = -1;
        _firstTouchDevice = null;
        HandlePointerUp();
        e.Handled = true;
    }

    // ===== 节点缩放手柄 =====

    private void ResizeHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_viewModel.IsEditMode) return;
        if (sender is Rectangle rect && rect.Tag is ProcessNodeItem node)
        {
            // 缩放开始前保存撤销快照
            _viewModel.PushUndoSnapshot();
            _resizingNode = node;
            _resizeStartPoint = e.GetPosition(ProcessCanvas);
            _resizeStartW = node.Width;
            _resizeStartH = node.Height;
            rect.CaptureMouse();
            e.Handled = true;  // 阻止触发设备拖拽
        }
    }

    private void ResizeHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (_resizingNode is null || e.LeftButton != MouseButtonState.Pressed) return;

        var pos = e.GetPosition(ProcessCanvas);
        var dx = pos.X - _resizeStartPoint.X;
        var dy = pos.Y - _resizeStartPoint.Y;

        _resizingNode.Width = _resizeStartW + dx;
        _resizingNode.Height = _resizeStartH + dy;
        e.Handled = true;
    }

    private void ResizeHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_resizingNode is not null)
        {
            // 缩放结束后重新吸附关联管道端点 + 自动保存
            _viewModel.ResnapPipesForNode(_resizingNode);
            _viewModel.SaveLayout();
            _resizingNode = null;
            if (sender is Rectangle rect) rect.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    // ===== 缩放 =====

    private void Canvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        // 滚轮缩放以鼠标位置为中心（"跟手"缩放）
        var delta = e.Delta > 0 ? ZoomStep : -ZoomStep;
        var mousePos = e.GetPosition(ProcessCanvas);
        SetZoom(_zoom + delta, mousePos);
        e.Handled = true; // 拦截，阻止 ScrollViewer 自己滚动
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom + ZoomStep);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom - ZoomStep);
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => SetZoom(1.0);
    private void AutoFit_Click(object sender, RoutedEventArgs e) => AutoFit();

    private void SetZoom(double value) => SetZoom(value, new Point(0, 0));

    /// <summary>
    /// 围绕指定中心点（变换后 Canvas 坐标系）缩放，并同步补偿 ScrollViewer 偏移，
    /// 使该中心点在屏幕上的位置缩放前后保持不变（"跟手"）。
    /// </summary>
    /// <remarks>
    /// 几何推导（X 轴为例，Y 对称）：
    ///   中心点变换后坐标 cx_t，逻辑坐标 cx_l = cx_t / oldZoom
    ///   屏幕位置 = cx_t - scrollOffset
    ///   缩放到 newZoom 后变换后坐标 = cx_l * newZoom = cx_t * newZoom / oldZoom
    ///   要求屏幕位置不变：newOffset = oldOffset + cx_t * (newZoom - oldZoom) / oldZoom
    /// 执行顺序：必须先设 Scale（触发 LayoutTransform 重算 ExtentSize），再设 Offset。
    /// </remarks>
    private void SetZoom(double value, Point canvasCenter)
    {
        var oldZoom = _zoom;
        _zoom = Math.Max(ZoomMin, Math.Min(ZoomMax, value));

        var scroll = FindScrollViewer(this);
        if (scroll is null || oldZoom <= 0)
        {
            // 无 ScrollViewer 引用时退化为原行为（按钮缩放场景）
            ZoomTransform.ScaleX = _zoom;
            ZoomTransform.ScaleY = _zoom;
            ZoomLabel.Text = $"{(int)(_zoom * 100)}%";
            return;
        }

        // 记录缩放前的滚动偏移
        var oldOffsetX = scroll.HorizontalOffset;
        var oldOffsetY = scroll.VerticalOffset;

        // 应用新缩放，LayoutTransform 重算 ExtentSize
        ZoomTransform.ScaleX = _zoom;
        ZoomTransform.ScaleY = _zoom;

        // 强制布局刷新，让 ScrollViewer 的 ExtentSize/ScrollableSize 反映新缩放
        scroll.UpdateLayout();

        // 补偿滚动偏移：保持中心点屏幕位置不变
        var newOffsetX = oldOffsetX + canvasCenter.X * (_zoom - oldZoom) / oldZoom;
        var newOffsetY = oldOffsetY + canvasCenter.Y * (_zoom - oldZoom) / oldZoom;
        scroll.ScrollToHorizontalOffset(newOffsetX);
        scroll.ScrollToVerticalOffset(newOffsetY);

        ZoomLabel.Text = $"{(int)(_zoom * 100)}%";
    }

    // ===== 保存布局 =====

    /// <summary>显示 Toast 提示（委托给全局 ToastService）。</summary>
    private static void ShowToast(string message, ToastLevel level = ToastLevel.Info, double duration = 2)
        => ToastService.Show(message, level, duration);

    private void SaveLayout_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SaveLayout())
            ShowToast("布局已保存", ToastLevel.Success);
        else
            ShowToast($"保存失败：{ProcessLayoutService.LastError ?? "未知错误"}", ToastLevel.Error, 4);
    }

    private void PushLayout_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.PushLayoutToClients();
        ShowToast("布局已发送给所有客户端", ToastLevel.Success);
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Undo())
            ShowToast("已撤销", ToastLevel.Info);
        else
            ShowToast("没有可撤销的操作", ToastLevel.Warning);
    }

    // ===== 导出/导入布局 =====

    private async void ExportLayout_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出工艺流程布局",
            Filter = "工艺流程布局文件 (*.json)|*.json",
            FileName = "process-layout.json",
            DefaultExt = ".json",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            // 文件序列化和写入移到后台线程，避免大文件时 UI 冻结
            await Task.Run(() => _viewModel.ExportLayoutCommand.Execute(dlg.FileName));
            MessageBox.Show($"布局已导出到：\n{dlg.FileName}\n\n把这个文件拷给另一台机器，用「导入布局」即可同步。",
                "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ImportLayout_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "导入布局将覆盖当前布局，确定继续吗？", "确认导入",
            MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (result != MessageBoxResult.OK) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入工艺流程布局",
            Filter = "工艺流程布局文件 (*.json)|*.json",
            DefaultExt = ".json",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            // 文件读取和反序列化移到后台线程；Reload 涉及 ObservableCollection 必须在 UI 线程
            await Task.Run(() => _viewModel.ImportLayoutCommand.Execute(dlg.FileName));
            ShowToast("布局已导入并应用", ToastLevel.Success);
        }
        catch (Exception ex)
        {
            ShowToast($"导入失败：{ex.Message}", ToastLevel.Error, 4);
        }
    }

    /// <summary>
    /// 双击节点弹出编辑对话框：修改名称、分类色、显示指标。
    /// 保存后按 NodeType 重建 Rows（行/单元格布局）。
    /// </summary>
    private void ShowNodeEditDialog(ProcessNodeItem node)
    {
        // 从 ViewModel 回调获取该设备的可用变量列表（按 NodeType 过滤）
        var available = _viewModel.AvailableMetricsProvider?.Invoke(node.DeviceKey, node.NodeType) ?? new();
        var currentMetrics = node.Metrics
            .Where(m => m.Var is not null)
            .Select(m => m.Var!.Name)
            .ToList();

        var result = NodeEditDialog.Show(node, available, currentMetrics, allowTypeChange: false);
        if (result is null) return;

        // 1. 更新名称
        if (!string.IsNullOrWhiteSpace(result.DisplayName))
            node.DisplayName = result.DisplayName;

        // 2. 更新颜色
        node.CategoryColor = result.CategoryColor;

        // 3. 重建 Metrics 一维列表（根据勾选状态）
        node.Metrics.Clear();
        foreach (var (varName, label, unit, lv) in result.SelectedMetrics)
        {
            if (lv is not null)
                node.Metrics.Add(new NodeMetric(label, lv, unit));
        }

        // 4. 按勾选结果重建 Rows（保留设备类型的行结构，仅填入勾选的变量；未勾选的格子留空）
        RebuildRowsFromSelection(node, result.SelectedMetrics);

        // 保存布局
        _viewModel.SaveLayout();
    }

    /// <summary>
    /// 根据双击编辑勾选的变量，重建节点的 Rows。
    /// 行结构遵循设备类型规格（罐3行/离心机3行/...），仅当某格对应的变量被勾选时才填入，
    /// 未勾选或无对应变量的格子保持空白。阀门/水箱/Custom 类型走 ProcessNodeBuilder 默认布局。
    /// </summary>
    private void RebuildRowsFromSelection(ProcessNodeItem node,
        List<(string varName, string label, string unit, PlcHmi.Framework.Runtime.LiveVariable? lv)> selected)
    {
        // 简单策略：清空现有 Rows，用 ProcessNodeBuilder 按类型重建默认布局，
        // 然后用勾选结果覆盖：对默认布局中每个有 Var 的单元格，若其变量未勾选则置空。
        // 这样行结构（参与控制/状态机等占位格）保留，只按勾选裁剪数值/状态格。
        var store = node.Metrics
            .Select(m => m.Var)
            .Where(v => v is not null)
            .ToHashSet();
        // 实际上 node.Metrics 已是勾选后的列表，直接用它作为"已选变量"集合
        var selectedVars = selected.Where(s => s.lv is not null).Select(s => s.lv).ToHashSet();

        // 用框架层辅助类按 NodeType 重建（会重新查 Variables）——但这里没有 store 引用。
        // 改为：保留现有 Rows 结构，仅裁剪掉未勾选的变量格。
        foreach (var row in node.Rows)
        {
            for (int i = 0; i < row.Cells.Count; i++)
            {
                var cell = row.Cells[i];
                // StateText/Flag(参与控制占位) 等无 Var 的格子保留
                // 有 Var 但未勾选的格子：置为空 Value 格（显示"—"）
                if (cell.Var is not null && !selectedVars.Contains(cell.Var))
                {
                    row.ReplaceCell(i, new NodeMetric(cell.Label, null, cell.Unit)
                    { Kind = cell.Kind, TrueText = cell.TrueText, FalseText = cell.FalseText });
                }
            }
        }
    }
}

/// <summary>
/// 管道箭头 Converter：根据 StartX/Y/EndX/Y 计算箭头的旋转角度或偏移位置。
/// ConverterParameter: "angle" / "x" / "y"
/// </summary>
public sealed class PipeArrowConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        if (values.Length < 4 || values[0] is not double sx || values[1] is not double sy
            || values[2] is not double ex || values[3] is not double ey)
            return 0.0;

        var dx = ex - sx;
        var dy = ey - sy;
        var angle = Math.Atan2(dy, dx) * 180 / Math.PI;
        var param = parameter?.ToString();

        // 箭头三角形点: (0,-5)(10,0)(0,5)，旋转中心在 (0,0)——三角形垂直中点
        // 退回 7px，箭尖超出终点 3px，管道线被三角形完全覆盖
        var len = Math.Sqrt(dx * dx + dy * dy);
        var backX = len > 0 ? ex - dx / len * 7.5 : ex;
        var backY = len > 0 ? ey - dy / len * 7.5 : ey;

        return param switch
        {
            "angle" => angle,
            "x" => backX,
            "y" => backY,
            _ => 0.0,
        };
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>简单输入对话框。</summary>
internal static class SimpleInputDialog
{
    public static string? Show(string title, string prompt, string defaultValue)
    {
        var window = new Window
        {
            Title = title,
            Width = 360,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
        };

        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(new TextBlock { Text = prompt, FontSize = 13, Margin = new Thickness(0, 0, 0, 8) });

        var textBox = new TextBox { Text = defaultValue, FontSize = 14, Margin = new Thickness(0, 0, 0, 12) };
        stack.Children.Add(textBox);

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var okBtn = new Button { Content = "确定", Width = 80, Height = 30, Margin = new Thickness(4, 0, 0, 0), IsDefault = true };
        var cancelBtn = new Button { Content = "取消", Width = 80, Height = 30, Margin = new Thickness(4, 0, 0, 0), IsCancel = true };
        btnPanel.Children.Add(okBtn);
        btnPanel.Children.Add(cancelBtn);
        stack.Children.Add(btnPanel);
        window.Content = stack;

        string? result = null;
        okBtn.Click += (_, _) => { result = textBox.Text; window.Close(); };
        window.ShowDialog();
        return result;
    }
}