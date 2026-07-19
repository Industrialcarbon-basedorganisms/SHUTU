using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PlcHmi.Framework.UI.Services;

/// <summary>
/// 触摸滚动辅助器：让 <see cref="ScrollViewer"/> 在触摸屏上单指滑动可滚，
/// 绕过 WPF 默认 <see cref="ScrollViewer.PanningMode"/> 被子控件
/// （TextBox/Button/ComboBox 等）吃手势的固有顽疾。
/// </summary>
/// <remarks>
/// <para><b>为什么需要这个，而不是 PanningMode？</b></para>
/// <para>PanningMode 走 WPF manipulation 管线，依赖 Touch 事件冒泡。
/// 但 TextBox/Button 等控件在 TouchDown 时会捕获触摸设备，事件不再冒泡到 ScrollViewer，
/// 导致手指在这些控件上方划不动。本辅助器改用隧道事件 PreviewTouch*（比子控件捕获更早），
/// 并在"判定为滑动"时主动 CaptureTouch 抢回路由权。</para>
/// <para><b>判定逻辑（与手机/平板一致）：</b></para>
/// <list type="bullet">
/// <item>手指按下：只记录起点，不抢事件（让点击/聚焦正常工作）</item>
/// <item>手指移动超过阈值：判定为滑动，CaptureTouch 抢占，开始滚动</item>
/// <item>手指抬起未超阈值：当作点击放行，子控件正常响应</item>
/// </list>
/// <para><b>副作用：</b>TextBox 内多行文本的手指选区拖动会失效（被当作滚动）。
/// 单行输入框不受影响。</para>
/// <para><b>与 PanningMode 的关系：</b>启用本辅助器的 ScrollViewer 必须
/// 同时设 <c>PanningMode="None"</c>，否则两条管线（manipulation + 隧道）同时工作会冲突抖动。</para>
/// </remarks>
public static class TouchScrollHelper
{
    /// <summary>判定滑动的最小移动距离（设备无关像素）。小于此距离视为点击。</summary>
    private const double DragThreshold = 8.0;

    // 每个 ScrollViewer 绑定一份状态（用 ScrollViewer 自身做 key，避免外部字典）
    private static readonly ConditionalWeakTable<ScrollViewer, ScrollState> _states = new();

    /// <summary>
    /// 为指定 ScrollViewer 启用触摸滚动。
    /// 调用方需确保该 ScrollViewer 同时设 <c>PanningMode="None"</c>。
    /// </summary>
    public static void EnableTouchScroll(ScrollViewer scrollViewer)
    {
        // ConditionalWeakTable.GetOrCreateValue 幂等：重复调用不会重复挂事件
        var state = _states.GetOrCreateValue(scrollViewer);

        // 用 flag 防重复挂载（GetOrCreateValue 每次返回同一对象，flag 持久化其上）
        if (state.Hooked) return;
        state.Hooked = true;

        scrollViewer.PreviewTouchDown += OnPreviewTouchDown;
        scrollViewer.PreviewTouchMove += OnPreviewTouchMove;
        scrollViewer.PreviewTouchUp += OnPreviewTouchUp;
    }

    private static void OnPreviewTouchDown(object sender, TouchEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        var state = _states.TryGetValue(sv, out var s) ? s : null;
        if (state is null) return;

        // 只跟踪第一根手指；多指（如双指缩放场景）不参与滚动
        if (state.ActiveId != -1) return;

        var pos = e.GetTouchPoint(sv).Position;
        state.ActiveId = e.TouchDevice.Id;
        state.StartX = pos.X;
        state.StartY = pos.Y;
        state.LastX = pos.X;
        state.LastY = pos.Y;
        state.IsPanning = false;
        // 注意：这里不 CaptureTouch，也不设 Handled=true —— 让点击/聚焦先有机会正常工作
    }

    private static void OnPreviewTouchMove(object sender, TouchEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (!_states.TryGetValue(sv, out var state)) return;
        if (e.TouchDevice.Id != state.ActiveId) return;

        var pos = e.GetTouchPoint(sv).Position;

        // 尚未进入滚动：判断是否越过阈值
        if (!state.IsPanning)
        {
            var dx = pos.X - state.StartX;
            var dy = pos.Y - state.StartY;
            if (dx * dx + dy * dy < DragThreshold * DragThreshold)
                return; // 仍在"可能是点击"区间，放行给子控件

            // 越过阈值 → 判定为滑动，抢占触摸路由
            // CaptureTouch 幂等：已捕获时是 no-op，无需预先判断 Captured
            // （且 TouchDevice.Captured 在无捕获时为 null，不能直接 .Equals）
            state.IsPanning = true;
            sv.CaptureTouch(e.TouchDevice);
        }

        // 滚动：按上一帧到当前的增量平移
        // 增量方向：手指向下滑 → 内容向上移 → VerticalOffset 减小
        var deltaX = pos.X - state.LastX;
        var deltaY = pos.Y - state.LastY;
        state.LastX = pos.X;
        state.LastY = pos.Y;

        sv.ScrollToHorizontalOffset(sv.HorizontalOffset - deltaX);
        sv.ScrollToVerticalOffset(sv.VerticalOffset - deltaY);
        e.Handled = true; // 进入滚动后吃掉事件，避免子控件误触发（如按钮按下后拖出）
    }

    private static void OnPreviewTouchUp(object sender, TouchEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (!_states.TryGetValue(sv, out var state)) return;
        if (e.TouchDevice.Id != state.ActiveId) return;

        // 释放捕获。如果之前正在滚动，吃掉这次 Up（避免触发手指抬起时所在的按钮点击）
        var wasPanning = state.IsPanning;
        if (sv.TouchesCaptured.Contains(e.TouchDevice))
            sv.ReleaseTouchCapture(e.TouchDevice);

        state.ActiveId = -1;
        state.IsPanning = false;

        if (wasPanning) e.Handled = true;
    }

    /// <summary>每个 ScrollViewer 的滚动状态。</summary>
    private sealed class ScrollState
    {
        public bool Hooked;
        public int ActiveId = -1;     // 当前跟踪的触摸设备 Id；-1 = 无
        public double StartX, StartY;  // 按下起点（用于阈值判定）
        public double LastX, LastY;    // 上一帧位置（用于增量计算）
        public bool IsPanning;         // 是否已越过阈值进入滚动
    }
}
