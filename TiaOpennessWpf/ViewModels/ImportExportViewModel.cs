using System.Collections.ObjectModel;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 导入导出中心 页面视图模型（操作列表+弹窗模式）。
/// 手册第 6 章。修复了旧版的死字段(CaxScope)和系统诊断路径 bug。
/// </summary>
public sealed class ImportExportViewModel : OperationListViewModelBase
{
    public ImportExportViewModel() : this(App.MainVm) { }

    public ImportExportViewModel(MainViewModel main) : base(main)
    {
        var caxOpts = new ObservableCollection<string> { "moveToParkingLot", "overwriteTiaDevice", "retainTiaDevice" };
        var hmiTypes = new ObservableCollection<string> { "tagTable", "textList", "graphicList", "connection", "cycle", "screen", "vbScript" };
        var alarmModes = new ObservableCollection<string> { "list", "instance" };

        // CAx/AML
        Operations.Add(new OperationItem { Title = "导出 CAx/AML(项目)", Group = "硬件 CAx/AML", NeedDialog = true,
            Description = "导出整个项目的硬件组态为 AML 文件",
            BuildFields = () => new() { Txt("导出目录", "exportPath", "留空用默认目录") },
            BuildRequest = d => ("tia_export_cax", new() { ["scope"] = "project", ["exportPath"] = N(d.GetValueOrDefault("exportPath")) }, "导出 CAx(项目)") });
        Operations.Add(new OperationItem { Title = "导出 CAx/AML(设备)", Group = "硬件 CAx/AML",
            Description = "导出单个设备的硬件组态为 AML 文件",
            BuildFields = () => new() { Cbo("设备名", "deviceName", main.HardwareVm.Devices), Txt("导出目录", "exportPath", "留空用默认目录") },
            BuildRequest = d => ("tia_export_cax", new() { ["scope"] = "device", ["deviceName"] = N(d.GetValueOrDefault("deviceName")), ["exportPath"] = N(d.GetValueOrDefault("exportPath")) }, "导出 CAx(设备)") });
        Operations.Add(new OperationItem { Title = "导入 CAx/AML", Group = "硬件 CAx/AML",
            Description = "从 AML 文件导入硬件组态数据",
            BuildFields = () => new() { Txt("AML 文件路径", "filePath", required: true), Cbo("导入选项", "importOption", caxOpts) },
            BuildRequest = d => ("tia_import_cax", new() { ["filePath"] = d.GetValueOrDefault("filePath"), ["importOption"] = d.GetValueOrDefault("importOption") ?? "moveToParkingLot" }, "导入 CAx/AML") });

        // PLC 块/UDT/变量表
        Operations.Add(new OperationItem { Title = "导出块到文件", Group = "PLC 数据",
            Description = "导出指定块的 XML 源文件",
            BuildFields = () => new() { Cbo("块名称", "name", main.BlockNames), Txt("目标目录", "targetDir", "留空用默认目录") },
            BuildRequest = d => ("tia_export_block_to_file", new() { ["name"] = d.GetValueOrDefault("name"), ["targetDir"] = N(d.GetValueOrDefault("targetDir")) }, "导出块") });
        Operations.Add(new OperationItem { Title = "导出所有块", Group = "PLC 数据", NeedDialog = true,
            Description = "批量导出当前 PLC 的所有块",
            BuildFields = () => new() { Txt("目标目录", "targetDir", "留空用默认目录") },
            BuildRequest = d => ("tia_export_all_blocks", new() { ["targetDir"] = N(d.GetValueOrDefault("targetDir")) }, "导出所有块") });
        Operations.Add(new OperationItem { Title = "导出 UDT", Group = "PLC 数据",
            Description = "导出用户数据类型为 XML",
            BuildFields = () => new() { Txt("UDT 名称", "udtName", required: true), Txt("目标目录", "targetDir", "留空用默认目录") },
            BuildRequest = d => ("tia_export_udt", new() { ["udtName"] = d.GetValueOrDefault("udtName"), ["targetDir"] = N(d.GetValueOrDefault("targetDir")) }, "导出 UDT") });
        Operations.Add(new OperationItem { Title = "导入 UDT", Group = "PLC 数据",
            Description = "从 XML 导入用户数据类型",
            BuildFields = () => new() { Txt("XML 文件路径", "filePath", required: true) },
            BuildRequest = d => ("tia_import_udt", new() { ["filePath"] = d.GetValueOrDefault("filePath") }, "导入 UDT") });
        Operations.Add(new OperationItem { Title = "导出变量表", Group = "PLC 数据",
            Description = "导出 PLC 变量表为 XML",
            BuildFields = () => new() { Cbo("变量表名", "tableName", main.TagTableNames), Txt("目标目录", "targetDir", "留空用默认目录") },
            BuildRequest = d => ("tia_export_tag_table", new() { ["tableName"] = d.GetValueOrDefault("tableName"), ["targetDir"] = N(d.GetValueOrDefault("targetDir")) }, "导出变量表") });
        Operations.Add(new OperationItem { Title = "导入变量表", Group = "PLC 数据",
            Description = "从 XML 导入 PLC 变量表",
            BuildFields = () => new() { Txt("XML 文件路径", "filePath", required: true) },
            BuildRequest = d => ("tia_import_tag_table", new() { ["filePath"] = d.GetValueOrDefault("filePath") }, "导入变量表") });

        // 报警
        Operations.Add(new OperationItem { Title = "导出报警类别", Group = "PLC 报警", NeedDialog = true,
            Description = "导出 PLC 报警类别(AlarmClass)为 XML",
            BuildFields = () => new() { Txt("目标目录", "targetDir", "留空用默认目录") },
            BuildRequest = d => ("tia_export_plc_alarm_classes", new() { ["targetDir"] = N(d.GetValueOrDefault("targetDir")) }, "导出报警类别") });
        Operations.Add(new OperationItem { Title = "导入报警类别", Group = "PLC 报警",
            Description = "从 XML 导入 PLC 报警类别",
            BuildFields = () => new() { Txt("XML 文件路径", "filePath", required: true) },
            BuildRequest = d => ("tia_import_plc_alarm_classes", new() { ["filePath"] = d.GetValueOrDefault("filePath") }, "导入报警类别") });
        Operations.Add(new OperationItem { Title = "导出报警文本", Group = "PLC 报警",
            Description = "导出 PLC 报警文本列表/实例文本为 XLSX",
            BuildFields = () => new() { Cbo("模式", "mode", alarmModes, "list=文本列表, instance=实例文本"), Txt("目标路径", "targetPath", "留空用默认目录"), Txt("语言", "languages", "如 zh-CN,en-US；留空=全部") },
            BuildRequest = d => ("tia_export_plc_alarm_texts", new() { ["mode"] = d.GetValueOrDefault("mode") ?? "list", ["targetPath"] = N(d.GetValueOrDefault("targetPath")), ["languages"] = N(d.GetValueOrDefault("languages")) }, "导出报警文本") });
        Operations.Add(new OperationItem { Title = "导入报警文本", Group = "PLC 报警",
            Description = "从 XLSX 导入 PLC 报警文本列表/实例文本",
            BuildFields = () => new() { Txt("XLSX 文件路径", "filePath", required: true), Cbo("模式", "mode", alarmModes), Txt("语言", "languages", "留空=全部") },
            BuildRequest = d => ("tia_import_plc_alarm_texts", new() { ["filePath"] = d.GetValueOrDefault("filePath"), ["mode"] = d.GetValueOrDefault("mode") ?? "list", ["languages"] = N(d.GetValueOrDefault("languages")) }, "导入报警文本") });

        // HMI
        Operations.Add(new OperationItem { Title = "导出 HMI 数据", Group = "HMI 数据",
            Description = "导出 HMI 变量表/文本列表/图形列表/连接/周期/VB脚本",
            BuildFields = () => new() { Cbo("数据类型", "dataType", hmiTypes), Cbo("设备名", "deviceName", main.HardwareVm.Devices), Txt("目标目录", "targetDir", "留空用默认目录") },
            BuildRequest = d => ("tia_export_hmi_data", new() { ["dataType"] = d.GetValueOrDefault("dataType") ?? "tagTable", ["deviceName"] = N(d.GetValueOrDefault("deviceName")), ["targetDir"] = N(d.GetValueOrDefault("targetDir")) }, "导出 HMI 数据") });
        Operations.Add(new OperationItem { Title = "导入 HMI 数据", Group = "HMI 数据",
            Description = "从 XML 导入 HMI 变量表/文本列表/图形列表/连接/周期/画面",
            BuildFields = () => new() { Cbo("数据类型", "dataType", hmiTypes), Txt("XML 文件路径", "filePath", required: true), Cbo("设备名", "deviceName", main.HardwareVm.Devices) },
            BuildRequest = d => ("tia_import_hmi_data", new() { ["dataType"] = d.GetValueOrDefault("dataType") ?? "tagTable", ["filePath"] = d.GetValueOrDefault("filePath"), ["deviceName"] = N(d.GetValueOrDefault("deviceName")) }, "导入 HMI 数据") });

        // 其他
        Operations.Add(new OperationItem { Title = "导出 OPC UA XML", Group = "其他",
            Description = "以 OPC UA XML 格式导出 CPU 数据",
            BuildFields = () => new() { Cbo("设备名", "deviceName", main.HardwareVm.Devices), Txt("目标路径", "targetPath", "留空用默认目录") },
            BuildRequest = d => ("tia_export_opcua_xml", new() { ["deviceName"] = N(d.GetValueOrDefault("deviceName")), ["targetPath"] = N(d.GetValueOrDefault("targetPath")) }, "导出 OPC UA XML") });
        Operations.Add(new OperationItem { Title = "导出 SimaticML", Group = "其他",
            Description = "导出指定块的文档信息为 SimaticML",
            BuildFields = () => new() { Cbo("块名称", "blockName", main.BlockNames), Txt("目标目录", "targetDir", "留空用默认目录") },
            BuildRequest = d => ("tia_export_simatic_ml", new() { ["blockName"] = d.GetValueOrDefault("blockName"), ["targetDir"] = N(d.GetValueOrDefault("targetDir")) }, "导出 SimaticML") });
        Operations.Add(new OperationItem { Title = "导出系统诊断", Group = "其他", NeedDialog = true,
            Description = "导出系统诊断设置",
            BuildFields = () => new() { Txt("目标路径", "targetPath", "留空用默认目录") },
            BuildRequest = d => ("tia_export_system_diagnostics", new() { ["targetPath"] = N(d.GetValueOrDefault("targetPath")) ?? "" }, "导出系统诊断") });
        Operations.Add(new OperationItem { Title = "导入系统诊断", Group = "其他",
            Description = "导入系统诊断设置",
            BuildFields = () => new() { Txt("源文件路径", "sourcePath", required: true) },
            BuildRequest = d => ("tia_import_system_diagnostics", new() { ["sourcePath"] = d.GetValueOrDefault("sourcePath") }, "导入系统诊断") });
        Operations.Add(new OperationItem { Title = "导出工艺对象", Group = "其他",
            Description = "导出指定工艺对象",
            BuildFields = () => new() { Txt("对象名称", "name", required: true), Txt("目标目录", "targetDir", "留空用默认目录") },
            BuildRequest = d => ("tia_export_technology_object", new() { ["name"] = d.GetValueOrDefault("name"), ["targetDir"] = N(d.GetValueOrDefault("targetDir")) }, "导出工艺对象") });

        InitOperations();
    }

    public override List<string> GroupOrder => new() { "硬件 CAx/AML", "PLC 数据", "PLC 报警", "HMI 数据", "其他" };

    protected override string InitialResult =>
        "导入导出中心。点击上方按钮执行操作，需要参数的操作会弹出对话框。\n\n"
        + "· 硬件 CAx/AML（手册 6.5）\n· PLC 块/UDT/变量表\n· PLC 报警类别与文本\n· HMI 数据（手册 6.3）\n· OPC UA XML / SimaticML / 系统诊断 / 工艺对象";
}
