---
name: tia-openness-mcp
description: 通过 TIA Portal Openness MCP 服务端（约 265 个 tia_* 工具）自动化操作西门子 TIA Portal——打开/新建/归档项目、添加 PLC 与设备、建变量表/变量/常量、生成 DB/FB/FC/OB/UDT(SCL) 与 LAD 块、编译、下载与在线、导入导出、HMI/库/工艺对象/安全配置等。当用户涉及 TIA Portal、博途、S7-1200/1500、PLC 编程、SCL、.ap1x 项目，或调用任何 tia_* 工具时使用本 skill。
---

# TIA Portal Openness MCP 使用指南

本 skill 教你（AI 助手）如何**正确、稳妥**地驱动 `tia-openness` MCP 服务端替用户自动化操作博途。核心不是背下全部工具，而是掌握**会话生命周期**、**黄金路径**、**SCL 规则**与**易错点**。

## 何时用
- 用户提到：TIA Portal / 博途 / STEP 7 / S7-1200 / S7-1500 / PLC 程序 / 变量表 / SCL / DB/FB/FC/OB/UDT / 梯形图 / 下载到 PLC / `.ap18`(.ap1x) 项目。
- 需要调用任何 `tia_*` 工具时。

## 第一原则：以实时工具列表为准
服务端暴露 **约 265 个 `tia_*` 工具**，覆盖手册各章节。**不要凭记忆猜工具名或参数**——先查客户端的 `tools/list`（或本仓库 `TiaOpennessMcp/Tools.cs` 分发表）确认名称与入参。常用工具与完整分类见 [reference.md](reference.md)。

## 会话生命周期（最大的错误来源）
服务端是**有状态**的：几乎所有操作都依赖“当前已打开的项目”和“当前选中的 PLC 软件上下文”。顺序错了会直接报错。

```
1) 打开/新建/连接项目   tia_open_project | tia_create_project | tia_attach
2) 选中目标 PLC         tia_select_plc（做任何变量/块操作前必须先选）
3) 构建                 建表→建变量→建块（DB/FB/FC/OB/UDT）
4) 编译                 tia_compile（下载前必须先编译通过）
5) 保存                 tia_save
6) （可选）下载/在线    tia_download / tia_online_state / tia_plc_run
7) 关闭                 tia_close（结束会话，释放后台博途进程）
```

规则：
- **先项目、后一切**：未打开项目就调用其它工具 → 报错。用户给了 `.ap1x` 路径就 `tia_open_project`；只读分析用 `tia_open_project_readonly`；博途已在运行且想接管就 `tia_attach`。
- **变量/块操作前先 `tia_select_plc`**：`tia_create_tag_table`、`tia_create_*_block` 等都需要 software 上下文。
- **一个博途进程同一时刻只能被一个 Openness 连接**。若已 `attach`，其它 Openness 程序需先断开。
- **收尾要 `tia_save` + `tia_close`**：`attach` / 无界面模式会占用后台博途进程，用完释放。
- **批量写入**可用 `tia_begin_exclusive_access`/`tia_end_exclusive_access` 或 `tia_begin_transaction`/`commit`/`rollback` 提升稳定与性能。

## 黄金路径示例（自然语言 → 工具序列）
用户：“打开 Demo.ap18，选 PLC_1，建变量表 IO（Start:Bool@M0.0、Speed:Real@MD10），再建 FB `MotorCtrl`（IN Start:Bool、Speed:Real；STAT State:Int），编译并保存。”

调用顺序：
```
tia_open_project(projectPath="C:\...\Demo.ap18")
tia_select_plc(deviceName="PLC_1")
tia_create_tag_table(tableName="IO")
tia_create_tag(tableName="IO", tagName="Start", dataType="Bool", address="%M0.0")
tia_create_tag(tableName="IO", tagName="Speed", dataType="Real", address="%MD10")
tia_create_function_block(name="MotorCtrl", sclSource="<完整 SCL>")
tia_compile()            # 检查返回的错误/警告
tia_save()
```

## SCL 源码规则（生成块时最关键）
`tia_create_function_block` / `_function` / `_organization_block` 需要**完整、合法**的 SCL：块头关键字要与工具匹配，接口段声明变量，`BEGIN…END_*` 写逻辑。

