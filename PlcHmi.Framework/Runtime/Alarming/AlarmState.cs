namespace PlcHmi.Framework.Runtime.Alarming;

// ============================================================================
//  报警状态机 —— 描述一条报警事件的当前生命周期阶段。
//
//  状态流转（本批实现的范围）：
//    Active   报警已触发且未恢复（Bool 报警位 false→true 后进入）
//    Cleared  报警已恢复（true→false 后进入）
//
//  预留扩展（后续批次）：
//    Acked    已确认（操作员 Ack 后；需要 Ack 状态机 + UI 交互，本批未实现）
// ============================================================================

/// <summary>报警事件的生命周期状态。</summary>
public enum AlarmState
{
    /// <summary>活跃：报警已触发且尚未恢复。</summary>
    Active = 1,

    /// <summary>已恢复：报警条件解除（下降沿）。</summary>
    Cleared = 2,
}
