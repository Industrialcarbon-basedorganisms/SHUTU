using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaOpennessMcp
{
    /// <summary>
    /// Declares the MCP tools (with JSON-Schema input definitions) and dispatches
    /// tool calls to the TIA Portal Openness service.
    /// </summary>
    public static class Tools
    {
        public static JArray List()
        {
            var tools = new JArray();

            tools.Add(Tool("tia_open_project",
                "打开一个已有的博途(.ap1x)项目。随后需要调用 tia_select_plc 选择 PLC 或 tia_add_plc 添加 PLC。",
                new JObject
                {
                    ["projectPath"] = Str("博途项目文件路径，例如 C:\\Projects\\Demo.ap18")
                },
                new[] { "projectPath" }));

            tools.Add(Tool("tia_create_project",
                "新建一个空的博途项目。",
                new JObject
                {
                    ["directory"] = Str("项目所在文件夹，例如 C:\\Projects"),
                    ["projectName"] = Str("项目名称，例如 Demo")
                },
                new[] { "directory", "projectName" }));

            tools.Add(Tool("tia_attach",
                "连接到当前正在运行的 TIA Portal 实例（而不是新启动一个）。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_list_devices",
                "列出项目中所有设备（PLC/HMI 等），返回格式为 '设备名 [CPU/面板型号]'；用于确定要操作的 PLC 名称。结果会被缓存，不会每次都重新查询 TIA Portal；仅在打开/新建项目、连接实例、增删设备或调用 tia_refresh_devices 后才刷新。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_refresh_devices",
                "强制刷新设备列表：重新查询 TIA Portal 并返回最新设备。当怀疑缓存已过期（如手动在项目里增删了设备）时调用。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_add_plc",
                "向项目添加一个 PLC CPU 设备并自动选中其软件。mlfb 为订货号，例如 \"OrderNumber:6ES7 511-1AK02-0AB0/V2.9\"（请按实际硬件/固件版本填写，V2.9 仅作示例）。",
                new JObject
                {
                    ["mlfb"] = Str("PLC 的 OrderNumber，例如 OrderNumber:6ES7 511-1AK02-0AB0/V2.9"),
                    ["name"] = Str("设备名称，例如 PLC_1")
                },
                new[] { "mlfb", "name" }));

            tools.Add(Tool("tia_select_plc",
                "选择后续操作（建变量/建块/编译）所针对的 PLC 设备。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称，来自 tia_list_devices 的输出")
                },
                new[] { "deviceName" }));

            tools.Add(Tool("tia_create_tag_table",
                "创建一张 PLC 变量表。",
                new JObject
                {
                    ["tableName"] = Str("变量表名称，例如 Tag_table_1")
                },
                new[] { "tableName" }));

            tools.Add(Tool("tia_create_tag",
                "在指定变量表中创建一个 PLC 变量。dataType 例如 Bool/Int/Real/DWord/String/Time 等；address 例如 M0.0、I0.0、Q0.0（按德语助记符）。",
                new JObject
                {
                    ["tableName"] = Str("变量表名称"),
                    ["tagName"] = Str("变量名称"),
                    ["dataType"] = Str("数据类型，例如 Bool"),
                    ["address"] = Str("地址（可空），例如 M0.0"),
                    ["defaultValue"] = Str("初始值（可空）"),
                    ["comment"] = Str("注释（可空）")
                },
                new[] { "tableName", "tagName", "dataType" }));

            tools.Add(Tool("tia_create_data_block",
                "创建一个全局数据块(DB)。members 为静态变量列表，每项含 Name、Datatype、可选的 DefaultValue 与 Comment。",
                new JObject
                {
                    ["name"] = Str("数据块名称"),
                    ["number"] = Num("块编号（可空，留空则自动编号）"),
                    ["optimized"] = Bool("是否优化访问（默认 true）"),
                    ["members"] = Arr("静态变量数组", new JObject
                    {
                        ["Name"] = Str("变量名"),
                        ["Datatype"] = Str("数据类型，例如 Int / Real / \"MyUDT\" / Array[0..9] of Int"),
                        ["DefaultValue"] = Str("初始值（可空）"),
                        ["Comment"] = Str("注释（可空）")
                    })
                },
                new[] { "name", "members" }));

            tools.Add(Tool("tia_create_function_block",
                "创建一个功能块(FB)，逻辑用 SCL 编写。sclSource 必须是完整的 SCL 源码，例如：\nFUNCTION_BLOCK \"MotorFB\"\nVAR_INPUT\n  Start : Bool;\nEND_VAR\nVAR\n  State : Int;\nEND_VAR\nBEGIN\n  IF Start THEN State := 1; END_IF;\nEND_FUNCTION_BLOCK",
                new JObject
                {
                    ["name"] = Str("FB 名称"),
                    ["number"] = Num("块编号（可空）"),
                    ["sclSource"] = Str("完整 SCL 源码（含 FUNCTION_BLOCK ... END_FUNCTION_BLOCK 及 VAR 区）"),
                    ["title"] = Str("标题（可空）"),
                    ["comment"] = Str("注释（可空）"),
                    ["author"] = Str("作者（可空）")
                },
                new[] { "name", "sclSource" }));

            tools.Add(Tool("tia_create_function",
                "创建一个功能(FC)，逻辑用 SCL 编写。sclSource 必须是完整的 SCL 源码，例如：\nFUNCTION \"Add\" : Int\nVAR_INPUT\n  a, b : Int;\nEND_VAR\nBEGIN\n  Add := a + b;\nEND_FUNCTION",
                new JObject
                {
                    ["name"] = Str("FC 名称"),
                    ["number"] = Num("块编号（可空）"),
                    ["sclSource"] = Str("完整 SCL 源码（含 FUNCTION ... END_FUNCTION 及 VAR 区）"),
                    ["title"] = Str("标题（可空）"),
                    ["comment"] = Str("注释（可空）"),
                    ["author"] = Str("作者（可空）")
                },
                new[] { "name", "sclSource" }));

            tools.Add(Tool("tia_create_organization_block",
                "创建一个组织块(OB)，逻辑用 SCL 编写（例如主循环 OB1）。sclSource 为完整 SCL 源码，例如：\nORGANIZATION_BLOCK \"Main\"\nVAR_INPUT\n  Start : Bool;\nEND_VAR\nBEGIN\n  IF Start THEN\n    \"MotorFB_1\"(Start := Start);\n  END_IF;\nEND_ORGANIZATION_BLOCK",
                new JObject
                {
                    ["name"] = Str("OB 名称，例如 Main"),
                    ["number"] = Num("OB 编号，例如 1 表示主循环 OB1"),
                    ["sclSource"] = Str("完整 SCL 源码（含 ORGANIZATION_BLOCK \"名称\" ... END_ORGANIZATION_BLOCK）"),
                    ["title"] = Str("标题（可空）"),
                    ["comment"] = Str("注释（可空）"),
                    ["author"] = Str("作者（可空）")
                },
                new[] { "name", "sclSource" }));

            tools.Add(Tool("tia_create_lad_block",
                "创建一个梯形图(LAD)块。按官方手册 FlgNet v4 架构，由 networks(网络数组)描述逻辑：每个网络是一串从左母线向右串联的元件。\n" +
                "元件类型(type)：\n" +
                "  - contact：触点。normallyOpen=true 常开，false 常闭(取反)；address 为触点地址。\n" +
                "  - coil：输出线圈。negated=true 取反线圈；address 为线圈地址。\n" +
                "  - move：传送指令盒。source 源地址，dest 目标地址。\n" +
                "  - box：通用指令盒。name 为指令名(如 Add/Mul/TON/CTU)，pins 为 [{pin:'in1',address:...},{pin:'out',address:...}]。\n" +
                "    IEC定时器(TON/TOF/TP/TONR)与计数器(CTU/CTD/CTUD)自动补模板参数(time_type/counter_type)。\n" +
                "  - compare：比较指令。op=Eq/Ne/Gt/Lt/Ge/Le，dataType=USInt/Int/DInt/Real，in1/in2 为操作数地址。\n" +
                "  - call：调用 FB/FC 或工艺指令。两种模式：\n" +
                "    (a) 普通调用：blockType='FB'|'FC'，blockName 块名，instanceDb 背景 DB 名。\n" +
                "    (b) 工艺指令(instruction=true)：用于 Modbus_Master/Modbus_Comm_Load/TON_Clock 等 TIA 工艺指令。\n" +
                "        blockName=指令名，version=版本(如 '5.1')，instanceDb=背景 DB，\n" +
                "        pins=[{pin:'REQ',address:...},{pin:'MB_ADDR',address:...},{pin:'DONE',address:...},...]。\n" +
                "        可带比较条件触发：conditionOp='Eq'(条件成立才触发)，conditionIn1/conditionIn2=比较操作数，\n" +
                "        conditionType='USInt'，conditionReq='REQ'(结果接入的引脚)。\n" +
                "        例(Step==1 时触发 Modbus_Master)：\n" +
                "        {type:'call',instruction:true,blockName:'Modbus_Master',version:'5.1',instanceDb:'Modbus_Master_DB',\n" +
                "         conditionOp:'Eq',conditionType:'USInt',conditionIn1:{path:['StateDB','Step']},conditionIn2:{literal:'1',type:'USInt'},\n" +
                "         pins:[{pin:'MB_ADDR',address:{literal:'1',type:'UInt'}},{pin:'MODE',address:{literal:'0',type:'USInt'}},\n" +
                "               {pin:'DONE',address:{path:['StateDB','Done1']}},{pin:'ERROR',address:{path:['StateDB','Err1']}}]}\n" +
                "  - parallel：并联支路。branches 为「支路数组」，每条支路是一个元件数组(可再含 parallel 实现嵌套并联)。\n" +
                "    例（起保停：启动 || 自保，串联 停止(常闭) 与 线圈）：\n" +
                "    elements=[{type:'parallel',branches:[[{type:'contact',address:{local:'Start'}}],[{type:'contact',address:{local:'Motor'}}]]},\n" +
                "              {type:'contact',normallyOpen:false,address:{local:'Stop'}},{type:'coil',address:{local:'Motor'}}]\n" +
                "地址(address)写法：{tag:'Start'} 全局变量；{local:'Start'} 接口变量(#Start)；{path:['DB1','x']} DB 成员；{literal:'255',type:'Byte'} 常量。\n" +
                "示例(启停->运行 输出，并自锁)：\n" +
                "networks=[{title:'主控',elements:[{type:'contact',address:{local:'Start'}},{type:'contact',address:{local:'Run'}},{type:'coil',address:{local:'Run'}}]}]\n" +
                "（其中 Start 在 Input、Run 在 Output 接口中声明）",
                new JObject
                {
                    ["name"] = Str("块名称，例如 MotorCtrl"),
                    ["blockType"] = Str("块类型：FB / FC / OB（默认 FB）"),
                    ["number"] = Num("块编号（可空）"),
                    ["interface"] = new JObject
                    {
                        ["type"] = "object",
                        ["description"] = "可选。接口定义，对象：各段名(Input/Output/InOut/Static/Temp/Constant) -> 成员数组[{name,datatype,defaultValue?,comment?}]。不填则按块类型生成空接口。"
                    },
                    ["networks"] = Arr("必填。网络数组；每项 {title?, elements:[元件,...]}。元件见上方说明。",
                        new JObject { ["type"] = "object" }),
                    ["title"] = Str("标题（可空）"),
                    ["comment"] = Str("注释（可空）"),
                    ["author"] = Str("作者（可空）")
                },
                new[] { "name", "networks" }));

            tools.Add(Tool("tia_import_block_xml",
                "导入一段自定义的博途 Openness(SimaticML) XML 来创建/更新块。当你需要完全控制块的 XML 结构（例如导出的模板）时使用它。",
                new JObject
                {
                    ["xml"] = Str("完整的 Openness XML 字符串")
                },
                new[] { "xml" }));

            tools.Add(Tool("tia_list_blocks",
                "列出当前 PLC 软件下的所有程序块（含名称、类型与编程语言）。用于代码预览/梯形图页选择要查看的块。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_export_block",
                "导出指定程序块的源文件（XML/SCL）。SCL 块返回含 SclSource 的 XML；LAD/FBD 块返回含 NetworkSource/FlgNet 的 XML（可供梯形图渲染）。导出前会自动激活中文，使 XML 中带中文注释。",
                new JObject
                {
                    ["name"] = Str("程序块名称，来自 tia_list_blocks 的输出")
                },
                new[] { "name" }));

            tools.Add(Tool("tia_export_block_to_file",
                "把指定程序块(含 FB/FC/OB、LAD/FBD/SCL 等所有类型)导出为磁盘上的 .xml 文件。只返回文件路径，不返回大段内容（避免中文乱码）。会递归查找用户文件夹内的块，并自动激活中文使导出的 XML 带中文注释。\n" +
                "默认导出到「文档/TiaOpennessExports」目录（targetDir 可空）。导出成功后请把返回的绝对路径发给我，我来读取该 XML 作为真实结构样本。",
                new JObject
                {
                    ["name"] = Str("程序块名称，来自 tia_list_blocks 的输出。OB 也可直接填 OB 名称（如 OB1/Main）"),
                    ["targetDir"] = Str("导出目录（可空，留空则落到「文档/TiaOpennessExports」）")
                },
                new[] { "name" }));

            tools.Add(Tool("tia_export_all_blocks",
                "批量导出当前 PLC 软件下的所有程序块（递归包含用户文件夹中的块）为 .xml 文件到指定目录，自动激活中文使导出的 XML 带中文注释。",
                new JObject
                {
                    ["targetDir"] = Str("导出目录（可空，留空则落到 generated 下的时间戳子目录）")
                },
                new string[0]));

            tools.Add(Tool("tia_import_block_from_file",
                "从磁盘上的 Openness(SimaticML) XML 文件导入一个程序块（Override 覆盖同名块）。用于从备份/其它项目恢复块。",
                new JObject
                {
                    ["filePath"] = Str("块 XML 文件的完整路径，例如 C:\\Backup\\MotorFB.xml")
                },
                new[] { "filePath" }));

            tools.Add(Tool("tia_compile",
                "编译 PLC 软件或指定块，或编译整个项目。target 为空或 'software' 时编译当前选中的软件；填块名称编译该块；填 'project' 编译项目中所有设备的软件（PLC 与 HMI）。请查看返回的错误/警告。",
                new JObject
                {
                    ["target"] = Str("'software'（默认）/ 块名称 / 'project'（编译整个项目），可空")
                },
                new string[0]));

            tools.Add(Tool("tia_save",
                "保存当前项目。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_close",
                "关闭项目并断开 TIA Portal 连接。",
                new JObject(),
                new string[0]));

            // ---- 项目信息 ----
            tools.Add(Tool("tia_get_project_info",
                "读取当前项目的基本信息：名称、路径、版本、是否已修改、设备数量、当前选中的 PLC。",
                new JObject(),
                new string[0]));

            // ---- PLC 核心补全 ----
            tools.Add(Tool("tia_create_udt",
                "创建一个用户数据类型(UDT)。sclSource 必须是完整的 SCL 类型源码，例如：\nTYPE \"MyType\"\nVERSION : 0.1\n  STRUCT\n    a : Int;\n    b : Bool;\n  END_STRUCT;\nEND_TYPE",
                new JObject
                {
                    ["name"] = Str("UDT 名称"),
                    ["sclSource"] = Str("完整 SCL TYPE 源码（含 TYPE \"名称\" ... END_TYPE）")
                },
                new[] { "name", "sclSource" }));

            tools.Add(Tool("tia_list_udts",
                "列出当前 PLC 软件下的所有用户数据类型(UDT)。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_get_udt",
                "读取指定 UDT 的成员明细（成员名/数据类型/数组大小/初始值/注释），用于加载后编辑。返回结构化文本（@NAME/@VERSION/@MEMBER 行）。",
                new JObject { ["name"] = Str("UDT 名称") },
                new[] { "name" }));

            tools.Add(Tool("tia_delete_udt",
                "删除指定名称的用户数据类型(UDT)。",
                new JObject { ["name"] = Str("UDT 名称") },
                new[] { "name" }));

            tools.Add(Tool("tia_delete_block",
                "删除指定名称的程序块（递归查找用户文件夹）。",
                new JObject { ["name"] = Str("程序块名称") },
                new[] { "name" }));

            tools.Add(Tool("tia_create_block_group",
                "在当前 PLC 软件下创建一个块用户文件夹（块组）。",
                new JObject { ["name"] = Str("块组名称") },
                new[] { "name" }));

            tools.Add(Tool("tia_delete_block_group",
                "删除指定名称的块用户文件夹（块组）。",
                new JObject { ["name"] = Str("块组名称") },
                new[] { "name" }));

            tools.Add(Tool("tia_list_block_groups",
                "列出当前 PLC 软件下的所有块用户文件夹（块组）。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_delete_tag_table",
                "删除指定名称的 PLC 变量表。",
                new JObject { ["tableName"] = Str("变量表名称") },
                new[] { "tableName" }));

            tools.Add(Tool("tia_create_plc_constant",
                "在指定变量表的用户常量中创建一个 PLC 常量。dataType 例如 Int/Real/String 等；value 为常量值。",
                new JObject
                {
                    ["tableName"] = Str("变量表名称"),
                    ["constantName"] = Str("常量名称"),
                    ["dataType"] = Str("数据类型，例如 Int"),
                    ["value"] = Str("常量值，例如 100"),
                    ["comment"] = Str("注释（可空）")
                },
                new[] { "tableName", "constantName", "dataType", "value" }));

            tools.Add(Tool("tia_list_constants",
                "列出指定变量表中的所有用户常量（名称 / 数据类型 / 值 / 注释）。",
                new JObject { ["tableName"] = Str("变量表名称") },
                new[] { "tableName" }));

            tools.Add(Tool("tia_delete_constant",
                "从指定变量表中删除一个用户常量。",
                new JObject
                {
                    ["tableName"] = Str("变量表名称"),
                    ["constantName"] = Str("要删除的常量名称")
                },
                new[] { "tableName", "constantName" }));

            // ---- PLC 变量（读 / 删，补全 create 的反向能力）----
            tools.Add(Tool("tia_list_tag_tables",
                "列出当前 PLC 软件下的所有 PLC 变量表（TagTable），便于查看已存在的变量表。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_list_tags",
                "列出指定 PLC 变量表中的所有变量（名称 / 数据类型 / 地址 / 注释）。",
                new JObject { ["tableName"] = Str("变量表名称，可用 tia_list_tag_tables 查看") },
                new[] { "tableName" }));

            tools.Add(Tool("tia_delete_tag",
                "从指定 PLC 变量表中删除一个变量。",
                new JObject
                {
                    ["tableName"] = Str("变量表名称"),
                    ["tagName"] = Str("要删除的变量名称")
                },
                new[] { "tableName", "tagName" }));

            // ---- 下载与在线 ----
            tools.Add(Tool("tia_download",
                "将 PLC 软件/硬件下载到设备。deviceName 为空时使用当前选中的 PLC。options 可选 Software/Hardware/\"Hardware|Software\"(both，默认 Software)。stopBefore=true 下载前置 STOP，startAfter=true 下载后置 RUN（默认均 true）。interfaceMode/pcInterfaceName 可指定连接（默认 PN/IE 的第一个 PC 接口）。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称（可空，默认当前选中 PLC）"),
                    ["options"] = Str("Software / Hardware / \"Hardware|Software\"（可空，默认 Software）"),
                    ["stopBefore"] = Bool("下载前是否先把 PLC 置为 STOP（默认 true）"),
                    ["startAfter"] = Bool("下载后是否把 PLC 置为 RUN（默认 true）"),
                    ["interfaceMode"] = Str("连接模式（可空，默认 PN/IE）"),
                    ["pcInterfaceName"] = Str("PC 接口名称（可空，默认第一个）")
                },
                new string[0]));

            tools.Add(Tool("tia_upload",
                "将 PLC 站上传到项目中。ipAddress 为目标 PLC 的 IP 地址。",
                new JObject
                {
                    ["ipAddress"] = Str("目标 PLC 的 IP 地址，例如 192.168.0.1"),
                    ["interfaceMode"] = Str("连接模式（可空，默认 PN/IE）"),
                    ["pcInterfaceName"] = Str("PC 接口名称（可空，默认第一个）")
                },
                new[] { "ipAddress" }));

            tools.Add(Tool("tia_online_state",
                "获取 PLC 的在线状态（离线/连接中/在线等）。deviceName 为空时使用当前选中的 PLC。",
                new JObject { ["deviceName"] = Str("设备名称（可空，默认当前选中 PLC）") },
                new string[0]));

            tools.Add(Tool("tia_plc_run",
                "将 PLC 单独置为 RUN（手册 5.11.1.8 运行和停止 PLC）。与下载解耦，可在下载后或任意时刻单独切换运行模式。deviceName 为空时使用当前选中的 PLC。",
                new JObject { ["deviceName"] = Str("设备名称（可空，默认当前选中 PLC）") },
                new string[0]));

            tools.Add(Tool("tia_plc_stop",
                "将 PLC 单独置为 STOP（手册 5.11.1.8 运行和停止 PLC）。与下载解耦，可在下载前或任意时刻单独切换运行模式。deviceName 为空时使用当前选中的 PLC。",
                new JObject { ["deviceName"] = Str("设备名称（可空，默认当前选中 PLC）") },
                new string[0]));

            tools.Add(Tool("tia_compare_online",
                "将离线 PLC 软件与所连接的在线 PLC 软件进行比较，返回差异树。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_cross_references",
                "获取 PLC 的交叉引用（谁引用了某对象、在哪里引用），用于程序分析、变更追踪。scope 为空或 software 时对整个 PLC 软件取交叉引用；填块名称则只分析该块（手册 5.11.2.8）。依赖项目已编译，未编译时可能返回空。",
                new JObject
                {
                    ["filter"] = Str("过滤器（可空，默认 AllObjects）：AllObjects=全部对象 / ObjectsWithReferences=有引用的对象 / ObjectsWithoutReferences=无引用的对象 / UnusedObjects=未使用对象"),
                    ["scope"] = Str("范围（可空，默认整个 PLC 软件）：填块名称则只分析该块；填 software 等同全软件")
                },
                new string[0]));

            // ---- 硬件与网络 ----
            tools.Add(Tool("tia_search_hardware",
                "按关键字搜索 TIA 硬件目录，返回匹配的 TypeIdentifier 与订货号。filter 为空时返回完整目录。",
                new JObject { ["filter"] = Str("过滤关键字，例如 1516 / ET200SP（可空）") },
                new string[0]));

            tools.Add(Tool("tia_add_device",
                "将硬件目录中的某个条目添加到当前项目。typeIdentifier 直接取自 tia_search_hardware 的 TypeIdentifier 列（CreateWithItem 可识别，无需拼固件版本），name 为设备名称。",
                new JObject
                {
                    ["typeIdentifier"] = Str("硬件类型标识符，来自 tia_search_hardware 的 TypeIdentifier 列"),
                    ["name"] = Str("设备名称，例如 PLC_1")
                },
                new[] { "typeIdentifier", "name" }));

            tools.Add(Tool("tia_delete_device",
                "从项目中删除指定设备（含其 PLC/HMI 等）。",
                new JObject { ["name"] = Str("设备名称") },
                new[] { "name" }));

            tools.Add(Tool("tia_plug_module",
                "向设备的机架中插入一个模块（手册 5.9 PlugNew）。deviceName 为设备名；typeIdentifier 为模块订货号/类型标识符；positionNumber 为插槽位置号。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称"),
                    ["typeIdentifier"] = Str("模块类型标识符，例如 OrderNumber:6ES7 521-1BH00-0AB0/V2.0"),
                    ["moduleName"] = Str("模块名称"),
                    ["positionNumber"] = Num("插槽位置号，例如 1")
                },
                new[] { "deviceName", "typeIdentifier", "moduleName", "positionNumber" }));

            tools.Add(Tool("tia_create_subnet",
                "创建一个子网（网络）。typeIdentifier 例如 System:Subnet.Ethernet / System:Subnet.Profibus / System:Subnet.Mpi（可空，默认 Ethernet）。",
                new JObject
                {
                    ["name"] = Str("子网名称，例如 PROFINET_1"),
                    ["typeIdentifier"] = Str("子网类型标识符（可空，默认 System:Subnet.Ethernet）")
                },
                new[] { "name" }));

            tools.Add(Tool("tia_list_subnets",
                "列出项目中的所有子网及其网络类型。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_set_interface_mode",
                "设置设备网络接口的操作模式：IoController（主站）或 IoDevice（从站）。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称"),
                    ["mode"] = Str("IoController（默认）或 IoDevice")
                },
                new[] { "deviceName" }));

            tools.Add(Tool("tia_connect_interface_subnet",
                "将设备网络接口连接到指定子网（把新建设备挂到 PROFINET/以太网）。需先存在该子网。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称"),
                    ["subnetName"] = Str("子网名称（如 PROFINET_1）")
                },
                new[] { "deviceName", "subnetName" }));

            // ---- 库 / 主副本（全局库复用标准化块）----
            tools.Add(Tool("tia_open_library",
                "打开一个全局库(.alxx)文件，用于复用其中保存的标准化块/类型。readWrite=true 以读写方式打开（可增删主副本）。",
                new JObject
                {
                    ["libraryPath"] = Str("全局库文件路径，例如 C:\\Libs\\StdBlocks.al18"),
                    ["readWrite"] = Bool("是否以读写方式打开（默认 false=只读）")
                },
                new[] { "libraryPath" }));

            tools.Add(Tool("tia_close_library",
                "关闭当前已打开的全局库。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_save_library",
                "保存当前已打开的全局库（持久化主副本的增删改动）。targetDir 为空时直接 Save()；给定目录时另存（SaveAs）到该目录。",
                new JObject { ["targetDir"] = Str("另存目录（可空，默认覆盖保存当前库）") },
                new string[0]));

            tools.Add(Tool("tia_list_master_copies",
                "列出当前全局库中的所有主副本（递归包含子文件夹），用于确认可实例化的块/类型名称。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_create_from_master_copy",
                "从全局库的主副本创建对象到当前 PLC 软件。kind='block'(默认) 生成程序块；kind='type' 生成 UDT/类型。blockGroupName 非空时把块放到指定块用户文件夹。",
                new JObject
                {
                    ["masterCopyName"] = Str("主副本名称，来自 tia_list_master_copies 的输出"),
                    ["kind"] = Str("block（默认，生成块）或 type（生成 UDT/类型）"),
                    ["blockGroupName"] = Str("目标块用户文件夹名称（可空，仅 block 模式生效）")
                },
                new[] { "masterCopyName" }));

            // ---- 块保护 / 密码（知识产权）----
            tools.Add(Tool("tia_protect_block",
                "为指定程序块设置 know-how 保护（密码）。解除时需相同密码。",
                new JObject
                {
                    ["name"] = Str("程序块名称"),
                    ["password"] = Str("保护密码")
                },
                new[] { "name", "password" }));

            tools.Add(Tool("tia_unprotect_block",
                "解除指定程序块的 know-how 保护（需正确密码）。",
                new JObject
                {
                    ["name"] = Str("程序块名称"),
                    ["password"] = Str("保护密码")
                },
                new[] { "name", "password" }));

            // ---- 校验和（判断程序是否变化）----
            tools.Add(Tool("tia_get_checksum",
                "获取当前 PLC 软件的校验和（Checksum）。离线程序内容变化后校验和会随之改变，可用于运维判断是否需要重新下载。",
                new JObject(),
                new string[0]));

            // ---- 工艺对象 / Motion Control（运动控制）----
            tools.Add(Tool("tia_list_technology_objects",
                "列出当前 PLC 软件下的所有工艺对象（运动控制等，如轴 TO_Axis 等）。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_create_technology_object",
                "创建工艺对象（指定类型标识、名称、版本并编译），可选在创建后批量应用参数模板。typeId 为工艺对象类型标识，name 为对象名，version 为版本（可空，默认 1.0，库元素不存在时自动回退默认版本），parameters 为创建后批量应用的参数模板（每行 '属性名=值'，# 开头为注释）。",
                new JObject
                {
                    ["typeId"] = Str("工艺对象类型标识，例如 TO_SpeedAxis（可下拉选择常见类型）"),
                    ["name"] = Str("工艺对象（轴）名称；批量时作为前缀自动加序号"),
                    ["version"] = Str("版本号，例如 1.0（可空，默认 1.0）"),
                    ["parameters"] = Str("可选：创建后批量应用的参数模板，每行 '属性名=值'，# 开头为注释")
                },
                new[] { "typeId", "name" }));

            tools.Add(Tool("tia_set_technology_parameter",
                "为指定工艺对象设置一个属性/参数（通过 SetAttribute）。param 为属性名，value 为属性值。",
                new JObject
                {
                    ["name"] = Str("工艺对象名称，来自 tia_list_technology_objects 的输出"),
                    ["param"] = Str("属性名，例如 EnableAxisInFeed"),
                    ["value"] = Str("属性值")
                },
                new[] { "name", "param", "value" }));

            // ---- HMI 画面（WinCC）----
            tools.Add(Tool("tia_list_hmi_screens",
                "列出项目 HMI 设备中的所有画面（递归包含子文件夹）。deviceName 为空时遍历所有 HMI 设备。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空，默认所有 HMI 设备）") },
                new string[0]));

            tools.Add(Tool("tia_export_hmi_screen",
                "把指定 HMI 画面导出为磁盘上的 .xml 文件（供分析/备份）。",
                new JObject
                {
                    ["name"] = Str("HMI 画面名称，来自 tia_list_hmi_screens 的输出"),
                    ["targetDir"] = Str("导出目录（可空，默认文档/TiaOpennessExports）")
                },
                new[] { "name" }));

            tools.Add(Tool("tia_create_hmi_screen",
                "在 HMI 设备中创建一个空白 HMI 画面（不含任何图形元素，可在 TIA Portal 中继续编辑）。",
                new JObject
                {
                    ["deviceName"] = Str("HMI 设备名称（可空，默认第一个 HMI 设备）"),
                    ["screenName"] = Str("新画面名称，例如 Screen_New"),
                    ["folderName"] = Str("目标画面文件夹名（可空，默认根画面文件夹）")
                },
                new[] { "screenName" }));

            tools.Add(Tool("tia_create_hmi_folder",
                "在 HMI 设备中创建一个画面用户文件夹（用于归类多个画面）。",
                new JObject
                {
                    ["deviceName"] = Str("HMI 设备名称（可空，默认第一个 HMI 设备）"),
                    ["folderName"] = Str("新文件夹名称"),
                    ["parentFolderName"] = Str("父文件夹名（可空，默认根画面文件夹）")
                },
                new[] { "folderName" }));

            // ---- HMI 变量（WinCC 变量）----
            tools.Add(Tool("tia_list_hmi_tags",
                "列出 HMI 设备中的所有 HMI 变量表及其变量（deviceName 为空时取第一个 HMI 设备）。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空，默认第一个）") },
                new string[0]));

            tools.Add(Tool("tia_create_hmi_tag",
                "在指定的 HMI 变量表中创建一个 HMI 变量（WinCC 变量）。dataType 例如 Bool/Int/Real（可空，内部变量）；comment 注释（可空）。",
                new JObject
                {
                    ["deviceName"] = Str("HMI 设备名称（可空，默认第一个）"),
                    ["tableName"] = Str("HMI 变量表名称，来自 tia_list_hmi_tags 的输出"),
                    ["tagName"] = Str("新变量名称"),
                    ["dataType"] = Str("数据类型（可空，内部变量用，例如 Bool/Int/Real）"),
                    ["comment"] = Str("注释（可空）")
                },
                new[] { "tableName", "tagName" }));

            tools.Add(Tool("tia_delete_hmi_tag",
                "从指定的 HMI 变量表中删除一个 HMI 变量。",
                new JObject
                {
                    ["deviceName"] = Str("HMI 设备名称（可空，默认第一个）"),
                    ["tableName"] = Str("HMI 变量表名称"),
                    ["tagName"] = Str("要删除的变量名称")
                },
                new[] { "tableName", "tagName" }));

            tools.Add(Tool("tia_list_plc_controller_tags",
                "列出通过 HMI 连接可引用的 PLC 变量（ControllerTags），用于『从 PLC 变量导入』前的预览。",
                new JObject
                {
                    ["hmiDeviceName"] = Str("HMI 设备名称（可空，默认第一个 HMI 设备）"),
                    ["plcDeviceName"] = Str("PLC 设备名称（可空，取第一个连接到 PLC 的连接）")
                },
                new string[0]));

            tools.Add(Tool("tia_import_hmi_tags_from_plc",
                "从 PLC 变量批量导入为 HMI 外部变量：利用 HMI↔PLC 连接，把 PLC 变量（ControllerTags）逐个建成 HMI 变量并指向对应 PLC 变量。" +
                "nameFilter 可空，填入后只导入名称包含该子串的变量（例如 \"Motor\"）。",
                new JObject
                {
                    ["hmiDeviceName"] = Str("HMI 设备名称（可空，默认第一个 HMI 设备）"),
                    ["plcDeviceName"] = Str("PLC 设备名称（可空，自动匹配第一个连接）"),
                    ["tableName"] = Str("目标 HMI 变量表名称，来自 tia_list_hmi_tags"),
                    ["nameFilter"] = Str("名称过滤子串（可空，导入全部）")
                },
                new[] { "tableName" }));



            // ---- UMAC 用户管理 / 访问权限（配置层，手册 5.16）----
            tools.Add(Tool("tia_list_umac",
                "列出 UMAC 用户管理下的本地项目用户、UMC 域用户、UMC 用户组、自定义/系统角色（来自 UmacConfigurator）。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_create_umac_user",
                "创建本地项目用户（ProjectUser）。userName/password 必填；comment 可空；active=true 时创建后激活。",
                new JObject
                {
                    ["userName"] = Str("用户名（必填）"),
                    ["password"] = Str("密码（必填）"),
                    ["comment"] = Str("备注（可空）"),
                    ["active"] = Str("是否创建后立即激活，true/false（默认 false）")
                },
                new[] { "userName", "password" }));

            tools.Add(Tool("tia_delete_umac_user",
                "删除指定本地项目用户。",
                new JObject { ["userName"] = Str("用户名（必填）") },
                new[] { "userName" }));

            tools.Add(Tool("tia_set_umac_user_password",
                "为指定本地项目用户设置（重置）密码。",
                new JObject
                {
                    ["userName"] = Str("用户名（必填）"),
                    ["password"] = Str("新密码（必填）")
                },
                new[] { "userName", "password" }));

            tools.Add(Tool("tia_activate_umac_user",
                "激活 / 停用指定本地项目用户。active=true 激活，false 停用。",
                new JObject
                {
                    ["userName"] = Str("用户名（必填）"),
                    ["active"] = Str("true 激活 / false 停用（必填）")
                },
                new[] { "userName", "active" }));

            tools.Add(Tool("tia_create_umac_role",
                "创建自定义角色（CustomRole）。roleName 必填，comment 可空。",
                new JObject
                {
                    ["roleName"] = Str("角色名（必填）"),
                    ["comment"] = Str("备注（可空）")
                },
                new[] { "roleName" }));

            tools.Add(Tool("tia_delete_umac_role",
                "删除指定自定义角色。",
                new JObject { ["roleName"] = Str("角色名（必填）") },
                new[] { "roleName" }));

            // ---- 版本控制接口（VCI）----
            tools.Add(Tool("tia_list_vci_workspaces",
                "列出版本控制接口（VCI）中已映射的工作区及其根路径（手册 5.14–5.15）。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_vci_sync",
                "与版本控制系统同步（VCI 同步）。action=export（默认）把工作区导出/提交到外部版本控制系统；action=import 从外部版本控制系统导入/更新。workspaceName 为空时取第一个工作区。",
                new JObject
                {
                    ["workspaceName"] = Str("VCI 工作区名称（可空，默认第一个，可用 tia_list_vci_workspaces 查看）"),
                    ["action"] = Str("export（导出/提交，默认）或 import（导入/更新）")
                },
                new string[0]));

            // ---- 多用户（Multiuser）----
            tools.Add(Tool("tia_list_multiuser_projects",
                "列出当前连接的多用户（Multiuser）项目（需已连接多用户服务器）。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_connect_multiuser_server",
                "连接到多用户服务器并列出其上的服务器项目（手册 5.19，需已连接多用户工程）。以反射方式驱动 ProjectServerComposition.Create，兼容版本差异。",
                new JObject
                {
                    ["alias"] = Str("服务器别名（可空，默认同 host）"),
                    ["protocol"] = Str("协议，如 V1（可空，默认 V1）"),
                    ["host"] = Str("服务器主机名或 IP（必填）"),
                    ["port"] = Str("服务器端口（必填，整数）")
                },
                new[] { "host", "port" }));

            // ---- OPC UA 服务器配置（配置层，手册 5.17）----
            tools.Add(Tool("tia_get_opcua_config",
                "读取当前 PLC 软件的 OPC UA 服务器配置实际情况：服务器接口/SIMATIC 接口及启用状态、引用命名空间、OPC UA 用户（来自 OpcUaProvider 与 OpcUaUserManagement）。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_create_opcua_user",
                "创建 OPC UA 认证用户（位于 CPU 设备项的 OpcUaUserManagement）。userName/password 必填。",
                new JObject
                {
                    ["userName"] = Str("用户名（必填）"),
                    ["password"] = Str("密码（必填）")
                },
                new[] { "userName", "password" }));

            tools.Add(Tool("tia_set_opcua_interface_enabled",
                "启用 / 停用某个 OPC UA 服务器接口（ServerInterface 或 SimaticInterface）。interfaceName 取自 tia_get_opcua_config 的接口名。",
                new JObject
                {
                    ["interfaceName"] = Str("接口名（必填，区分大小写）"),
                    ["enabled"] = Str("true 启用 / false 停用（必填）")
                },
                new[] { "interfaceName", "enabled" }));

            // ---- SiVArc 画面自动生成 ----
            tools.Add(Tool("tia_get_sivarc_info",
                "探测当前项目的 SiVArc（画面自动生成）配置可用性（手册 5.18）。",
                new JObject(),
                new string[0]));

            // ---- 项目归档 / 检索（手册 5.3）----
            tools.Add(Tool("tia_archive_project",
                "归档（压缩）当前项目到指定目录，生成 .zap1x 文件。归档前会自动保存项目。\n" +
                "mode: compressed=压缩归档（默认）；discard=丢弃可恢复数据后压缩；none=不压缩。",
                new JObject
                {
                    ["targetDir"] = Str("归档目标文件夹（可空，默认文档/TiaOpennessExports）"),
                    ["archiveName"] = Str("归档文件名，不含扩展名（可空，默认同项目名）"),
                    ["mode"] = Str("归档模式: compressed（默认）/ discard / none（可空）")
                },
                new string[0]));

            tools.Add(Tool("tia_retrieve_project",
                "检索（解压缩）一个已归档的项目(.zap1x)。检索后自动打开该项目。",
                new JObject
                {
                    ["archivedFile"] = Str("归档文件路径，例如 C:\\Backups\\Demo.zap1x"),
                    ["targetDir"] = Str("解压目标文件夹（可空，默认归档文件旁的同名子目录）")
                },
                new[] { "archivedFile" }));

            // ---- 项目语言 / 多语言（手册 5.3）----
            tools.Add(Tool("tia_list_languages",
                "列出项目配置的语言：编辑语言、参考语言、已激活语言列表。",
                new JObject(),
                new string[0]));

            // ---- 块属性 / 元数据（手册 5.11.3）----
            tools.Add(Tool("tia_get_block_attributes",
                "读取指定程序块的详细属性：编号、编程语言、作者、版本、保护状态、各类日期、多语言注释与标题。",
                new JObject { ["name"] = Str("程序块名称") },
                new[] { "name" }));

            // ---- 硬件配置详情（手册 5.9-5.10）----
            tools.Add(Tool("tia_list_hardware_config",
                "列出项目所有设备的详细硬件配置树：机架/插槽/模块/订货号/地址/是否已插入。用于查看 IO 地址分配和模块布局。",
                new JObject(),
                new string[0]));

            // ---- IO 系统（手册 5.8）----
            tools.Add(Tool("tia_list_io_systems",
                "列出项目中所有 PROFINET/Profibus IO 系统及其连接的 IO 设备。",
                new JObject(),
                new string[0]));

            // ---- Safety 故障安全 ----
            tools.Add(Tool("tia_get_safety_info",
                "读取当前 PLC 的 Safety（F 系统）配置状态：安全密码设置状态、登录状态、运行组列表。由 PlcSoftware 的 SafetyAdministration 服务提供。",
                new JObject(),
                new string[0]));

            // ---- PLC 报警文本列表 ----
            tools.Add(Tool("tia_list_plc_alarm_textlists",
                "列出当前 PLC 软件下的报警文本列表：系统报警文本列表与用户报警文本列表。",
                new JObject(),
                new string[0]));

            // ---- 项目元数据（手册 5.3）----
            tools.Add(Tool("tia_get_project_metadata",
                "读取项目的元数据属性：作者、版权、系列(Family)、创建/修改时间、大小。这些属性在 Openness API 中为只读。",
                new JObject(),
                new string[0]));

            // ===================================================
            // 扩展功能域补全（手册尚未覆盖的功能）
            // ===================================================

            // ---- 独占访问 / 事务处理（手册 5.2.14）----
            tools.Add(Tool("tia_begin_exclusive_access",
                "获取项目的独占访问权限（批量操作时锁定项目）。操作完成后必须调用 tia_end_exclusive_access 释放。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_end_exclusive_access",
                "释放项目独占访问权限（与 tia_begin_exclusive_access 配对使用）。",
                new JObject(),
                new string[0]));

            // ---- 系统诊断设置导入导出（手册 5.3.18）----
            tools.Add(Tool("tia_export_system_diagnostics",
                "导出系统诊断设置到指定文件。",
                new JObject { ["targetPath"] = Str("导出文件路径") },
                new[] { "targetPath" }));

            tools.Add(Tool("tia_import_system_diagnostics",
                "从指定文件导入系统诊断设置。",
                new JObject { ["filePath"] = Str("导入文件路径") },
                new[] { "filePath" }));

            // ---- 多语言注释写入（手册 5.11.3）----
            tools.Add(Tool("tia_set_block_comment",
                "设置指定块的多语言注释。cultureName 指定目标语言（默认 zh-CN）。",
                new JObject
                {
                    ["blockName"] = Str("程序块名称"),
                    ["cultureName"] = Str("文化名，如 zh-CN / en-US / de-DE（可空，默认 zh-CN）"),
                    ["comment"] = Str("注释文本")
                },
                new[] { "blockName", "comment" }));

            // ---- 软件单元（手册 5.11.6）----
            tools.Add(Tool("tia_list_software_units",
                "列出当前 PLC 软件下的所有软件单元（SoftwareUnit）。",
                new JObject(),
                new string[0]));

            // ---- 系统数据类型（手册 5.11.3.23）----
            tools.Add(Tool("tia_list_system_data_types",
                "列出当前 PLC 软件支持的所有系统数据类型。",
                new JObject(),
                new string[0]));

            // ---- HMI Unified RT（手册 5.13）----
            tools.Add(Tool("tia_get_hmi_unified_info",
                "探测项目中 HMI Unified 设备的信息（类型、画面、变量表等，手册 5.13）。",
                new JObject(),
                new string[0]));

            // ---- Teamcenter Gateway（手册 5.4）----
            tools.Add(Tool("tia_get_teamcenter_info",
                "探测 Teamcenter Gateway（PLM 集成）的可用性与配置（手册 5.4）。",
                new JObject(),
                new string[0]));

            // ---- 样式指南（手册 5.19）----
            tools.Add(Tool("tia_get_styleguide_info",
                "探测项目的样式指南规则集（命名规范/代码质量规则）可用性（手册 5.19）。",
                new JObject(),
                new string[0]));

            // ---- 应用测试 / 系统测试（手册 5.19）----
            tools.Add(Tool("tia_get_test_info",
                "探测项目的应用测试/系统测试用例可用性（手册 5.19）。",
                new JObject(),
                new string[0]));

            // ---- 网络连接列表（手册 5.8）----
            tools.Add(Tool("tia_list_network_connections",
                "列出项目中的所有网络连接（端口互连/网络接口）。",
                new JObject(),
                new string[0]));

            // ---- UMAC 功能权限分配扩展（手册 5.16）----
            tools.Add(Tool("tia_list_umac_functions",
                "列出 UMAC 的所有功能权限（Functions）、系统角色与自定义角色。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_assign_umac_role",
                "为指定本地项目用户分配角色（系统角色或自定义角色）。",
                new JObject
                {
                    ["userName"] = Str("用户名（必填）"),
                    ["roleName"] = Str("角色名（必填）")
                },
                new[] { "userName", "roleName" }));

            // ---- OPC UA 安全策略扩展（手册 5.17）----
            tools.Add(Tool("tia_get_opcua_security_info",
                "读取 OPC UA 服务器的安全策略与证书配置详情。",
                new JObject(),
                new string[0]));

            // ---- 证书管理（手册 5.11.1.10）----
            tools.Add(Tool("tia_get_certificate_info",
                "列出项目中配置的通信证书（TLS / OPC UA 等）。",
                new JObject(),
                new string[0]));

            // ---- Web 服务器 / 监视表 / 强制表（手册 5.11.1.6-7）----
            tools.Add(Tool("tia_get_web_server_info",
                "探测 PLC Web 服务器配置与监视表/强制表信息。",
                new JObject(),
                new string[0]));

            // ---- 驱动对象 SINUMERIK / StartDrive（手册 5.20-5.23）----
            tools.Add(Tool("tia_list_drive_objects",
                "列出项目中的驱动对象（SINAMICS StartDrive / SINUMERIK）及其可用类型。",
                new JObject(),
                new string[0]));

            // ---- 库类型版本管理（手册 5.6.10）----
            tools.Add(Tool("tia_list_library_types",
                "列出全局库中的所有类型及其版本（需先调用 tia_open_library 打开全局库）。",
                new JObject(),
                new string[0]));

            // ===================================================
            // 第二轮补全（手册逐章核对后剩余功能）
            // ===================================================

            // ---- 工艺对象扩展（手册 5.11.4）----
            tools.Add(Tool("tia_delete_technology_object",
                "删除指定的工艺对象。",
                new JObject { ["name"] = Str("工艺对象名称") },
                new[] { "name" }));

            tools.Add(Tool("tia_get_technology_parameter",
                "读取指定工艺对象的一个参数值。",
                new JObject
                {
                    ["name"] = Str("工艺对象名称"),
                    ["param"] = Str("参数名（属性名）")
                },
                new[] { "name", "param" }));

            tools.Add(Tool("tia_list_technology_parameters",
                "列出指定工艺对象的所有参数（属性）名称与当前值。",
                new JObject { ["name"] = Str("工艺对象名称") },
                new[] { "name" }));

            // ---- 创建主副本（手册 5.6.15）----
            tools.Add(Tool("tia_create_master_copy",
                "将当前 PLC 软件中的指定块复制为全局库的主副本（需先 tia_open_library）。",
                new JObject
                {
                    ["blockName"] = Str("要复制到库的块名称"),
                    ["masterCopyName"] = Str("主副本名称（可空，默认同块名）")
                },
                new[] { "blockName" }));

            // ---- OPC UA 用户删除（手册 5.17）----
            tools.Add(Tool("tia_delete_opcua_user",
                "删除指定的 OPC UA 认证用户。",
                new JObject { ["userName"] = Str("用户名（必填）") },
                new[] { "userName" }));

            // ---- 只读打开项目 / 只读检测（手册 5.3）----
            tools.Add(Tool("tia_open_project_readonly",
                "以只读模式打开一个博途项目。",
                new JObject { ["projectPath"] = Str("项目文件路径") },
                new[] { "projectPath" }));

            tools.Add(Tool("tia_get_project_readonly",
                "检测当前项目是否以只读模式打开。",
                new JObject(),
                new string[0]));

            // ---- 批量设置硬件参数（手册 5.9 / 5.10）----
            tools.Add(Tool("tia_set_hardware_parameter",
                "设置设备项的硬件属性（如 IP 地址、名称等）。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称"),
                    ["paramName"] = Str("属性名"),
                    ["paramValue"] = Str("属性值")
                },
                new[] { "deviceName", "paramName", "paramValue" }));

            // ---- 变量表导出/导入（手册 第6章）----
            tools.Add(Tool("tia_export_tag_table",
                "导出指定 PLC 变量表到磁盘 XML 文件。",
                new JObject
                {
                    ["tableName"] = Str("变量表名称"),
                    ["targetDir"] = Str("导出目录（可空，默认文档/TiaOpennessExports）")
                },
                new[] { "tableName" }));

            tools.Add(Tool("tia_import_tag_table",
                "从磁盘 XML 文件导入 PLC 变量表。",
                new JObject { ["filePath"] = Str("XML 文件路径") },
                new[] { "filePath" }));

            // ---- 启动块编辑器（手册 5.11.3.27）----
            tools.Add(Tool("tia_open_block_editor",
                "在 TIA Portal 中启动指定块的编辑器（需图形界面模式 --with-ui）。",
                new JObject { ["blockName"] = Str("程序块名称") },
                new[] { "blockName" }));

            // ---- HMI 画面导入（手册 第6章）----
            tools.Add(Tool("tia_import_hmi_screen",
                "从磁盘 XML 文件导入 HMI 画面到指定 HMI 设备。",
                new JObject
                {
                    ["filePath"] = Str("XML 文件路径"),
                    ["deviceName"] = Str("HMI 设备名称（可空，默认第一个 HMI 设备）")
                },
                new[] { "filePath" }));

            // ---- HMI 文本列表（手册 5.12）----
            tools.Add(Tool("tia_list_hmi_textlists",
                "列出 HMI 设备中的所有文本列表。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空，默认所有 HMI 设备）") },
                new string[0]));

            // ---- HMI 连接列表（手册 5.12）----
            tools.Add(Tool("tia_list_hmi_connections",
                "列出 HMI 设备中的所有连接（HMI 到 PLC 的通信连接）。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空，默认所有 HMI 设备）") },
                new string[0]));

            // ---- 多用户会话操作（手册 5.15）----
            tools.Add(Tool("tia_submit_multiuser",
                "提交当前多用户项目的更改到服务器。",
                new JObject(),
                new string[0]));

            // ---- 变量组（手册 5.11.5.5）----
            tools.Add(Tool("tia_create_tag_group",
                "在指定变量表中创建变量组。",
                new JObject
                {
                    ["tableName"] = Str("变量表名称"),
                    ["groupName"] = Str("变量组名称")
                },
                new[] { "tableName", "groupName" }));

            // ===================================================
            // 第三轮补全（手册逐章深度核对后剩余 19 项）
            // ===================================================

            // ---- 删除子网（手册 5.8.3）----
            tools.Add(Tool("tia_delete_subnet",
                "删除指定的子网。",
                new JObject { ["subnetName"] = Str("子网名称") },
                new[] { "subnetName" }));

            // ---- 拔出模块（手册 5.10.7）----
            tools.Add(Tool("tia_unplug_module",
                "从设备机架中拔出（删除）指定插槽上的模块。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称"),
                    ["slotNumber"] = Num("插槽编号")
                },
                new[] { "deviceName", "slotNumber" }));

            // ---- 导出/导入 UDT（手册 第6章）----
            tools.Add(Tool("tia_export_udt",
                "导出指定 UDT 到磁盘 XML 文件。",
                new JObject
                {
                    ["udtName"] = Str("UDT 名称"),
                    ["targetDir"] = Str("导出目录（可空，默认文档/TiaOpennessExports）")
                },
                new[] { "udtName" }));

            tools.Add(Tool("tia_import_udt",
                "从磁盘 XML 文件导入 UDT。",
                new JObject { ["filePath"] = Str("XML 文件路径") },
                new[] { "filePath" }));

            // ---- 删除主副本（手册 5.6.14）----
            tools.Add(Tool("tia_delete_master_copy",
                "从全局库中删除指定的主副本。",
                new JObject { ["masterCopyName"] = Str("主副本名称") },
                new[] { "masterCopyName" }));

            // ---- 库语言列表（手册 5.6.3）----
            tools.Add(Tool("tia_list_library_languages",
                "列出当前已打开全局库支持的语言列表。",
                new JObject(),
                new string[0]));

            // ---- 从项目更新库类型（手册 5.6.12）----
            tools.Add(Tool("tia_update_library_type",
                "用当前 PLC 软件中的指定类型更新全局库中的同名类型版本。",
                new JObject { ["typeName"] = Str("类型名称") },
                new[] { "typeName" }));

            // ---- 清理库（手册 5.6.7）----
            tools.Add(Tool("tia_cleanup_library",
                "清理全局库中未使用的冗余内容。",
                new JObject(),
                new string[0]));

            // ---- HMI 图形列表（手册 5.12）----
            tools.Add(Tool("tia_list_hmi_graphic_lists",
                "列出 HMI 设备中的所有图形列表。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空，默认所有 HMI 设备）") },
                new string[0]));

            // ---- HMI VB 脚本列表（手册 5.12）----
            tools.Add(Tool("tia_list_hmi_vb_scripts",
                "列出 HMI 设备中的所有 VB 脚本。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空，默认所有 HMI 设备）") },
                new string[0]));

            // ---- Syslog 配置（手册 5.11.1.9）----
            tools.Add(Tool("tia_get_syslog_config",
                "读取 PLC 的 Syslog 系统日志配置信息。",
                new JObject(),
                new string[0]));

            // ---- TLS 配置（手册 5.11.1.11）----
            tools.Add(Tool("tia_get_tls_config",
                "读取 PLC 的 TLS 通信安全配置信息。",
                new JObject(),
                new string[0]));

            // ---- VCI 工作区映射详情（手册 5.14）----
            tools.Add(Tool("tia_list_vci_workspace_mappings",
                "列出 VCI 版本控制工作区的映射详细信息（本地路径→远程路径）。",
                new JObject(),
                new string[0]));

            // ---- 多用户锁定状态（手册 5.15）----
            tools.Add(Tool("tia_get_multiuser_lock_state",
                "查询多用户项目中对象的锁定状态。",
                new JObject(),
                new string[0]));

            // ---- 故障安全单元列表（手册 5.11.7）----
            tools.Add(Tool("tia_list_failsafe_units",
                "列出 PLC 软件下的所有故障安全（F）单元。",
                new JObject(),
                new string[0]));

            // ---- 外部源文件列表（手册 5.11.3.19）----
            tools.Add(Tool("tia_list_external_sources",
                "列出 PLC 软件中的所有外部源文件（ExternalSources）。",
                new JObject(),
                new string[0]));

            // ---- CCDX 传输区（手册 5.8.10）----
            tools.Add(Tool("tia_list_ccdx_transfer_areas",
                "列出 PROFINET/Profibus IO 系统中的 CCDX 传输区（IO 通信区）。",
                new JObject(),
                new string[0]));

            // ---- 移动设备项到另一插槽（手册 5.10.4）----
            tools.Add(Tool("tia_move_device_item",
                "将设备项从当前插槽移动到目标插槽。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称"),
                    ["fromSlot"] = Num("源插槽编号"),
                    ["toSlot"] = Num("目标插槽编号")
                },
                new[] { "deviceName", "fromSlot", "toSlot" }));

            // ---- 在线连接参数（手册 5.11.2.3）----
            tools.Add(Tool("tia_get_online_connection_parameters",
                "读取 PLC 的在线连接参数（接口地址、机架/槽等）。",
                new JObject(),
                new string[0]));

            // ===================================================
            // 第四轮补全（手册深度核对后剩余 20 项）
            // ===================================================

            // ---- 复制设备项（手册 5.10.6）----
            tools.Add(Tool("tia_copy_device_item",
                "将设备中指定插槽的模块复制到另一插槽。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称"),
                    ["fromSlot"] = Num("源插槽编号"),
                    ["toSlot"] = Num("目标插槽编号")
                },
                new[] { "deviceName", "fromSlot", "toSlot" }));

            // ---- 读取设备项地址/HW标识符（手册 5.10.9-10）----
            tools.Add(Tool("tia_get_device_item_addresses",
                "读取设备中所有模块的 IO 地址和 HW 标识符。",
                new JObject { ["deviceName"] = Str("设备名称（可空，默认所有设备）") },
                new string[0]));

            // ---- 模块通道枚举（手册 5.10.12）----
            tools.Add(Tool("tia_list_module_channels",
                "枚举设备中所有模块的 I/O 通道。",
                new JObject { ["deviceName"] = Str("设备名称（可空，默认所有设备）") },
                new string[0]));

            // ---- 端口互连（手册 5.8.6）----
            tools.Add(Tool("tia_list_port_interconnections",
                "列出设备间的端口互连（网络拓扑连接）。",
                new JObject(),
                new string[0]));

            // ---- PROFINET 设备名称设置（手册 5.8.9）----
            tools.Add(Tool("tia_set_profinet_device_name",
                "设置 PROFINET 设备的设备名称。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称"),
                    ["profinetName"] = Str("PROFINET 设备名称")
                },
                new[] { "deviceName", "profinetName" }));

            // ---- 下载到 Windows 文件夹（手册 5.11.1.5）----
            tools.Add(Tool("tia_download_to_folder",
                "将 PLC 系统软件下载到 Windows 文件夹（离线文件系统）。",
                new JObject { ["targetDir"] = Str("目标文件夹路径（可空）") },
                new string[0]));

            // ---- 更新 PLC 程序（手册 5.11.1.14）----
            tools.Add(Tool("tia_update_plc_program",
                "在线更新 PLC 程序（不停机更新）。",
                new JObject(),
                new string[0]));

            // ---- 分配 PC 接口（手册 5.11.1.7）----
            tools.Add(Tool("tia_assign_pc_interface",
                "读取/设置 PG/PC 接口配置。",
                new JObject { ["interfaceName"] = Str("接口名称（可空，仅读取时留空）") },
                new string[0]));

            // ---- ProDiag-FB（手册 5.11.3.20）----
            tools.Add(Tool("tia_create_prodiag_fb",
                "创建 ProDiag 功能块（需安装 ProDiag 选件）。",
                new JObject
                {
                    ["blockName"] = Str("块名称"),
                    ["fbNumber"] = Str("FB 编号")
                },
                new[] { "blockName", "fbNumber" }));

            // ---- HMI 周期列表（手册 5.12）----
            tools.Add(Tool("tia_list_hmi_cycles",
                "列出 HMI 设备的画面/任务周期。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空，默认所有 HMI 设备）") },
                new string[0]));

            // ---- 比较库（手册 5.6.4）----
            tools.Add(Tool("tia_compare_library",
                "比较当前打开的全局库与另一个库文件的差异。",
                new JObject { ["otherLibraryPath"] = Str("另一个库文件路径(.alxx)") },
                new[] { "otherLibraryPath" }));

            // ---- 统一项目库（手册 5.6.8）----
            tools.Add(Tool("tia_unify_project_library",
                "将项目库与全局库进行统一（同步类型版本）。",
                new JObject(),
                new string[0]));

            // ---- 库报警文本列表（手册 5.6.17）----
            tools.Add(Tool("tia_list_library_alarm_textlists",
                "列出全局库中的报警文本列表。",
                new JObject(),
                new string[0]));

            // ---- 事务处理（手册 5.2.20）----
            tools.Add(Tool("tia_begin_transaction",
                "开始事务（在事务中执行批量操作保证一致性）。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_commit_transaction",
                "提交当前事务。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_rollback_transaction",
                "回滚当前事务。",
                new JObject(),
                new string[0]));

            // ---- 版本信息查询（手册 5.2.6）----
            tools.Add(Tool("tia_get_tia_portal_version",
                "读取当前 TIA Portal 实例的版本信息。",
                new JObject(),
                new string[0]));

            // ---- 会话版本查询（纯静态，不加载 Openness，可安全预查询）----
            tools.Add(Tool("tia_session_version",
                "查询当前 MCP 会话已锁定的 Openness 内核版本与目标版本（不加载 Openness）。",
                new JObject(),
                new string[0]));

            // ---- 冗余设置（手册 5.8.11）----
            tools.Add(Tool("tia_get_redundancy_info",
                "读取 PROFINET 冗余系统配置信息。",
                new JObject(),
                new string[0]));

            // ---- 删除 OPC UA 服务器接口（手册 5.17）----
            tools.Add(Tool("tia_delete_opcua_interface",
                "删除指定的 OPC UA 服务器接口。",
                new JObject { ["interfaceName"] = Str("接口名称") },
                new[] { "interfaceName" }));

            // ---- HMI 变量组（手册 5.12）----
            tools.Add(Tool("tia_create_hmi_tag_group",
                "在指定 HMI 变量表中创建变量组。",
                new JObject
                {
                    ["deviceName"] = Str("HMI 设备名称（可空）"),
                    ["tableName"] = Str("变量表名称"),
                    ["groupName"] = Str("变量组名称")
                },
                new[] { "tableName", "groupName" }));

            // ---- 导入外部源文件（手册 5.11.3.19）----
            tools.Add(Tool("tia_import_external_source",
                "将外部源文件导入到 PLC 软件。",
                new JObject { ["filePath"] = Str("源文件路径") },
                new[] { "filePath" }));

            // ---- 删除外部源文件（手册 5.11.3.19）----
            tools.Add(Tool("tia_delete_external_source",
                "从 PLC 软件中删除指定的外部源文件。",
                new JObject { ["sourceName"] = Str("源文件名称") },
                new[] { "sourceName" }));

            // ===================================================
            // 第五轮补全（手册边缘功能 12 项）
            // ===================================================

            // ---- 事件处理程序（手册 5.2.16）----
            tools.Add(Tool("tia_list_portal_events",
                "列出 TIA Portal / Project 支持的可订阅事件类型。",
                new JObject(),
                new string[0]));

            // ---- 诊断接口（手册 5.2.18）----
            tools.Add(Tool("tia_get_portal_diagnostics",
                "读取 TIA Portal 诊断接口信息。",
                new JObject(),
                new string[0]));

            // ---- 编译工艺对象（手册 5.11.4.9）----
            tools.Add(Tool("tia_compile_technology_object",
                "单独编译指定的工艺对象。",
                new JObject { ["name"] = Str("工艺对象名称") },
                new[] { "name" }));

            // ---- 导出工艺对象（手册 第6章）----
            tools.Add(Tool("tia_export_technology_object",
                "导出指定工艺对象到磁盘 XML 文件。",
                new JObject
                {
                    ["name"] = Str("工艺对象名称"),
                    ["targetDir"] = Str("导出目录（可空，默认文档/TiaOpennessExports）")
                },
                new[] { "name" }));

            // ---- 主密码下载（手册 5.11.1.4）----
            tools.Add(Tool("tia_download_with_master_password",
                "使用主密码将 PLC 安全配置下载到设备。",
                new JObject { ["password"] = Str("主密码") },
                new[] { "password" }));

            // ---- PLC 访问级别（手册 5.11.1.8）----
            tools.Add(Tool("tia_get_plc_access_level",
                "读取 PLC 的访问级别和保护信息。",
                new JObject(),
                new string[0]));

            // ---- HMI Unified 报警类/日志（手册 5.13）----
            tools.Add(Tool("tia_list_hmi_unified_alarm_classes",
                "列出 HMI Unified 设备的报警类与日志配置。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空）") },
                new string[0]));

            // ---- HMI Unified 数据日志（手册 5.13）----
            tools.Add(Tool("tia_list_hmi_unified_data_logs",
                "列出 HMI Unified 设备的数据日志配置。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空）") },
                new string[0]));

            // ---- HMI Unified 系统变量（手册 5.13）----
            tools.Add(Tool("tia_list_hmi_unified_system_variables",
                "列出 HMI Unified 设备的系统变量。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空）") },
                new string[0]));

            // ---- HMI Unified 工厂模型（手册 5.13）----
            tools.Add(Tool("tia_get_hmi_unified_plant_model",
                "列出 HMI Unified 设备的工厂模型信息。",
                new JObject { ["deviceName"] = Str("HMI 设备名称（可空）") },
                new string[0]));

            // ---- VCI 工作区语言（手册 5.14）----
            tools.Add(Tool("tia_list_vci_workspace_languages",
                "读取 VCI 版本控制工作区的语言设置。",
                new JObject(),
                new string[0]));

            // ---- 域设置（手册 5.8.8）----
            tools.Add(Tool("tia_get_profinet_domain_settings",
                "读取 PROFINET 域设置（安全域/实时域配置）。",
                new JObject(),
                new string[0]));

            // ---- 端口互连属性设置（手册 5.5）----
            tools.Add(Tool("tia_set_port_interconnection_property",
                "设置端口到端口互连的某个可组态属性。",
                new JObject
                {
                    ["deviceName"] = Str("设备名称"),
                    ["portName"] = Str("端口名称（可用名称或类型名匹配）"),
                    ["propertyName"] = Str("属性名称"),
                    ["value"] = Str("属性值")
                },
                new[] { "deviceName", "portName", "propertyName", "value" }));

            // ---- OB 优先级设置（手册 5.11.3.27）----
            tools.Add(Tool("tia_set_ob_priority",
                "设置组织块(OB)的优先级。",
                new JObject
                {
                    ["blockName"] = Str("组织块名称"),
                    ["priority"] = Num("优先级数值（如 1）")
                },
                new[] { "blockName", "priority" }));

            // ---- HMI Unified 边缘功能（手册 5.13）----
            tools.Add(Tool("tia_list_hmi_unified_logging_tags",
                "列出 HMI Unified 设备的日志变量标签(LoggingTags)。需 WinCC Unified 选件。",
                new JObject
                {
                    ["deviceName"] = Str("可选：HMI 设备名；留空则枚举所有 HMI 设备")
                },
                new string[0]));

            tools.Add(Tool("tia_get_hmi_unified_runtime_settings",
                "读取 HMI Unified 设备的运行时设置(RuntimeSettings)。需 WinCC Unified 选件。",
                new JObject
                {
                    ["deviceName"] = Str("可选：HMI 设备名；留空则枚举所有 HMI 设备")
                },
                new string[0]));

            tools.Add(Tool("tia_list_hmi_unified_analog_alarms",
                "列出 HMI Unified 设备的模拟量报警配置。需 WinCC Unified 选件。",
                new JObject
                {
                    ["deviceName"] = Str("可选：HMI 设备名；留空则枚举所有 HMI 设备")
                },
                new string[0]));

            tools.Add(Tool("tia_list_hmi_unified_discrete_alarms",
                "列出 HMI Unified 设备的离散报警配置。需 WinCC Unified 选件。",
                new JObject
                {
                    ["deviceName"] = Str("可选：HMI 设备名；留空则枚举所有 HMI 设备")
                },
                new string[0]));

            tools.Add(Tool("tia_get_hmi_unified_script_dynamization",
                "读取 HMI Unified 设备的脚本动态化配置。需 WinCC Unified 选件。",
                new JObject
                {
                    ["deviceName"] = Str("可选：HMI 设备名；留空则枚举所有 HMI 设备")
                },
                new string[0]));

            // ---- UMC 密码策略（手册 5.16）----
            tools.Add(Tool("tia_get_umc_password_policy",
                "读取 UMC 服务器的密码策略（最小长度/复杂度等）。密码策略通常由 UMC 服务器统一管理。",
                new JObject(),
                new string[0]));

            // ---- 驱动边缘功能（手册 5.21，StartDrive 选件包）----
            tools.Add(Tool("tia_get_drive_bico_parameters",
                "读取驱动对象的 BICO 参数(互联参数)配置。需 StartDrive 选件包。",
                new JObject
                {
                    ["deviceName"] = Str("可选：驱动设备名；留空则枚举所有驱动设备")
                },
                new string[0]));

            tools.Add(Tool("tia_get_drive_telegram_config",
                "读取驱动对象的报文(Telegram)配置。需 StartDrive 选件包。",
                new JObject
                {
                    ["deviceName"] = Str("可选：驱动设备名；留空则枚举所有驱动设备")
                },
                new string[0]));

            tools.Add(Tool("tia_get_drive_motor_encoder_config",
                "读取驱动对象的电机/编码器配置。需 StartDrive 选件包。",
                new JObject
                {
                    ["deviceName"] = Str("可选：驱动设备名；留空则枚举所有驱动设备")
                },
                new string[0]));

            // ---- 库类型默认版本（手册 5.6）----
            tools.Add(Tool("tia_set_library_type_default_version",
                "设置全局库中某个类型的默认版本。需先用 tia_open_library 打开全局库。",
                new JObject
                {
                    ["typeName"] = Str("库中的类型名称"),
                    ["version"] = Str("要设为默认的版本号")
                },
                new[] { "typeName", "version" }));

            // ---- 块下载绑定密码（手册 5.11.1）----
            tools.Add(Tool("tia_set_block_download_password",
                "为后续下载绑定块保护密码（下载时自动提供块保护密码）。也可改用 tia_download 的 password 参数。",
                new JObject
                {
                    ["password"] = Str("块保护密码"),
                    ["deviceName"] = Str("可选：目标设备名；留空则自动定位 CPU")
                },
                new[] { "password" }));

            // ---- 硬件 CAx/AML 导入导出（手册 6.5）----
            tools.Add(Tool("tia_export_cax",
                "导出项目或设备的 CAx/AML 硬件组态数据（AML 文件）。scope=project 导出整个项目，scope=device 导出单个设备。",
                new JObject
                {
                    ["scope"] = Str("导出范围：project（默认）或 device"),
                    ["exportPath"] = Str("可选：导出目录；留空则用默认导出目录"),
                    ["deviceName"] = Str("scope=device 时必填：设备名"),
                    ["logPath"] = Str("可选：日志文件路径")
                },
                new string[0]));

            tools.Add(Tool("tia_import_cax",
                "从 AML 文件导入 CAx/AML 硬件组态数据到项目。",
                new JObject
                {
                    ["filePath"] = Str("AML 导入文件路径"),
                    ["importOption"] = Str("可选：导入选项 moveToParkingLot(默认)/overwriteTiaDevice/retainTiaDevice"),
                    ["logPath"] = Str("可选：日志文件路径")
                },
                new[] { "filePath" }));

            // ---- HMI 数据导出/导入补全（手册 6.3）----
            tools.Add(Tool("tia_export_hmi_data",
                "导出 HMI 设备的某类数据到 XML：变量表(tagTable)/文本列表(textList)/图形列表(graphicList)/连接(connection)/周期(cycle)/VB脚本(vbScript)。",
                new JObject
                {
                    ["dataType"] = Str("数据类型：tagTable/textList/graphicList/connection/cycle/vbScript"),
                    ["deviceName"] = Str("可选：HMI 设备名；留空取第一个"),
                    ["targetDir"] = Str("可选：导出目录；留空用默认")
                },
                new[] { "dataType" }));

            tools.Add(Tool("tia_import_hmi_data",
                "从 XML 导入 HMI 设备的某类数据：变量表/文本列表/图形列表/连接/周期/画面(screen)。",
                new JObject
                {
                    ["dataType"] = Str("数据类型：tagTable/textList/graphicList/connection/cycle/screen"),
                    ["filePath"] = Str("XML 导入文件路径"),
                    ["deviceName"] = Str("可选：HMI 设备名；留空取第一个")
                },
                new[] { "dataType", "filePath" }));

            // ---- Safety 写入操作（手册 5.27）----
            tools.Add(Tool("tia_set_safety_password",
                "设置 Safety 安全离线程序密码。需 F-CPU 且已启用 Safety。",
                new JObject
                {
                    ["newPassword"] = Str("新的安全离线程序密码")
                },
                new[] { "newPassword" }));

            tools.Add(Tool("tia_revoke_safety_password",
                "撤销 Safety 安全离线程序密码（需提供当前密码）。",
                new JObject
                {
                    ["currentPassword"] = Str("当前安全离线程序密码")
                },
                new[] { "currentPassword" }));

            tools.Add(Tool("tia_login_safety",
                "登录到 Safety 安全离线程序（需提供当前密码）。",
                new JObject
                {
                    ["currentPassword"] = Str("当前安全离线程序密码")
                },
                new[] { "currentPassword" }));

            tools.Add(Tool("tia_logoff_safety",
                "登出 Safety 安全离线程序。",
                new JObject(),
                new string[0]));

            tools.Add(Tool("tia_print_safety",
                "生成 Safety 安全程序打印输出（PDF/XPS）。",
                new JObject
                {
                    ["printer"] = Str("可选：打印设备 pdf(默认) 或 xps"),
                    ["targetPath"] = Str("可选：输出文件路径；留空用默认目录"),
                    ["documentName"] = Str("可选：文档名称"),
                    ["option"] = Str("可选：打印选项 all(默认) 或 compact")
                },
                new string[0]));

            // ---- PLC 报警类别导出/导入（手册 6.4.2.22）----
            tools.Add(Tool("tia_export_plc_alarm_classes",
                "导出 PLC 报警类别(AlarmClass)到 XML 文件。",
                new JObject
                {
                    ["targetDir"] = Str("可选：导出目录；留空用默认")
                },
                new string[0]));

            tools.Add(Tool("tia_import_plc_alarm_classes",
                "从 XML 文件导入 PLC 报警类别(AlarmClass)。",
                new JObject
                {
                    ["filePath"] = Str("XML 导入文件路径")
                },
                new[] { "filePath" }));

            // ---- Teamcenter 连接探测（手册 5.4）----
            tools.Add(Tool("tia_get_teamcenter_connection",
                "探测 Teamcenter Gateway 的连接状态与可用类型。连接/签入签出等操作需安装选件包。",
                new JObject(),
                new string[0]));

            // ---- PLC 报警文本 XLSX 导出/导入（手册 6.4.2.19 + 6.4.2.21）----
            tools.Add(Tool("tia_export_plc_alarm_texts",
                "导出 PLC 报警文本到 XLSX。mode=list 导出报警文本列表，mode=instance 导出报警实例文本。languages 留空导出全部语言。",
                new JObject
                {
                    ["targetPath"] = Str("可选：导出文件路径；留空用默认目录"),
                    ["mode"] = Str("可选：list(默认，报警文本列表) 或 instance(报警实例文本)"),
                    ["languages"] = Str("可选：语言文化名(逗号分隔，如 zh-CN,en-US)；留空=全部")
                },
                new string[0]));

            tools.Add(Tool("tia_import_plc_alarm_texts",
                "从 XLSX 导入 PLC 报警文本。mode=list 导入报警文本列表，mode=instance 导入报警实例文本。",
                new JObject
                {
                    ["filePath"] = Str("XLSX 导入文件路径"),
                    ["mode"] = Str("可选：list(默认) 或 instance"),
                    ["languages"] = Str("可选：语言文化名(逗号分隔)；留空=全部")
                },
                new[] { "filePath" }));

            // ---- OPC UA XML 导出（手册 6.4.2.29）----
            tools.Add(Tool("tia_export_opcua_xml",
                "以 OPC UA XML 格式导出 CPU 设备项的数据。需项目已配置 OPC UA 服务器接口。",
                new JObject
                {
                    ["deviceName"] = Str("可选：设备名；留空自动定位 CPU"),
                    ["targetPath"] = Str("可选：导出文件路径；留空用默认目录")
                },
                new string[0]));

            // ---- 监视表/强制表访问规则（手册 5.11.2.14 / 6.4.2.26）----
            tools.Add(Tool("tia_list_watch_force_tables",
                "列出 CPU 的监视表(Watchtable)和强制表(Forcetable)访问规则。",
                new JObject
                {
                    ["deviceName"] = Str("可选：设备名；留空自动定位 CPU")
                },
                new string[0]));

            // ---- SimaticML 文档信息导出（手册 6.4.2.20）----
            tools.Add(Tool("tia_export_simatic_ml",
                "将指定块的文档信息导出为 SimaticML 文件。",
                new JObject
                {
                    ["blockName"] = Str("块名称"),
                    ["targetDir"] = Str("可选：导出目录；留空用默认")
                },
                new[] { "blockName" }));

            // ---- 证书管理（手册 5.11.2.15）----
            tools.Add(Tool("tia_import_certificate",
                "导入证书文件到 CPU 设备项的本地证书库。",
                new JObject
                {
                    ["filePath"] = Str("证书文件路径(.cer/.pfx 等)"),
                    ["password"] = Str("可选：含私钥证书的密码"),
                    ["deviceName"] = Str("可选：设备名；留空自动定位 CPU")
                },
                new[] { "filePath" }));

            tools.Add(Tool("tia_export_certificate",
                "导出 CPU 设备项上的指定证书到文件。先用 tia_get_certificate_info 查证书 ID。",
                new JObject
                {
                    ["certId"] = Str("证书 ID（数字，见 tia_get_certificate_info）"),
                    ["targetPath"] = Str("可选：导出文件路径；留空用默认目录"),
                    ["format"] = Str("可选：导出格式 cer(默认) 或 der"),
                    ["deviceName"] = Str("可选：设备名；留空自动定位 CPU")
                },
                new[] { "certId" }));

            tools.Add(Tool("tia_delete_certificate",
                "删除 CPU 设备项上的指定证书。先用 tia_get_certificate_info 查证书 ID。",
                new JObject
                {
                    ["certId"] = Str("证书 ID（数字）"),
                    ["deviceName"] = Str("可选：设备名；留空自动定位 CPU")
                },
                new[] { "certId" }));

            // ---- 软件单元创建/删除（手册 5.11.6）----
            tools.Add(Tool("tia_create_software_unit",
                "创建一个软件单元(SoftwareUnit)。用于组织块的命名空间与归属。",
                new JObject
                {
                    ["unitName"] = Str("软件单元名称")
                },
                new[] { "unitName" }));

            tools.Add(Tool("tia_delete_software_unit",
                "删除一个软件单元(SoftwareUnit)。",
                new JObject
                {
                    ["unitName"] = Str("软件单元名称")
                },
                new[] { "unitName" }));

            // ---- 更新模块描述（手册 5.11.2.19）----
            tools.Add(Tool("tia_update_module_description",
                "更新 CPU 设备项的模块描述（GSD 模块描述更新）。需要已安装 GSD 的设备。",
                new JObject
                {
                    ["deviceName"] = Str("可选：设备名；留空则枚举所有设备")
                },
                new string[0]));

            // =====================================================================
            // 未覆盖功能补齐：P0/P1/P2 见 docs/未覆盖功能补齐计划.md
            // 每个工具都通过反射探测本机 DLL；若不支持会返回可读的“不支持”说明。
            // =====================================================================

            // P0-1 监视表 CRUD
            tools.Add(Tool("tia_create_watch_table",
                "创建监视表。若 CPU 或 TIA 版本不支持，将返回说明。",
                new JObject { ["tableName"] = Str("监视表名称") },
                new[] { "tableName" }));
            tools.Add(Tool("tia_delete_watch_table",
                "删除指定监视表。",
                new JObject { ["tableName"] = Str("监视表名称") },
                new[] { "tableName" }));
            tools.Add(Tool("tia_add_watch_entry",
                "向监视表新增一条条目。dataType/displayFormat 均可选。",
                new JObject
                {
                    ["tableName"] = Str("监视表名称"),
                    ["address"] = Str("地址/变量，例如 %DB1.DBW0 或 MyDB.Var1"),
                    ["dataType"] = Str("可选：显示的数据类型"),
                    ["displayFormat"] = Str("可选：Hex/Dec/Bin/Automatic 等")
                },
                new[] { "tableName", "address" }));

            // P0-2 强制表 CRUD
            tools.Add(Tool("tia_create_force_table",
                "创建强制表（每 CPU 通常只有一张）。",
                new JObject { ["tableName"] = Str("强制表名称") },
                new[] { "tableName" }));
            tools.Add(Tool("tia_force_variable",
                "强制某个变量到指定值。",
                new JObject
                {
                    ["tableName"] = Str("强制表名称"),
                    ["address"] = Str("地址/变量"),
                    ["dataType"] = Str("可选：数据类型"),
                    ["value"] = Str("强制值")
                },
                new[] { "tableName", "address", "value" }));
            tools.Add(Tool("tia_unforce_variable",
                "取消对某地址的强制。",
                new JObject
                {
                    ["tableName"] = Str("强制表名称"),
                    ["address"] = Str("地址/变量")
                },
                new[] { "tableName", "address" }));

            // P0-3 HMI 画面控件编辑
            tools.Add(Tool("tia_add_hmi_control",
                "在指定 HMI 画面新增控件（如 Button/IOField/Rectangle 等）。",
                new JObject
                {
                    ["deviceName"] = Str("可选：HMI 设备名"),
                    ["screenName"] = Str("画面名称"),
                    ["controlType"] = Str("控件类型名，如 Button/IOField/Rectangle"),
                    ["controlName"] = Str("可选：控件名称")
                },
                new[] { "screenName", "controlType" }));
            tools.Add(Tool("tia_set_hmi_control_property",
                "设置 HMI 控件属性（如 Left/Top/Width/Height/Text）。",
                new JObject
                {
                    ["deviceName"] = Str("可选：HMI 设备名"),
                    ["screenName"] = Str("画面名称"),
                    ["controlName"] = Str("控件名称"),
                    ["propName"] = Str("属性名"),
                    ["value"] = Str("属性值（字符串，函数内部按类型转换）")
                },
                new[] { "screenName", "controlName", "propName", "value" }));
            tools.Add(Tool("tia_delete_hmi_control",
                "删除 HMI 画面中的控件。",
                new JObject
                {
                    ["deviceName"] = Str("可选：HMI 设备名"),
                    ["screenName"] = Str("画面名称"),
                    ["controlName"] = Str("控件名称")
                },
                new[] { "screenName", "controlName" }));

            // P0-4 SiVArc
            tools.Add(Tool("tia_create_sivarc_rule_group",
                "创建 SiVArc 规则组。需要 SiVArc 选件。",
                new JObject { ["groupName"] = Str("规则组名") },
                new[] { "groupName" }));
            tools.Add(Tool("tia_create_sivarc_rule",
                "在规则组中新建 SiVArc 规则。",
                new JObject
                {
                    ["groupName"] = Str("规则组名"),
                    ["ruleName"] = Str("规则名"),
                    ["ruleExpression"] = Str("规则表达式")
                },
                new[] { "groupName", "ruleName" }));
            tools.Add(Tool("tia_generate_sivarc_screens",
                "执行 SiVArc 画面自动生成。",
                new JObject(), new string[0]));

            // P1-1 Teamcenter
            tools.Add(Tool("tia_connect_teamcenter",
                "连接 Teamcenter。需要 Teamcenter Gateway。",
                new JObject
                {
                    ["serverUrl"] = Str("Teamcenter 服务器地址"),
                    ["userName"] = Str("用户名"),
                    ["password"] = Str("密码")
                },
                new[] { "serverUrl", "userName", "password" }));
            tools.Add(Tool("tia_disconnect_teamcenter",
                "断开 Teamcenter 连接。",
                new JObject(), new string[0]));
            tools.Add(Tool("tia_save_to_teamcenter",
                "将当前项目保存到 Teamcenter。",
                new JObject
                {
                    ["itemId"] = Str("可选：Teamcenter 项目 Item ID"),
                    ["comment"] = Str("可选：备注")
                },
                new string[0]));
            tools.Add(Tool("tia_checkin_teamcenter",
                "签入项目到 Teamcenter。",
                new JObject { ["comment"] = Str("可选：签入备注") },
                new string[0]));
            tools.Add(Tool("tia_checkout_teamcenter",
                "自 Teamcenter 签出项目。",
                new JObject { ["itemId"] = Str("Item ID") },
                new[] { "itemId" }));
            tools.Add(Tool("tia_search_teamcenter",
                "在 Teamcenter 中搜索。",
                new JObject { ["query"] = Str("搜索关键字/查询串") },
                new[] { "query" }));

            // P1-2/3/4 Web/Syslog/TLS 写入
            tools.Add(Tool("tia_set_web_server_config",
                "写入 Web 服务器配置。propValues 使用 'k1=v1,k2=v2' 格式。",
                new JObject { ["propValues"] = Str("配置项，如 Enabled=true,UseHttps=true") },
                new[] { "propValues" }));
            tools.Add(Tool("tia_set_web_server_user",
                "创建/更新 Web 服务器用户。",
                new JObject
                {
                    ["userName"] = Str("用户名"),
                    ["password"] = Str("密码"),
                    ["permissions"] = Str("可选：权限描述")
                },
                new[] { "userName", "password" }));
            tools.Add(Tool("tia_set_syslog_config",
                "写入 Syslog 配置。propValues 使用 'k1=v1,k2=v2' 格式。",
                new JObject { ["propValues"] = Str("配置项") },
                new[] { "propValues" }));
            tools.Add(Tool("tia_set_tls_config",
                "写入 TLS/证书相关配置。propValues 使用 'k1=v1,k2=v2' 格式。",
                new JObject { ["propValues"] = Str("配置项") },
                new[] { "propValues" }));

            // P1-5 UMC 域用户/组
            tools.Add(Tool("tia_create_umc_user",
                "创建 UMC 域用户。工厂方法在旧版本可能未公开。",
                new JObject
                {
                    ["userName"] = Str("用户名"),
                    ["password"] = Str("密码"),
                    ["displayName"] = Str("可选：显示名")
                },
                new[] { "userName", "password" }));
            tools.Add(Tool("tia_create_umc_user_group",
                "创建 UMC 用户组。",
                new JObject
                {
                    ["groupName"] = Str("用户组名"),
                    ["description"] = Str("可选：描述")
                },
                new[] { "groupName" }));

            // P1-6 ProDiag
            tools.Add(Tool("tia_set_prodiag_property",
                "设置 ProDiag-FB 属性（key=value 列表）。",
                new JObject
                {
                    ["blockName"] = Str("ProDiag FB 块名"),
                    ["propValues"] = Str("如 EnableAlarms=true,PriorityGroup=1")
                },
                new[] { "blockName", "propValues" }));
            tools.Add(Tool("tia_list_prodiag_supervisions",
                "列出 ProDiag-FB 的 Supervisions。",
                new JObject { ["blockName"] = Str("ProDiag FB 块名") },
                new[] { "blockName" }));

            // P2-1 样式指南
            tools.Add(Tool("tia_run_styleguide",
                "执行样式指南检查。",
                new JObject { ["ruleSetName"] = Str("可选：规则集名") },
                new string[0]));
            tools.Add(Tool("tia_export_styleguide_rules",
                "导出样式指南规则集。",
                new JObject { ["targetPath"] = Str("可选：导出路径") },
                new string[0]));

            // P2-2 应用测试
            tools.Add(Tool("tia_run_test",
                "执行应用测试用例。",
                new JObject { ["testCaseName"] = Str("测试用例名") },
                new[] { "testCaseName" }));
            tools.Add(Tool("tia_export_test_results",
                "导出应用测试结果。",
                new JObject { ["targetPath"] = Str("可选：导出路径") },
                new string[0]));

            // P2-3 防火墙
            tools.Add(Tool("tia_list_firewall_rules",
                "列出 CPU 上的防火墙规则。",
                new JObject { ["deviceName"] = Str("可选：设备名") },
                new string[0]));
            tools.Add(Tool("tia_set_firewall_rule",
                "新增/更新防火墙规则（key=value 列表）。",
                new JObject
                {
                    ["deviceName"] = Str("可选：设备名"),
                    ["ruleName"] = Str("规则名"),
                    ["propValues"] = Str("如 Action=Allow,Protocol=TCP,Port=502")
                },
                new[] { "ruleName", "propValues" }));

            // P2-4 StartDrive
            tools.Add(Tool("tia_set_drive_parameter",
                "写入驱动参数（key=value 列表）。需 StartDrive 选件。",
                new JObject
                {
                    ["deviceName"] = Str("驱动设备名"),
                    ["propValues"] = Str("如 CurrentLimit=100,SpeedLimit=1500")
                },
                new[] { "deviceName", "propValues" }));
            tools.Add(Tool("tia_set_drive_telegram",
                "设置驱动报文类型。",
                new JObject
                {
                    ["deviceName"] = Str("驱动设备名"),
                    ["telegramType"] = Str("报文类型（枚举名或名称）")
                },
                new[] { "deviceName", "telegramType" }));

            // P2-5 SINUMERIK Safety
            tools.Add(Tool("tia_get_ncu_safety_info",
                "读取 NCU Safety 信息。",
                new JObject { ["deviceName"] = Str("可选：NCU 设备名") },
                new string[0]));
            tools.Add(Tool("tia_set_ncu_safety_param",
                "设置 NCU Safety 参数（key=value 列表）。",
                new JObject
                {
                    ["deviceName"] = Str("NCU 设备名"),
                    ["propValues"] = Str("如 SafetyEnabled=true,PasswordProtection=true")
                },
                new[] { "deviceName", "propValues" }));

            // P2-6 HMI VB 脚本
            tools.Add(Tool("tia_create_hmi_vb_script",
                "创建 HMI VB 脚本。",
                new JObject
                {
                    ["deviceName"] = Str("可选：HMI 设备名"),
                    ["scriptName"] = Str("脚本名"),
                    ["sourceCode"] = Str("可选：脚本源码")
                },
                new[] { "scriptName" }));
            tools.Add(Tool("tia_update_hmi_vb_script",
                "更新 HMI VB 脚本源码。",
                new JObject
                {
                    ["deviceName"] = Str("可选：HMI 设备名"),
                    ["scriptName"] = Str("脚本名"),
                    ["sourceCode"] = Str("新的源码内容")
                },
                new[] { "scriptName", "sourceCode" }));

            // P2-7 多语言文本
            tools.Add(Tool("tia_list_texts",
                "列出项目多语言文本项（当前实现聚焦块 Comment/Title）。",
                new JObject { ["filter"] = Str("可选：文本内容子串过滤") },
                new string[0]));
            tools.Add(Tool("tia_set_text",
                "设置某个块的某种语言的文本值。",
                new JObject
                {
                    ["blockName"] = Str("块名"),
                    ["attribute"] = Str("属性名，如 Comment/Title"),
                    ["cultureName"] = Str("文化名，例如 zh-CN"),
                    ["text"] = Str("要写入的文本")
                },
                new[] { "blockName", "cultureName", "text" }));
            tools.Add(Tool("tia_export_texts",
                "导出项目全部多语言文本为 XLSX。",
                new JObject
                {
                    ["targetPath"] = Str("可选：XLSX 输出路径"),
                    ["languages"] = Str("可选：文化名逗号分隔（如 zh-CN,en-US）")
                },
                new string[0]));
            tools.Add(Tool("tia_import_texts",
                "从 XLSX 导入项目多语言文本。",
                new JObject
                {
                    ["filePath"] = Str("XLSX 文件路径"),
                    ["languages"] = Str("可选：文化名逗号分隔")
                },
                new[] { "filePath" }));

            // P2-8 批量硬件参数
            tools.Add(Tool("tia_set_hardware_parameters",
                "批量写入硬件参数（key=value 列表）。",
                new JObject
                {
                    ["deviceName"] = Str("设备名"),
                    ["propValues"] = Str("如 IpAddress=192.168.0.1,SubnetMask=255.255.255.0")
                },
                new[] { "deviceName", "propValues" }));

            return tools;
        }

        public static (string text, bool isError) Call(string name, JObject args)
        {
            try
            {
                switch (name)
                {
                    case "tia_session_version":
                    {
                        // 纯静态查询：绝不触碰任何 Siemens 类型，保证在全新进程调用它不会提前锁版本。
                        var loaded = OpennessVersionPreference.LoadedVersion;
                        var pin = Environment.GetEnvironmentVariable("TIA_TARGET_VERSION");
                        var result = new JObject
                        {
                            ["opennessLoaded"] = loaded.HasValue,
                            ["apiVersion"] = loaded.HasValue ? (loaded.Value.major + "." + loaded.Value.minor) : null,
                            ["targetPin"] = string.IsNullOrWhiteSpace(pin) ? null : pin
                        };
                        return (result.ToString(Newtonsoft.Json.Formatting.None), false);
                    }
                    case "tia_open_project":
                        return (TiaService.OpenProject(Req(args, "projectPath")), false);
                    case "tia_create_project":
                        return (TiaService.CreateProject(Req(args, "directory"), Req(args, "projectName")), false);
                    case "tia_attach":
                        return (TiaService.Attach(), false);
                    case "tia_list_devices":
                        return (TiaService.ListDevices(), false);
                    case "tia_refresh_devices":
                        return (TiaService.RefreshDevices(), false);
                    case "tia_add_plc":
                        return (TiaService.AddPlc(Req(args, "mlfb"), Req(args, "name")), false);
                    case "tia_select_plc":
                        return (TiaService.SelectPlc(Req(args, "deviceName")), false);
                    case "tia_create_tag_table":
                        return (TiaService.CreateTagTable(Req(args, "tableName")), false);
                    case "tia_create_tag":
                        return (TiaService.CreateTag(
                            Req(args, "tableName"), Req(args, "tagName"), Req(args, "dataType"),
                            Opt(args, "address"), Opt(args, "defaultValue"), Opt(args, "comment")), false);
                    case "tia_create_data_block":
                        return (TiaService.CreateDataBlock(
                            Req(args, "name"), OptInt(args, "number"),
                            args["optimized"]?.Type == JTokenType.Boolean ? (bool)args["optimized"] : true,
                            ParseMembers(args["members"] as JArray)), false);
                    case "tia_create_function_block":
                        return (TiaService.CreateFunctionBlock(
                            Req(args, "name"), OptInt(args, "number"), Req(args, "sclSource"),
                            Opt(args, "title"), Opt(args, "comment"), Opt(args, "author")), false);
                    case "tia_create_function":
                        return (TiaService.CreateFunction(
                            Req(args, "name"), OptInt(args, "number"), Req(args, "sclSource"),
                            Opt(args, "title"), Opt(args, "comment"), Opt(args, "author")), false);
                    case "tia_create_organization_block":
                        return (TiaService.CreateOrganizationBlock(
                            Req(args, "name"), OptInt(args, "number"), Req(args, "sclSource"),
                            Opt(args, "title"), Opt(args, "comment"), Opt(args, "author")), false);
                    case "tia_create_lad_block":
                        return (TiaService.CreateLadBlock(args), false);
                    case "tia_import_block_xml":
                        return (TiaService.ImportBlockXml(Req(args, "xml")), false);
                    case "tia_list_blocks":
                        return (TiaService.ListBlocks(), false);
                    case "tia_export_block":
                        return (TiaService.ExportBlock(Req(args, "name")), false);
                    case "tia_export_block_to_file":
                        return (TiaService.ExportBlockToFile(ReqAny(args, "name", "blockName"), OptAny(args, "targetDir", "directory")), false);
                    case "tia_export_all_blocks":
                        return (TiaService.ExportAllBlocks(OptAny(args, "targetDir", "directory")), false);
                    case "tia_import_block_from_file":
                        return (TiaService.ImportBlockFromFile(Req(args, "filePath")), false);
                    case "tia_compile":
                        return (TiaService.Compile(Opt(args, "target")), false);
                    case "tia_save":
                        return (TiaService.Save(), false);
                    case "tia_close":
                        return (TiaService.Close(), false);
                    case "tia_get_project_info":
                        return (TiaService.GetProjectInfo(), false);

                    // ---- PLC 核心补全 ----
                    case "tia_create_udt":
                        return (TiaService.CreateUserType(
                            ReqAny(args, "name", "udtName"), Req(args, "sclSource")), false);
                    case "tia_list_udts":
                        return (TiaService.ListUserTypes(), false);
                    case "tia_get_udt":
                        return (TiaService.GetUserType(ReqAny(args, "name", "udtName")), false);
                    case "tia_delete_udt":
                        return (TiaService.DeleteUserType(ReqAny(args, "name", "udtName")), false);
                    case "tia_delete_block":
                        return (TiaService.DeleteBlock(ReqAny(args, "name", "blockName")), false);
                    case "tia_create_block_group":
                        return (TiaService.CreateBlockGroup(Req(args, "name")), false);
                    case "tia_delete_block_group":
                        return (TiaService.DeleteBlockGroup(Req(args, "name")), false);
                    case "tia_list_block_groups":
                        return (TiaService.ListBlockGroups(), false);
                    case "tia_delete_tag_table":
                        return (TiaService.DeleteTagTable(Req(args, "tableName")), false);
                    case "tia_create_plc_constant":
                        return (TiaService.CreatePlcConstant(
                            Req(args, "tableName"), Req(args, "constantName"),
                            Req(args, "dataType"), Req(args, "value"), Opt(args, "comment")), false);
                    case "tia_list_constants":
                        return (TiaService.ListConstants(Req(args, "tableName")), false);
                    case "tia_delete_constant":
                        return (TiaService.DeleteConstant(
                            Req(args, "tableName"), Req(args, "constantName")), false);

                    case "tia_list_tag_tables":
                        return (TiaService.ListTagTables(), false);
                    case "tia_list_tags":
                        return (TiaService.ListTags(Req(args, "tableName")), false);
                    case "tia_delete_tag":
                        return (TiaService.DeleteTag(
                            Req(args, "tableName"), Req(args, "tagName")), false);

                    // ---- 下载与在线 ----
                    case "tia_download":
                        return (TiaService.Download(
                            Opt(args, "deviceName"), Opt(args, "options"),
                            OptBool(args, "stopBefore"),
                            OptBool(args, "startAfter"),
                            Opt(args, "interfaceMode"), Opt(args, "pcInterfaceName")), false);
                    case "tia_upload":
                        return (TiaService.Upload(
                            Req(args, "ipAddress"), Opt(args, "interfaceMode"),
                            Opt(args, "pcInterfaceName")), false);
                    case "tia_online_state":
                        return (TiaService.GetOnlineState(Opt(args, "deviceName")), false);
                    case "tia_plc_run":
                        return (TiaService.RunPlc(Opt(args, "deviceName")), false);
                    case "tia_plc_stop":
                        return (TiaService.StopPlc(Opt(args, "deviceName")), false);
                    case "tia_compare_online":
                        return (TiaService.CompareOnline(), false);
                    case "tia_cross_references":
                        return (TiaService.GetCrossReferences(
                            Opt(args, "filter"), Opt(args, "scope")), false);

                    // ---- 硬件与网络 ----
                    case "tia_search_hardware":
                        return (TiaService.SearchHardware(Opt(args, "filter")), false);
                    case "tia_add_device":
                        return (TiaService.AddDevice(Req(args, "typeIdentifier"), Req(args, "name")), false);
                    case "tia_delete_device":
                        return (TiaService.DeleteDevice(Req(args, "name")), false);
                    case "tia_plug_module":
                        return (TiaService.PlugModule(
                            Req(args, "deviceName"), Req(args, "typeIdentifier"),
                            Req(args, "moduleName"),
                            OptInt(args, "positionNumber") ?? 0), false);
                    case "tia_create_subnet":
                        return (TiaService.CreateSubnet(
                            Req(args, "name"), Opt(args, "typeIdentifier")), false);
                    case "tia_list_subnets":
                        return (TiaService.ListSubnets(), false);
                    case "tia_set_interface_mode":
                        return (TiaService.SetInterfaceMode(
                            Req(args, "deviceName"), Opt(args, "mode")), false);
                    case "tia_connect_interface_subnet":
                        return (TiaService.ConnectInterfaceToSubnet(
                            Req(args, "deviceName"), Req(args, "subnetName")), false);

                    // ---- 库 / 主副本 ----
                    case "tia_open_library":
                        return (TiaService.OpenLibrary(
                            Req(args, "libraryPath"),
                            OptBool(args, "readWrite")), false);
                    case "tia_close_library":
                        return (TiaService.CloseLibrary(), false);
                    case "tia_save_library":
                        return (TiaService.SaveLibrary(Opt(args, "targetDir")), false);
                    case "tia_list_master_copies":
                        return (TiaService.ListMasterCopies(), false);
                    case "tia_create_from_master_copy":
                        return (TiaService.CreateFromMasterCopy(
                            Req(args, "masterCopyName"), Opt(args, "kind"), Opt(args, "blockGroupName")), false);

                    // ---- 块保护 / 密码 ----
                    case "tia_protect_block":
                        return (TiaService.ProtectBlock(
                            ReqAny(args, "name", "blockName"), Req(args, "password")), false);
                    case "tia_unprotect_block":
                        return (TiaService.UnprotectBlock(
                            ReqAny(args, "name", "blockName"), Req(args, "password")), false);

                    // ---- 校验和 ----
                    case "tia_get_checksum":
                        return (TiaService.GetChecksum(), false);

                    // ---- 工艺对象 / Motion Control ----
                    case "tia_list_technology_objects":
                        return (TiaService.ListTechnologyObjects(), false);
                    case "tia_create_technology_object":
                        return (TiaService.CreateTechnologyObject(
                            Req(args, "typeId"), Req(args, "name"), Opt(args, "version"), Opt(args, "parameters")), false);
                    case "tia_set_technology_parameter":
                        return (TiaService.SetTechnologyParameter(
                            Req(args, "name"), Req(args, "param"), Req(args, "value")), false);

                    // ---- HMI 画面 ----
                    case "tia_list_hmi_screens":
                        return (TiaService.ListHmiScreens(Opt(args, "deviceName")), false);
                    case "tia_export_hmi_screen":
                        return (TiaService.ExportHmiScreen(
                            Req(args, "name"), Opt(args, "targetDir")), false);
                    case "tia_create_hmi_screen":
                        return (TiaService.CreateHmiScreen(
                            Opt(args, "deviceName"), Req(args, "screenName"), Opt(args, "folderName")), false);
                    case "tia_create_hmi_folder":
                        return (TiaService.CreateHmiFolder(
                            Opt(args, "deviceName"), Req(args, "folderName"), Opt(args, "parentFolderName")), false);
                    case "tia_list_hmi_tags":
                        return (TiaService.ListHmiTags(Opt(args, "deviceName")), false);
                    case "tia_create_hmi_tag":
                        return (TiaService.CreateHmiTag(
                            Opt(args, "deviceName"), Req(args, "tableName"), Req(args, "tagName"),
                            Opt(args, "dataType"), Opt(args, "comment")), false);
                    case "tia_delete_hmi_tag":
                        return (TiaService.DeleteHmiTag(
                            Opt(args, "deviceName"), Req(args, "tableName"), Req(args, "tagName")), false);
                    case "tia_list_plc_controller_tags":
                        return (TiaService.ListPlcControllerTags(
                            Opt(args, "hmiDeviceName"), Opt(args, "plcDeviceName")), false);
                    case "tia_import_hmi_tags_from_plc":
                        return (TiaService.ImportHmiTagsFromPlc(
                            Opt(args, "hmiDeviceName"), Opt(args, "plcDeviceName"),
                            Req(args, "tableName"), Opt(args, "nameFilter")), false);


                    // ---- UMAC 用户管理（配置层）----
                    case "tia_list_umac":
                        return (TiaService.ListUmac(), false);
                    case "tia_create_umac_user":
                        return (TiaService.CreateUmacUser(
                            Req(args, "userName"), Req(args, "password"),
                            Opt(args, "comment"), OptBool(args, "active")), false);
                    case "tia_delete_umac_user":
                        return (TiaService.DeleteUmacUser(Req(args, "userName")), false);
                    case "tia_set_umac_user_password":
                        return (TiaService.SetUmacUserPassword(
                            Req(args, "userName"), Req(args, "password")), false);
                    case "tia_activate_umac_user":
                        return (TiaService.ActivateUmacUser(
                            Req(args, "userName"), OptBool(args, "active")), false);
                    case "tia_create_umac_role":
                        return (TiaService.CreateUmacRole(
                            Req(args, "roleName"), Opt(args, "comment")), false);
                    case "tia_delete_umac_role":
                        return (TiaService.DeleteUmacRole(Req(args, "roleName")), false);

                    // ---- 版本控制接口（VCI）----
                    case "tia_list_vci_workspaces":
                        return (TiaService.ListVciWorkspaces(), false);
                    case "tia_vci_sync":
                        return (TiaService.VciSync(
                            Opt(args, "workspaceName"), Opt(args, "action")), false);

                    // ---- 多用户（Multiuser）----
                    case "tia_list_multiuser_projects":
                        return (TiaService.ListMultiuserProjects(), false);
                    case "tia_connect_multiuser_server":
                        return (TiaService.ConnectMultiuserServer(
                            Opt(args, "alias"), Opt(args, "protocol"),
                            Req(args, "host"), OptInt(args, "port") ?? 0), false);

                    // ---- OPC UA 服务器配置（配置层）----
                    case "tia_get_opcua_config":
                        return (TiaService.GetOpcUaConfig(), false);
                    case "tia_create_opcua_user":
                        return (TiaService.CreateOpcUaUser(
                            Req(args, "userName"), Req(args, "password")), false);
                    case "tia_set_opcua_interface_enabled":
                        return (TiaService.SetOpcUaInterfaceEnabled(
                            Req(args, "interfaceName"), OptBool(args, "enabled")), false);

                    // ---- SiVArc 画面自动生成 ----
                    case "tia_get_sivarc_info":
                        return (TiaService.GetSivarcInfo(), false);

                    // ---- 项目归档 / 检索 ----
                    case "tia_archive_project":
                        return (TiaService.ArchiveProject(
                            Opt(args, "targetDir"), Opt(args, "archiveName"), Opt(args, "mode")), false);
                    case "tia_retrieve_project":
                        return (TiaService.RetrieveProject(
                            Req(args, "archivedFile"), Opt(args, "targetDir")), false);

                    // ---- 项目语言 / 多语言 ----
                    case "tia_list_languages":
                        return (TiaService.ListLanguages(), false);

                    // ---- 块属性 / 元数据 ----
                    case "tia_get_block_attributes":
                        return (TiaService.GetBlockAttributes(ReqAny(args, "name", "blockName")), false);

                    // ---- 硬件配置详情 ----
                    case "tia_list_hardware_config":
                        return (TiaService.ListHardwareConfig(), false);

                    // ---- IO 系统 ----
                    case "tia_list_io_systems":
                        return (TiaService.ListIoSystems(), false);

                    // ---- Safety 故障安全 ----
                    case "tia_get_safety_info":
                        return (TiaService.GetSafetyInfo(), false);

                    // ---- PLC 报警文本列表 ----
                    case "tia_list_plc_alarm_textlists":
                        return (TiaService.ListPlcAlarmTextlists(), false);

                    // ---- 项目元数据 ----
                    case "tia_get_project_metadata":
                        return (TiaService.SetProjectMetadata(null, null, null), false);

                    // ---- 独占访问 ----
                    case "tia_begin_exclusive_access":
                        return (TiaService.BeginExclusiveAccess(), false);
                    case "tia_end_exclusive_access":
                        return (TiaService.EndExclusiveAccess(), false);

                    // ---- 系统诊断设置导入导出 ----
                    case "tia_export_system_diagnostics":
                        return (TiaService.ExportSystemDiagnostics(Req(args, "targetPath")), false);
                    case "tia_import_system_diagnostics":
                        return (TiaService.ImportSystemDiagnostics(Req(args, "filePath")), false);

                    // ---- 多语言注释写入 ----
                    case "tia_set_block_comment":
                        return (TiaService.SetBlockComment(
                            ReqAny(args, "blockName", "name"), Opt(args, "cultureName"), Req(args, "comment")), false);

                    // ---- 软件单元 ----
                    case "tia_list_software_units":
                        return (TiaService.ListSoftwareUnits(), false);

                    // ---- 系统数据类型 ----
                    case "tia_list_system_data_types":
                        return (TiaService.ListSystemDataTypes(), false);

                    // ---- HMI Unified ----
                    case "tia_get_hmi_unified_info":
                        return (TiaService.GetHmiUnifiedInfo(), false);

                    // ---- Teamcenter Gateway ----
                    case "tia_get_teamcenter_info":
                        return (TiaService.GetTeamcenterInfo(), false);

                    // ---- 样式指南 ----
                    case "tia_get_styleguide_info":
                        return (TiaService.GetStyleGuideInfo(), false);

                    // ---- 应用测试 ----
                    case "tia_get_test_info":
                        return (TiaService.GetTestInfo(), false);

                    // ---- 网络连接列表 ----
                    case "tia_list_network_connections":
                        return (TiaService.ListNetworkConnections(), false);

                    // ---- UMAC 功能权限分配扩展 ----
                    case "tia_list_umac_functions":
                        return (TiaService.ListUmacFunctions(), false);
                    case "tia_assign_umac_role":
                        return (TiaService.AssignUmacRole(
                            Req(args, "userName"), Req(args, "roleName")), false);

                    // ---- OPC UA 安全策略扩展 ----
                    case "tia_get_opcua_security_info":
                        return (TiaService.GetOpcUaSecurityInfo(), false);

                    // ---- 证书管理 ----
                    case "tia_get_certificate_info":
                        return (TiaService.GetCertificateInfo(), false);

                    // ---- Web 服务器 / 监视表 ----
                    case "tia_get_web_server_info":
                        return (TiaService.GetWebServerInfo(), false);

                    // ---- 驱动对象 ----
                    case "tia_list_drive_objects":
                        return (TiaService.ListDriveObjects(), false);

                    // ---- 库类型版本管理 ----
                    case "tia_list_library_types":
                        return (TiaService.ListLibraryTypes(), false);

                    // ---- 第二轮补全 ----
                    case "tia_delete_technology_object":
                        return (TiaService.DeleteTechnologyObject(Req(args, "name")), false);

                    case "tia_get_technology_parameter":
                        return (TiaService.GetTechnologyParameter(Req(args, "name"), Req(args, "param")), false);

                    case "tia_list_technology_parameters":
                        return (TiaService.ListTechnologyParameters(Req(args, "name")), false);

                    case "tia_create_master_copy":
                        return (TiaService.CreateMasterCopy(Req(args, "blockName"), Opt(args, "masterCopyName")), false);

                    case "tia_delete_opcua_user":
                        return (TiaService.DeleteOpcUaUser(Req(args, "userName")), false);

                    case "tia_open_project_readonly":
                        return (TiaService.OpenProjectReadOnly(Req(args, "projectPath")), false);

                    case "tia_get_project_readonly":
                        return (TiaService.GetProjectReadOnly(), false);

                    case "tia_set_hardware_parameter":
                        return (TiaService.SetHardwareParameter(
                            Req(args, "deviceName"), Req(args, "paramName"), Req(args, "paramValue")), false);

                    case "tia_export_tag_table":
                        return (TiaService.ExportTagTable(Req(args, "tableName"), OptAny(args, "targetDir", "directory")), false);

                    case "tia_import_tag_table":
                        return (TiaService.ImportTagTable(Req(args, "filePath")), false);

                    case "tia_open_block_editor":
                        return (TiaService.OpenBlockEditor(Req(args, "blockName")), false);

                    case "tia_import_hmi_screen":
                        return (TiaService.ImportHmiScreen(Req(args, "filePath"), Opt(args, "deviceName")), false);

                    case "tia_list_hmi_textlists":
                        return (TiaService.ListHmiTextLists(Opt(args, "deviceName")), false);

                    case "tia_list_hmi_connections":
                        return (TiaService.ListHmiConnections(Opt(args, "deviceName")), false);

                    case "tia_submit_multiuser":
                        return (TiaService.SubmitMultiuserProject(), false);

                    case "tia_create_tag_group":
                        return (TiaService.CreateTagGroup(Req(args, "tableName"), Req(args, "groupName")), false);

                    // ---- 第三轮补全 ----
                    case "tia_delete_subnet":
                        return (TiaService.DeleteSubnet(Req(args, "subnetName")), false);

                    case "tia_unplug_module":
                        return (TiaService.UnplugModule(Req(args, "deviceName"), ReqInt(args, "slotNumber")), false);

                    case "tia_export_udt":
                        return (TiaService.ExportUdt(ReqAny(args, "udtName", "name"), OptAny(args, "targetDir", "directory")), false);

                    case "tia_import_udt":
                        return (TiaService.ImportUdt(Req(args, "filePath")), false);

                    case "tia_delete_master_copy":
                        return (TiaService.DeleteMasterCopy(Req(args, "masterCopyName")), false);

                    case "tia_list_library_languages":
                        return (TiaService.ListLibraryLanguages(), false);

                    case "tia_update_library_type":
                        return (TiaService.UpdateLibraryType(Req(args, "typeName")), false);

                    case "tia_cleanup_library":
                        return (TiaService.CleanupLibrary(), false);

                    case "tia_list_hmi_graphic_lists":
                        return (TiaService.ListHmiGraphicLists(Opt(args, "deviceName")), false);

                    case "tia_list_hmi_vb_scripts":
                        return (TiaService.ListHmiVbScripts(Opt(args, "deviceName")), false);

                    case "tia_get_syslog_config":
                        return (TiaService.GetSyslogConfig(), false);

                    case "tia_get_tls_config":
                        return (TiaService.GetTlsConfig(), false);

                    case "tia_list_vci_workspace_mappings":
                        return (TiaService.ListVciWorkspaceMappings(), false);

                    case "tia_get_multiuser_lock_state":
                        return (TiaService.GetMultiuserLockState(), false);

                    case "tia_list_failsafe_units":
                        return (TiaService.ListFailsafeUnits(), false);

                    case "tia_list_external_sources":
                        return (TiaService.ListExternalSources(), false);

                    case "tia_list_ccdx_transfer_areas":
                        return (TiaService.ListCcdxTransferAreas(), false);

                    case "tia_move_device_item":
                        return (TiaService.MoveDeviceItem(
                            Req(args, "deviceName"), ReqInt(args, "fromSlot"), ReqInt(args, "toSlot")), false);

                    case "tia_get_online_connection_parameters":
                        return (TiaService.GetOnlineConnectionParameters(), false);

                    // ---- 第四轮补全 ----
                    case "tia_copy_device_item":
                        return (TiaService.CopyDeviceItem(
                            Req(args, "deviceName"), ReqInt(args, "fromSlot"), ReqInt(args, "toSlot")), false);

                    case "tia_get_device_item_addresses":
                        return (TiaService.GetDeviceItemAddresses(Opt(args, "deviceName")), false);

                    case "tia_list_module_channels":
                        return (TiaService.ListModuleChannels(Opt(args, "deviceName")), false);

                    case "tia_list_port_interconnections":
                        return (TiaService.ListPortInterconnections(), false);

                    case "tia_set_profinet_device_name":
                        return (TiaService.SetProfinetDeviceName(
                            Req(args, "deviceName"), Req(args, "profinetName")), false);

                    case "tia_download_to_folder":
                        return (TiaService.DownloadToWindowsFolder(Opt(args, "targetDir")), false);

                    case "tia_update_plc_program":
                        return (TiaService.UpdatePlcProgram(), false);

                    case "tia_assign_pc_interface":
                        return (TiaService.AssignPcInterface(Opt(args, "interfaceName")), false);

                    case "tia_create_prodiag_fb":
                        return (TiaService.CreateProDiagFb(Req(args, "blockName"), Req(args, "fbNumber")), false);

                    case "tia_list_hmi_cycles":
                        return (TiaService.ListHmiCycles(Opt(args, "deviceName")), false);

                    case "tia_compare_library":
                        return (TiaService.CompareLibrary(Req(args, "otherLibraryPath")), false);

                    case "tia_unify_project_library":
                        return (TiaService.UnifyProjectLibrary(), false);

                    case "tia_list_library_alarm_textlists":
                        return (TiaService.ListLibraryAlarmTextLists(), false);

                    case "tia_begin_transaction":
                        return (TiaService.BeginTransaction(), false);

                    case "tia_commit_transaction":
                        return (TiaService.CommitTransaction(), false);

                    case "tia_rollback_transaction":
                        return (TiaService.RollbackTransaction(), false);

                    case "tia_get_tia_portal_version":
                        return (TiaService.GetTiaPortalVersion(), false);

                    case "tia_get_redundancy_info":
                        return (TiaService.GetRedundancyInfo(), false);

                    case "tia_delete_opcua_interface":
                        return (TiaService.DeleteOpcUaInterface(Req(args, "interfaceName")), false);

                    case "tia_create_hmi_tag_group":
                        return (TiaService.CreateHmiTagGroup(
                            Opt(args, "deviceName"), Req(args, "tableName"), Req(args, "groupName")), false);

                    case "tia_import_external_source":
                        return (TiaService.ImportExternalSource(Req(args, "filePath")), false);

                    case "tia_delete_external_source":
                        return (TiaService.DeleteExternalSource(Req(args, "sourceName")), false);

                    // ---- 第五轮补全 ----
                    case "tia_list_portal_events":
                        return (TiaService.ListPortalEvents(), false);

                    case "tia_get_portal_diagnostics":
                        return (TiaService.GetPortalDiagnostics(), false);

                    case "tia_compile_technology_object":
                        return (TiaService.CompileTechnologyObject(Req(args, "name")), false);

                    case "tia_export_technology_object":
                        return (TiaService.ExportTechnologyObject(Req(args, "name"), Opt(args, "targetDir")), false);

                    case "tia_download_with_master_password":
                        return (TiaService.DownloadWithMasterPassword(Req(args, "password")), false);

                    case "tia_get_plc_access_level":
                        return (TiaService.GetPlcAccessLevel(), false);

                    case "tia_list_hmi_unified_alarm_classes":
                        return (TiaService.ListHmiUnifiedAlarmClasses(Opt(args, "deviceName")), false);

                    case "tia_list_hmi_unified_data_logs":
                        return (TiaService.ListHmiUnifiedDataLogs(Opt(args, "deviceName")), false);

                    case "tia_list_hmi_unified_system_variables":
                        return (TiaService.ListHmiUnifiedSystemVariables(Opt(args, "deviceName")), false);

                    case "tia_get_hmi_unified_plant_model":
                        return (TiaService.GetHmiUnifiedPlantModel(Opt(args, "deviceName")), false);

                    case "tia_list_vci_workspace_languages":
                        return (TiaService.ListVciWorkspaceLanguages(), false);

                    case "tia_get_profinet_domain_settings":
                        return (TiaService.GetProfinetDomainSettings(), false);

                    // ---- 端口互连属性设置 / OB 优先级 ----
                    case "tia_set_port_interconnection_property":
                        return (TiaService.SetPortInterconnectionProperty(
                            Req(args, "deviceName"), Req(args, "portName"),
                            Req(args, "propertyName"), Req(args, "value")), false);

                    case "tia_set_ob_priority":
                        return (TiaService.SetObPriority(
                            Req(args, "blockName"), ReqInt(args, "priority")), false);

                    // ---- HMI Unified 边缘功能（手册 5.13）----
                    case "tia_list_hmi_unified_logging_tags":
                        return (TiaService.ListHmiUnifiedLoggingTags(Opt(args, "deviceName")), false);

                    case "tia_get_hmi_unified_runtime_settings":
                        return (TiaService.GetHmiUnifiedRuntimeSettings(Opt(args, "deviceName")), false);

                    case "tia_list_hmi_unified_analog_alarms":
                        return (TiaService.ListHmiUnifiedAnalogAlarms(Opt(args, "deviceName")), false);

                    case "tia_list_hmi_unified_discrete_alarms":
                        return (TiaService.ListHmiUnifiedDiscreteAlarms(Opt(args, "deviceName")), false);

                    case "tia_get_hmi_unified_script_dynamization":
                        return (TiaService.GetHmiUnifiedScriptDynamization(Opt(args, "deviceName")), false);

                    // ---- UMC 密码策略（手册 5.16）----
                    case "tia_get_umc_password_policy":
                        return (TiaService.GetUmcPasswordPolicy(), false);

                    // ---- 驱动边缘功能（手册 5.21，StartDrive 选件包）----
                    case "tia_get_drive_bico_parameters":
                        return (TiaService.GetDriveBicoParameters(Opt(args, "deviceName")), false);

                    case "tia_get_drive_telegram_config":
                        return (TiaService.GetDriveTelegramConfig(Opt(args, "deviceName")), false);

                    case "tia_get_drive_motor_encoder_config":
                        return (TiaService.GetDriveMotorEncoderConfig(Opt(args, "deviceName")), false);

                    // ---- 库类型默认版本（手册 5.6）----
                    case "tia_set_library_type_default_version":
                        return (TiaService.SetLibraryTypeDefaultVersion(
                            Req(args, "typeName"), Req(args, "version")), false);

                    // ---- 块下载绑定密码（手册 5.11.1）----
                    case "tia_set_block_download_password":
                        return (TiaService.SetBlockDownloadPassword(
                            Req(args, "password"), Opt(args, "deviceName")), false);

                    // ---- 硬件 CAx/AML 导入导出（手册 6.5）----
                    case "tia_export_cax":
                        return (TiaService.ExportCax(
                            Opt(args, "scope"), Opt(args, "exportPath"),
                            Opt(args, "deviceName"), Opt(args, "logPath")), false);

                    case "tia_import_cax":
                        return (TiaService.ImportCax(
                            Req(args, "filePath"), Opt(args, "importOption"), Opt(args, "logPath")), false);

                    // ---- HMI 数据导出/导入补全（手册 6.3）----
                    case "tia_export_hmi_data":
                        return (TiaService.ExportHmiData(
                            Opt(args, "deviceName"), Req(args, "dataType"), Opt(args, "targetDir")), false);

                    case "tia_import_hmi_data":
                        return (TiaService.ImportHmiData(
                            Opt(args, "deviceName"), Req(args, "dataType"), Req(args, "filePath")), false);

                    // ---- Safety 写入操作（手册 5.27）----
                    case "tia_set_safety_password":
                        return (TiaService.SetSafetyPassword(Req(args, "newPassword")), false);

                    case "tia_revoke_safety_password":
                        return (TiaService.RevokeSafetyPassword(Req(args, "currentPassword")), false);

                    case "tia_login_safety":
                        return (TiaService.LoginSafety(Req(args, "currentPassword")), false);

                    case "tia_logoff_safety":
                        return (TiaService.LogoffSafety(), false);

                    case "tia_print_safety":
                        return (TiaService.PrintSafety(
                            Opt(args, "printer"), Opt(args, "targetPath"),
                            Opt(args, "documentName"), Opt(args, "option")), false);

                    // ---- PLC 报警类别导出/导入（手册 6.4.2.22）----
                    case "tia_export_plc_alarm_classes":
                        return (TiaService.ExportPlcAlarmClasses(Opt(args, "targetDir")), false);

                    case "tia_import_plc_alarm_classes":
                        return (TiaService.ImportPlcAlarmClasses(Req(args, "filePath")), false);

                    // ---- Teamcenter 连接探测（手册 5.4）----
                    case "tia_get_teamcenter_connection":
                        return (TiaService.GetTeamcenterConnection(), false);

                    // ---- PLC 报警文本 XLSX 导出/导入（手册 6.4.2.19 + 6.4.2.21）----
                    case "tia_export_plc_alarm_texts":
                        return (TiaService.ExportPlcAlarmTexts(
                            Opt(args, "targetPath"), Opt(args, "mode"), Opt(args, "languages")), false);

                    case "tia_import_plc_alarm_texts":
                        return (TiaService.ImportPlcAlarmTexts(
                            Req(args, "filePath"), Opt(args, "mode"), Opt(args, "languages")), false);

                    // ---- OPC UA XML 导出（手册 6.4.2.29）----
                    case "tia_export_opcua_xml":
                        return (TiaService.ExportOpcUaXml(
                            Opt(args, "deviceName"), Opt(args, "targetPath")), false);

                    // ---- 监视表/强制表访问规则（手册 5.11.2.14 / 6.4.2.26）----
                    case "tia_list_watch_force_tables":
                        return (TiaService.ListWatchForceTables(Opt(args, "deviceName")), false);

                    // ---- SimaticML 文档信息导出（手册 6.4.2.20）----
                    case "tia_export_simatic_ml":
                        return (TiaService.ExportSimaticMl(
                            ReqAny(args, "blockName", "name"), OptAny(args, "targetDir", "directory")), false);

                    // ---- 证书管理（手册 5.11.2.15）----
                    case "tia_import_certificate":
                        return (TiaService.ImportCertificate(
                            Req(args, "filePath"), Opt(args, "password"), Opt(args, "deviceName")), false);

                    case "tia_export_certificate":
                        return (TiaService.ExportCertificate(
                            Req(args, "certId"), Opt(args, "targetPath"),
                            Opt(args, "format"), Opt(args, "deviceName")), false);

                    case "tia_delete_certificate":
                        return (TiaService.DeleteCertificate(
                            Req(args, "certId"), Opt(args, "deviceName")), false);

                    // ---- 软件单元创建/删除（手册 5.11.6）----
                    case "tia_create_software_unit":
                        return (TiaService.CreateSoftwareUnit(Req(args, "unitName")), false);

                    case "tia_delete_software_unit":
                        return (TiaService.DeleteSoftwareUnit(Req(args, "unitName")), false);

                    // ---- 更新模块描述（手册 5.11.2.19）----
                    case "tia_update_module_description":
                        return (TiaService.UpdateModuleDescription(Opt(args, "deviceName")), false);

                    // ---- P0-1 监视表 CRUD ----
                    case "tia_create_watch_table":
                        return (TiaService.CreateWatchTable(Req(args, "tableName")), false);
                    case "tia_delete_watch_table":
                        return (TiaService.DeleteWatchTable(Req(args, "tableName")), false);
                    case "tia_add_watch_entry":
                        return (TiaService.AddWatchEntry(
                            Req(args, "tableName"), Req(args, "address"),
                            Opt(args, "dataType"), Opt(args, "displayFormat")), false);

                    // ---- P0-2 强制表 CRUD ----
                    case "tia_create_force_table":
                        return (TiaService.CreateForceTable(Req(args, "tableName")), false);
                    case "tia_force_variable":
                        return (TiaService.ForceVariable(
                            Req(args, "tableName"), Req(args, "address"),
                            Opt(args, "dataType"), Req(args, "value")), false);
                    case "tia_unforce_variable":
                        return (TiaService.UnforceVariable(
                            Req(args, "tableName"), Req(args, "address")), false);

                    // ---- P0-3 HMI 画面控件编辑 ----
                    case "tia_add_hmi_control":
                        return (TiaService.AddHmiControl(
                            Opt(args, "deviceName"), Req(args, "screenName"),
                            Req(args, "controlType"), Opt(args, "controlName")), false);
                    case "tia_set_hmi_control_property":
                        return (TiaService.SetHmiControlProperty(
                            Opt(args, "deviceName"), Req(args, "screenName"),
                            Req(args, "controlName"), Req(args, "propName"),
                            Req(args, "value")), false);
                    case "tia_delete_hmi_control":
                        return (TiaService.DeleteHmiControl(
                            Opt(args, "deviceName"), Req(args, "screenName"),
                            Req(args, "controlName")), false);

                    // ---- P0-4 SiVArc ----
                    case "tia_create_sivarc_rule_group":
                        return (TiaService.CreateSivarcRuleGroup(Req(args, "groupName")), false);
                    case "tia_create_sivarc_rule":
                        return (TiaService.CreateSivarcRule(
                            Req(args, "groupName"), Req(args, "ruleName"),
                            Opt(args, "ruleExpression")), false);
                    case "tia_generate_sivarc_screens":
                        return (TiaService.GenerateSivarcScreens(), false);

                    // ---- P1-1 Teamcenter ----
                    case "tia_connect_teamcenter":
                        return (TiaService.ConnectTeamcenter(
                            Req(args, "serverUrl"), Req(args, "userName"),
                            Req(args, "password")), false);
                    case "tia_disconnect_teamcenter":
                        return (TiaService.DisconnectTeamcenter(), false);
                    case "tia_save_to_teamcenter":
                        return (TiaService.SaveToTeamcenter(
                            Opt(args, "itemId"), Opt(args, "comment")), false);
                    case "tia_checkin_teamcenter":
                        return (TiaService.CheckinTeamcenter(Opt(args, "comment")), false);
                    case "tia_checkout_teamcenter":
                        return (TiaService.CheckoutTeamcenter(Req(args, "itemId")), false);
                    case "tia_search_teamcenter":
                        return (TiaService.SearchTeamcenter(Req(args, "query")), false);

                    // ---- P1-2/3/4 Web/Syslog/TLS 写入 ----
                    case "tia_set_web_server_config":
                        return (TiaService.SetWebServerConfig(Req(args, "propValues")), false);
                    case "tia_set_web_server_user":
                        return (TiaService.SetWebServerUser(
                            Req(args, "userName"), Req(args, "password"),
                            Opt(args, "permissions")), false);
                    case "tia_set_syslog_config":
                        return (TiaService.SetSyslogConfig(Req(args, "propValues")), false);
                    case "tia_set_tls_config":
                        return (TiaService.SetTlsConfig(Req(args, "propValues")), false);

                    // ---- P1-5 UMC ----
                    case "tia_create_umc_user":
                        return (TiaService.CreateUmcUser(
                            Req(args, "userName"), Req(args, "password"),
                            Opt(args, "displayName")), false);
                    case "tia_create_umc_user_group":
                        return (TiaService.CreateUmcUserGroup(
                            Req(args, "groupName"), Opt(args, "description")), false);

                    // ---- P1-6 ProDiag ----
                    case "tia_set_prodiag_property":
                        return (TiaService.SetProDiagProperty(
                            Req(args, "blockName"), Req(args, "propValues")), false);
                    case "tia_list_prodiag_supervisions":
                        return (TiaService.ListProDiagSupervisions(Req(args, "blockName")), false);

                    // ---- P2-1 样式指南 ----
                    case "tia_run_styleguide":
                        return (TiaService.RunStyleGuide(Opt(args, "ruleSetName")), false);
                    case "tia_export_styleguide_rules":
                        return (TiaService.ExportStyleGuideRules(Opt(args, "targetPath")), false);

                    // ---- P2-2 应用测试 ----
                    case "tia_run_test":
                        return (TiaService.RunTest(Req(args, "testCaseName")), false);
                    case "tia_export_test_results":
                        return (TiaService.ExportTestResults(Opt(args, "targetPath")), false);

                    // ---- P2-3 防火墙 ----
                    case "tia_list_firewall_rules":
                        return (TiaService.ListFirewallRules(Opt(args, "deviceName")), false);
                    case "tia_set_firewall_rule":
                        return (TiaService.SetFirewallRule(
                            Opt(args, "deviceName"), Req(args, "ruleName"),
                            Req(args, "propValues")), false);

                    // ---- P2-4 StartDrive 写入 ----
                    case "tia_set_drive_parameter":
                        return (TiaService.SetDriveParameter(
                            ReqAny(args, "deviceName", "driveName", "name"), Req(args, "propValues")), false);
                    case "tia_set_drive_telegram":
                        return (TiaService.SetDriveTelegram(
                            ReqAny(args, "deviceName", "driveName", "name"), Req(args, "telegramType")), false);

                    // ---- P2-5 SINUMERIK Safety ----
                    case "tia_get_ncu_safety_info":
                        return (TiaService.GetNcuSafetyInfo(Opt(args, "deviceName")), false);
                    case "tia_set_ncu_safety_param":
                        return (TiaService.SetNcuSafetyParam(
                            ReqAny(args, "deviceName", "name"), Req(args, "propValues")), false);

                    // ---- P2-6 HMI VB 脚本 ----
                    case "tia_create_hmi_vb_script":
                        return (TiaService.CreateHmiVbScript(
                            Opt(args, "deviceName"), Req(args, "scriptName"),
                            Opt(args, "sourceCode")), false);
                    case "tia_update_hmi_vb_script":
                        return (TiaService.UpdateHmiVbScript(
                            Opt(args, "deviceName"), Req(args, "scriptName"),
                            Req(args, "sourceCode")), false);

                    // ---- P2-7 多语言文本 ----
                    case "tia_list_texts":
                        return (TiaService.ListTexts(Opt(args, "filter")), false);
                    case "tia_set_text":
                        return (TiaService.SetText(
                            Req(args, "blockName"), Opt(args, "attribute"),
                            Req(args, "cultureName"), Req(args, "text")), false);
                    case "tia_export_texts":
                        return (TiaService.ExportTexts(
                            Opt(args, "targetPath"), Opt(args, "languages")), false);
                    case "tia_import_texts":
                        return (TiaService.ImportTexts(
                            Req(args, "filePath"), Opt(args, "languages")), false);

                    // ---- P2-8 批量硬件参数 ----
                    case "tia_set_hardware_parameters":
                        return (TiaService.SetHardwareParameters(
                            Req(args, "deviceName"), Opt(args, "propValues")), false);

                    default:
                        return ("未知工具: " + name, true);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Tool call failed: " + name + " -> " + ex);
                return ("错误: " + ex.Message, true);
            }
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        private static JObject Tool(string name, string description, JObject properties, string[] required)
        {
            var schema = new JObject
            {
                ["type"] = "object",
                ["properties"] = properties
            };
            if (required != null && required.Length > 0)
                schema["required"] = new JArray(required);

            return new JObject
            {
                ["name"] = name,
                ["description"] = description,
                ["inputSchema"] = schema
            };
        }

        private static JObject Str(string desc) => new JObject { ["type"] = "string", ["description"] = desc };
        private static JObject Num(string desc) => new JObject { ["type"] = "integer", ["description"] = desc };
        private static JObject Bool(string desc) => new JObject { ["type"] = "boolean", ["description"] = desc };
        private static JObject Arr(string desc, JObject items) => new JObject
        {
            ["type"] = "array",
            ["description"] = desc,
            ["items"] = items
        };

        private static string Req(JObject args, string key)
        {
            var v = args[key];
            if (v == null || v.Type == JTokenType.Null)
                throw new ArgumentException("缺少必需参数: " + key);
            return v.ToString();
        }

        private static string Opt(JObject args, string key)
        {
            var v = args[key];
            if (v == null || v.Type == JTokenType.Null)
                return null;
            return v.ToString();
        }

        /// <summary>按顺序尝试多个键名，返回第一个非空值；全为空则抛“缺少必需参数”。
        /// 用于参数别名（如块名 name/blockName、目录 targetDir/directory）：旧名照常、新名也认，零破坏。</summary>
        private static string ReqAny(JObject args, params string[] keys)
        {
            foreach (var k in keys)
            {
                var v = args[k];
                if (v != null && v.Type != JTokenType.Null)
                    return v.ToString();
            }
            throw new ArgumentException("缺少必需参数: " + string.Join("/", keys));
        }

        /// <summary>按顺序尝试多个键名，返回第一个非空值；全为空则返回 null。参数别名用。</summary>
        private static string OptAny(JObject args, params string[] keys)
        {
            foreach (var k in keys)
            {
                var v = args[k];
                if (v != null && v.Type != JTokenType.Null)
                    return v.ToString();
            }
            return null;
        }

        // Fix #25: 带验证的 int 参数提取，提供友好错误消息
        private static int ReqInt(JObject args, string key)
        {
            var v = args[key];
            if (v == null || v.Type == JTokenType.Null)
                throw new ArgumentException("缺少必需参数: " + key);
            if (v.Type == JTokenType.Integer)
                return (int)v;
            if (int.TryParse(v.ToString().Trim(), out var n))
                return n;
            throw new ArgumentException("参数 " + key + " 不是有效整数: " + v);
        }

        private static int? OptInt(JObject args, string key)
        {
            var v = args[key];
            if (v == null || v.Type == JTokenType.Null)
                return null;
            if (v.Type == JTokenType.Integer)
                return (int)v;
            if (int.TryParse(v.ToString().Trim(), out var n))
                return n;
            throw new ArgumentException("参数 " + key + " 不是有效整数: " + v);
        }

        private static bool OptBool(JObject args, string key, bool defaultValue = false)
        {
            var v = args[key];
            if (v == null || v.Type == JTokenType.Null)
                return defaultValue;
            if (v.Type == JTokenType.Boolean)
                return (bool)v;
            var s = v.ToString().Trim();
            if (string.IsNullOrWhiteSpace(s)) return defaultValue;
            return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)
                || s.Equals("yes", StringComparison.OrdinalIgnoreCase);
        }

        private static List<(string Name, string Datatype, string DefaultValue, string Comment)> ParseMembers(JArray arr)
        {
            var list = new List<(string, string, string, string)>();
            if (arr == null)
                return list;
            foreach (var item in arr)
            {
                var o = (JObject)item;
                list.Add((
                    o["Name"]?.ToString(),
                    o["Datatype"]?.ToString(),
                    o["DefaultValue"]?.ToString(),
                    o["Comment"]?.ToString()));
            }
            return list;
        }
    }
}