FB：
```scl
FUNCTION_BLOCK "MotorCtrl"
VAR_INPUT
  Start : Bool;
  Speed : Real;
END_VAR
VAR
  State : Int;
END_VAR
BEGIN
  IF Start THEN State := 1; ELSE State := 0; END_IF;
END_FUNCTION_BLOCK
```

FC（带返回类型）：
```scl
FUNCTION "Add" : Int
VAR_INPUT
  a : Int; b : Int;
END_VAR
BEGIN
  Add := a + b;
END_FUNCTION
```

OB（`tia_create_organization_block`）：
```scl
ORGANIZATION_BLOCK "Main"
VAR_TEMP
  tmp : Int;
END_VAR
BEGIN
  // 主循环逻辑
END_ORGANIZATION_BLOCK
```
OB 要点（最易翻车）：
- **循环 OB 用标准名 `"Main"`（对应 OB1）最稳当**：博途按已知 OB 名/事件类别自动分配 OB 编号。
- **自定义名（如 `"TestOB"`）不对应任何事件 → 编译报错**。需特定事件（启动 OB100、循环中断 OB3x 等）时，建块后用块属性绑定事件/编号（见 reference.md），或先用博途导出同类 OB 的 XML 再 `tia_import_block_xml`。
- `VAR_TEMP` 只能声明临时变量；OB 无 `VAR_INPUT/VAR_OUTPUT`。

UDT（`tia_create_udt`，用 SCL `TYPE`）：
```scl
TYPE "MotorData"
STRUCT
  Speed : Real;
  Running : Bool;
END_STRUCT
END_TYPE
```

要点：
- 块名用双引号；接口段用 `VAR_INPUT/VAR_OUTPUT/VAR_IN_OUT/VAR/VAR_TEMP/CONSTANT`。
- 引用其它块/DB/UDT 时名字要**已存在**（先建被依赖对象）。
- 若 SCL 导入在某版本失败：先用博途手动导出一个同类型块，参考其 XML，再用 `tia_import_block_xml` 直接传 XML（见 reference.md「导入/导出」）。

## 关键规则与易错点
- **PLC 型号(MLFB)**：`tia_add_plc(mlfb, name)` 的 `mlfb` 必须是准确订货号+固件，形如 `6ES7 511-1AK02-0AB0/V2.9`。不确定就先 `tia_search_hardware(filter=...)` 拿 TypeIdentifier/订货号，再添加。
- **地址格式**：用 S7 语法，如 `%M0.0`、`%MD10`、`%DB1.DBX0.0`、`%I0.0`、`%Q0.0`。
- **优化访问**：`tia_create_data_block` 的 `optimized` 默认 `true`（优化 DB 无绝对地址）；需要绝对寻址/兼容旧程序时显式传 `false`。
- **编译先于下载**：`tia_download` 前先 `tia_compile` 并确认无错误。下载可带 `stopBefore=true`（下载前 STOP）、`startAfter=true`（下载后 RUN）。
- **在线操作有风险**：`tia_download`、`tia_plc_run/stop`、`tia_force_variable` 会影响真实设备。执行前向用户确认目标设备与后果。
- **忠实报告结果**：`tia_compile`/`tia_download` 返回的错误/警告要如实转达，不要粉饰；失败就说失败并附返回信息。
- **路径必须转义或用正斜杠（极易踩坑！）**：JSON 里反斜杠是转义符，单反斜杠路径（如 `C:\Users\...`）会因 `\U` 无效转义导致整个请求被 `-32700 Parse error` 拒绝。**务必用正斜杠 `C:/Users/...` 或双反斜杠 `C:\\Users\\...`**。含中文或空格的路径照常保留完整路径。

## 排错
1. **权限错误**：当前 Windows 用户必须加入本地组 `Siemens TIA Openness`（计算机管理 → 本地用户和组）。
2. **找不到实例 / 连接失败**：确认博途已启动或允许由服务新开无界面实例；已运行时对 Openness 防火墙提示点“允许”。
3. **服务端日志**：`TiaOpennessMcp.log`（与 exe 同目录）记录每次工具调用与异常，排错先看它。
4. **版本**：Openness V15~V20 基于 .NET Framework 4.x；本服务用 net48，切版本只改 `OPENNESS_SDK_DIR` 或 `Directory.Build.props.local`，不改 TargetFramework。

## 完整工具目录
按分类的工具清单与参数见 [reference.md](reference.md)。当 reference 与实际 `tools/list` 不一致时，**以服务端实时列表为准**。
