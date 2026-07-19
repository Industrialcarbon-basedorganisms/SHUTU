using PlcHmi.Framework.Runtime;
using PlcHmi.Framework.UI.Models;

namespace PlcHmi.Framework.UI.Services;

/// <summary>
/// 按设备类型构建 ProcessNodeItem 的 Rows（行/单元格布局）。
/// 宿主（客户端/服务端 MainViewModel）调用 <see cref="FillRows"/> 把规格定义的
/// 行布局填到节点上，变量找不到的格子留空（Var=null），XAML 显示 "—"。
/// 阀门节点由 <see cref="FillValveRows"/> 单独构建。
/// </summary>
public static class ProcessNodeBuilder
{
    // ---- 罐子行/列的标签与单位常量（便于双击编辑回填时复用） ----
    public const string TankWeightVar = "重量";
    public const string TankPressureVar = "转换后的工程值";
    public const string TankTempVar = "温度";
    public const string TankSpeedVar = "搅拌机转速";

    // ---- 离心机变量名 ----
    public const string CentOilPumpVar = "卧螺油泵运行";
    public const string CentMainRunVar = "卧螺主机运行信号";
    public const string CentAuxRunVar = "卧螺辅机运行";
    public const string CentMainFreqVar = "卧螺主机实际频率";
    public const string CentAuxFreqVar = "卧螺辅机实际频率";

    // ---- 混合机变量名 ----
    public const string MixTotalWeightVar = "总重量";
    public const string MixSolidWeightVar = "固料重量";
    public const string MixBufferWeightVar = "buffer重量";

    /// <summary>
    /// 按设备类型填 Rows（卡片主渲染源）。同时同步 Metrics 一维列表（供双击编辑/持久化）。
    /// </summary>
    public static void FillRows(ProcessNodeItem node, VariableStore store)
    {
        switch (node.NodeType)
        {
            case "Source":
            case "Transfer":
            case "Receiver":
                FillTankRows(node, store);
                break;
            case "Centrifuge":
                FillCentrifugeRows(node, store);
                break;
            case "MixTank":
                FillMixTankRows(node, store);
                break;
            case "WaterTank":
                FillWaterTankRows(node, store);
                break;
            case "CheckValve":
            case "HubValve":
                // 阀门需要 hostKey/instance，由 FillValveRows 单独处理；这里不填
                break;
            default:
                // Custom 等无固定布局的节点：不填 Rows（保留空）
                break;
        }
    }

    /// <summary>罐子（Source/Transfer/Receiver）— 3 行。</summary>
    private static void FillTankRows(ProcessNodeItem node, VariableStore store)
    {
        var dk = node.DeviceKey;
        // 行1：参与控制（占位） ‖ 状态机状态（绑定节点 StatusText）
        var row1 = new NodeRow(
            new NodeMetric("参与控制", null, "") { Kind = NodeMetricKind.Flag, TrueText = "参与", FalseText = "—" },
            MakeStateCell(node, "状态"));
        // 行2：重量 ‖ 压力（单字标签，紧凑显示）
        var row2 = new NodeRow(
            MakeValue(dk, store, TankWeightVar, "重", "kg"),
            MakeValue(dk, store, TankPressureVar, "压", "bar"));
        // 行3：温度 ‖ 转速
        var row3 = new NodeRow(
            MakeValue(dk, store, TankTempVar, "温", "°C"),
            MakeValue(dk, store, TankSpeedVar, "速", "rpm"));

        AssignRows(node, row1, row2, row3);
    }

    /// <summary>离心机 — 3 行。
    /// 行1：油泵/主机/辅机启停指示灯（三格 Led）；
    /// 行2：主机频率（设定占位 + 实际）；
    /// 行3：辅机频率（设定占位 + 实际）。
    /// </summary>
    private static void FillCentrifugeRows(ProcessNodeItem node, VariableStore store)
    {
        var dk = node.DeviceKey;
        // 行1：油泵 ‖ 主机 ‖ 辅机（三格 Led，绿灯=运行/灰灯=停止）
        var row1 = new NodeRow(
            MakeLed(dk, store, CentOilPumpVar, "油泵"),
            MakeLed(dk, store, CentMainRunVar, "主机"),
            MakeLed(dk, store, CentAuxRunVar, "辅机"));
        // 行2：主机频率（设定占位 + 实际），标签用"主设/主实"缩短
        var row2 = new NodeRow(
            new NodeMetric("主设", null, "Hz") { Kind = NodeMetricKind.Value },
            new NodeMetric("主实", store.Get($"{dk}.{CentMainFreqVar}"), "Hz") { Kind = NodeMetricKind.Value });
        // 行3：辅机频率（设定占位 + 实际）
        var row3 = new NodeRow(
            new NodeMetric("辅设", null, "Hz") { Kind = NodeMetricKind.Value },
            new NodeMetric("辅实", store.Get($"{dk}.{CentAuxFreqVar}"), "Hz") { Kind = NodeMetricKind.Value });

        AssignRows(node, row1, row2, row3);
    }

