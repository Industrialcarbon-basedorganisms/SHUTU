using System.Collections.ObjectModel;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// HMI Unified 与扩展 页面视图模型（操作列表+弹窗模式）。
/// 手册 5.12 / 5.13 / 第 6 章。
/// </summary>
public sealed class HmiUnifiedViewModel : OperationListViewModelBase
{
    public HmiUnifiedViewModel() : this(App.MainVm) { }

    public HmiUnifiedViewModel(MainViewModel main) : base(main)
    {
        // HMI Unified 查询（大多数只需 deviceName）
        foreach (var (title, tool) in new (string, string)[]
        {
            ("Unified 设备信息", "tia_get_hmi_unified_info"),
            ("Unified 报警类/日志", "tia_list_hmi_unified_alarm_classes"),
            ("Unified 数据日志", "tia_list_hmi_unified_data_logs"),
            ("Unified 系统变量", "tia_list_hmi_unified_system_variables"),
            ("Unified 工厂模型", "tia_get_hmi_unified_plant_model"),
            ("Unified 运行时设置", "tia_get_hmi_unified_runtime_settings"),
            ("Unified 脚本动态化", "tia_get_hmi_unified_script_dynamization"),
            ("Unified 日志变量标签", "tia_list_hmi_unified_logging_tags"),
            ("Unified 模拟量报警", "tia_list_hmi_unified_analog_alarms"),
            ("Unified 离散报警", "tia_list_hmi_unified_discrete_alarms"),
        })
        {
            var t = tool;
            Operations.Add(new OperationItem
            {
                Title = title, Group = "HMI Unified",
                Description = "查询 HMI Unified 设备配置（需 WinCC Unified 选件包）",
                BuildFields = () => new() { Txt("设备名", "deviceName", "留空枚举所有 HMI 设备") },
                BuildRequest = d => (t, new() { ["deviceName"] = N(d.GetValueOrDefault("deviceName")) }, title),
            });
        }

        // HMI 经典扩展
        foreach (var (title, tool) in new (string, string)[]
        {
            ("HMI 连接列表", "tia_list_hmi_connections"),
            ("HMI 周期列表", "tia_list_hmi_cycles"),
            ("HMI 文本列表", "tia_list_hmi_textlists"),
            ("HMI 图形列表", "tia_list_hmi_graphic_lists"),
            ("HMI VB 脚本", "tia_list_hmi_vb_scripts"),
        })
        {
            var t = tool;
            Operations.Add(new OperationItem
            {
                Title = title, Group = "HMI 经典扩展",
                Description = "查询 HMI 经典设备的扩展数据",
                BuildFields = () => new() { Txt("设备名", "deviceName", "留空枚举所有 HMI 设备") },
                BuildRequest = d => (t, new() { ["deviceName"] = N(d.GetValueOrDefault("deviceName")) }, title),
            });
        }

        // 操作
        Operations.Add(new OperationItem { Title = "导入 HMI 画面", Group = "操作",
            Description = "从 XML 导入 HMI 画面",
            BuildFields = () => new() { Txt("XML 文件路径", "filePath", required: true), Txt("设备名", "deviceName", "留空取第一个") },
            BuildRequest = d => ("tia_import_hmi_screen", new() { ["filePath"] = d.GetValueOrDefault("filePath"), ["deviceName"] = N(d.GetValueOrDefault("deviceName")) }, "导入 HMI 画面") });
        Operations.Add(new OperationItem { Title = "创建 HMI 变量组", Group = "操作",
            Description = "在 HMI 变量表中创建变量组",
            BuildFields = () => new() { Txt("变量组名", "groupName", required: true), Txt("设备名", "deviceName", "留空取第一个") },
            BuildRequest = d => ("tia_create_hmi_tag_group", new() { ["groupName"] = d.GetValueOrDefault("groupName"), ["deviceName"] = N(d.GetValueOrDefault("deviceName")) }, "创建 HMI 变量组") });

        InitOperations();
    }

    public override List<string> GroupOrder => new() { "HMI Unified", "HMI 经典扩展", "操作" };

    protected override string InitialResult =>
        "HMI Unified 与扩展操作中心。点击上方按钮执行操作。\n\n"
        + "· HMI Unified：设备信息/报警/日志/系统变量/工厂模型/运行时设置/脚本动态化/日志变量标签（手册 5.13）\n"
        + "· HMI 经典扩展：连接/周期/文本列表/图形列表/VB脚本（手册 5.12）\n"
        + "· 操作：画面导入、变量组创建\n\n注意：HMI Unified 功能需 WinCC Unified 选件包。";
}