    /// <summary>混合机 — 3 行。</summary>
    private static void FillMixTankRows(ProcessNodeItem node, VariableStore store)
    {
        var dk = node.DeviceKey;
        // 行1：参与控制（占位） ‖ 状态机状态
        var row1 = new NodeRow(
            new NodeMetric("参与控制", null, "") { Kind = NodeMetricKind.Flag, TrueText = "参与", FalseText = "—" },
            MakeStateCell(node, "状态"));
        // 行2：来料流量（占位） ‖ 总重量
        var row2 = new NodeRow(
            new NodeMetric("流量", null, "") { Kind = NodeMetricKind.Value },
            MakeValue(dk, store, MixTotalWeightVar, "总重", "kg"));
        // 行3：固料重量 ‖ BF液重量（buffer重量）
        var row3 = new NodeRow(
            MakeValue(dk, store, MixSolidWeightVar, "固料", "kg"),
            MakeValue(dk, store, MixBufferWeightVar, "BF液", "kg"));

        AssignRows(node, row1, row2, row3);
    }

    /// <summary>水箱 — 1 行（液位占位，待 PLC 补变量）。</summary>
    private static void FillWaterTankRows(ProcessNodeItem node, VariableStore store)
    {
        var row1 = new NodeRow(
            new NodeMetric("液位", null, "") { Kind = NodeMetricKind.Value });
        AssignRows(node, row1);
    }

    /// <summary>
    /// 阀门节点：设置信号变量供 XAML 阀门图形渲染（不填 Rows）。
    /// 变量 key 形如 {hostKey}.{instance}.{varName}（如 TankA.6#阀.阀门输出）。
    /// </summary>
    /// <param name="hasFeedback">true=带反馈(CheckValve);false=不带反馈(HubValve)。</param>
    public static void FillValveRows(ProcessNodeItem node, VariableStore store,
        string hostKey, string instance, bool hasFeedback)
    {
        string K(string varName) => $"{hostKey}.{instance}.{varName}";
        if (hasFeedback)
        {
            node.ValveOpenSignal = store.Get(K("开到位信号"));
            node.ValveCloseSignal = store.Get(K("关到位信号"));
        }
        node.ValveShieldSignal = store.Get(K("屏蔽信号"));
        node.ValveOutputSignal = store.Get(K("阀门输出"));
    }

    // ---- 单元格工厂 ----
    // 契约：VariableStore.Get(key) 找不到或 key 为 null 时返回 null（不抛异常）。
    // 因此所有工厂方法在变量缺失时返回 Var=null 的占位格，XAML 显示 "—"。

    /// <summary>数值型单元格（找不到变量返回 Var=null 的占位格）。</summary>
    private static NodeMetric MakeValue(string deviceKey, VariableStore store,
        string varName, string label, string unit)
        => new(label, store.Get($"{deviceKey}.{varName}"), unit);

    /// <summary>运行状态开关量单元格（油泵/主机/辅机运行）。</summary>
    private static NodeMetric MakeStatus(string deviceKey, VariableStore store,
        string varName, string label)
        => new(label, store.Get($"{deviceKey}.{varName}"), "")
        { Kind = NodeMetricKind.Status, TrueText = "运行", FalseText = "停止" };

    /// <summary>纯指示灯单元格（灯 + 标签，无两态文字）。离心机油泵/主机/辅机启停用。</summary>
    private static NodeMetric MakeLed(string deviceKey, VariableStore store,
        string varName, string label)
        => new(label, store.Get($"{deviceKey}.{varName}"), "")
        { Kind = NodeMetricKind.Led };

    /// <summary>状态机文本单元格：绑定父节点 StatusText（通过 BindTextSource 动态拉取）。</summary>
    private static NodeMetric MakeStateCell(ProcessNodeItem node, string label)
    {
        var m = new NodeMetric(label, null, "") { Kind = NodeMetricKind.StateText };
        m.BindTextSource(node, () => node.StatusText);
        return m;
    }

    /// <summary>把给定行赋给 node.Rows，并同步展平到 node.Metrics（供双击编辑/持久化）。</summary>
    private static void AssignRows(ProcessNodeItem node, params NodeRow[] rows)
    {
        ClearRows(node);
        foreach (var r in rows)
        {
            node.Rows.Add(r);
            // 同步 Metrics（排除 StateText 占位格，它无 Var 不适合一维持久化）
            foreach (var c in r.Cells)
                if (c.Kind != NodeMetricKind.StateText)
                    node.Metrics.Add(c);
        }
    }

    /// <summary>清空 Rows 及其单元格资源（Dispose StateText 订阅）。</summary>
    public static void ClearRows(ProcessNodeItem node)
    {
        foreach (var r in node.Rows)
            foreach (var c in r.Cells)
                c.Dispose();
        node.Rows.Clear();
        node.Metrics.Clear();
    }
}
