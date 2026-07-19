# TIA Portal Openness MCP Server（博途程序自动生成 · 可连接 AI）

通过 **MCP（Model Context Protocol）** 把 **TIA Portal Openness** 的能力暴露给 AI。
AI（如 Claude、CodeBuddy 或其他支持 MCP 的客户端）连接本服务后，可以用自然语言
“写程序”，由服务端调用博途 Openness API 自动完成：打开/新建项目、添加 PLC、建立
PLC 变量表与变量、生成数据块(DB)、功能块(FB)/功能(FC)/组织块(OB)（SCL 源码）、
编译、保存。

> 本服务依据《TIA Portal Openness》官方文档实现。Openness V15~V20 均基于
> .NET Framework 4.x，因此本项目始终使用 `.NET Framework 4.8`（net48），运行时
> 通过 `AssemblyResolve` 动态加载本机已安装版本的 `Siemens.Engineering.dll`。
> 默认引用路径由仓库根 `Directory.Build.props` 的三级回退解析（环境变量
> `OPENNESS_SDK_DIR` → `Directory.Build.props.local` → 兜底 V18）。

---

## 1. 环境要求

- 已安装 **TIA Portal**（含 STEP 7 Professional），且安装时勾选了 **TIA Portal Openness** 组件。
- Windows + **.NET Framework 4.8**（Openness V15~V20 均基于 .NET Framework 4.x，本服务统一使用 net48）。切换 TIA 版本**无需改 TargetFramework**，只需在 `Directory.Build.props.local`（已 gitignore）或环境变量 `OPENNESS_SDK_DIR` 指向目标版本的 `PublicAPI\VV` 目录。
- **当前登录的 Windows 用户必须加入本地组 `Siemens TIA Openness`**（用“计算机管理 → 本地用户和组”添加）。
  否则启动 Openness 会报权限错误。
- 运行服务时，TIA Portal 要么未运行（服务会自行启动一个无界面实例），要么已运行且当前用户对
  其 Openness 防火墙提示点了允许。

## 2. 构建

```powershell
cd TiaOpennessMcp
dotnet build -c Release
```

产物：`TiaOpennessMcp\bin\Release\net48\TiaOpennessMcp.exe`
（构建时会把 Openness 目录下的全部依赖复制到输出目录，确保运行时可解析。）

> 若 `dotnet build` 提示找不到 .NET Framework 4.8 引用程序集，请安装
> “.NET Framework 4.8 开发人员包 / Targeting Pack”，或改用 Visual Studio 构建。

## 3. 配置 MCP 客户端（让 AI 连上来）

在你的 MCP 客户端配置里添加本服务（以 stdio 方式启动）。示例
`claude_desktop_config.json` / CodeBuddy 的 MCP 配置：

```json
{
  "mcpServers": {
    "tia-openness": {
      "command": "C:\\Users\\zmx37\\Desktop\\临时文件\\Tia_Openness\\TiaOpennessMcp\\bin\\Release\\net48\\TiaOpennessMcp.exe"
    }
  }
}
```

路径含空格/中文，请务必保留完整路径并正确转义反斜杠。配置后重启客户端，
即可在工具列表中看到以 `tia_` 开头的 **41 个工具**。

## 4. 工具一览（共 41 个，依据《TIA Portal Openness》手册实现）

### 项目与设备
| 工具 | 作用 |
|------|------|
| `tia_open_project` | 打开已有 `.ap1x` 项目 |
| `tia_create_project` | 新建空项目 |
| `tia_attach` | 连接正在运行的 TIA Portal 实例 |
| `tia_list_devices` | 列出项目设备 |
| `tia_add_plc` | 添加 PLC CPU 设备（传 OrderNumber/MLFB） |
| `tia_select_plc` | 选择后续操作的目标 PLC |
| `tia_delete_device` | 删除设备（含其 PLC/HMI） |
| `tia_search_hardware` | 按关键字搜索 TIA 硬件目录，返回 TypeIdentifier 与订货号 |

### PLC 变量与块（PLC 核心，手册 5.11）
| 工具 | 作用 |
|------|------|
| `tia_create_tag_table` | 创建 PLC 变量表 |
| `tia_create_tag` | 创建 PLC 变量（数据类型/地址/初始值） |
| `tia_delete_tag_table` | 删除变量表 |
| `tia_create_plc_constant` | 在变量表用户常量中创建 PLC 常量 |
| `tia_create_data_block` | 创建全局数据块 DB（含成员变量） |
| `tia_create_function_block` | 创建 FB，逻辑用 SCL 编写 |
| `tia_create_function` | 创建 FC，逻辑用 SCL 编写 |
| `tia_create_organization_block` | 创建 OB，逻辑用 SCL 编写 |
| `tia_create_lad_block` | 创建 LAD（梯形图）块 |
| `tia_create_udt` | 创建用户数据类型 UDT（SCL TYPE 源码） |
| `tia_list_udts` | 列出所有 UDT |
| `tia_delete_udt` | 删除 UDT |
| `tia_delete_block` | 删除程序块（递归查找用户文件夹） |
| `tia_create_block_group` | 创建块用户文件夹（块组） |
| `tia_delete_block_group` | 删除块组 |
| `tia_list_block_groups` | 列出块组 |

### 导入 / 导出 / 编译
| 工具 | 作用 |
|------|------|
| `tia_import_block_xml` | 导入任意 Openness(SimaticML) XML 块 |
| `tia_list_blocks` | 列出所有程序块 |
| `tia_export_block` | 导出块源码（返回 XML） |
| `tia_export_block_to_file` | 导出块到磁盘文件 |
| `tia_export_all_blocks` | 批量导出所有块 |
| `tia_import_block_from_file` | 从磁盘文件导入块 |
| `tia_compile` | 编译软件或指定块，返回错误/警告 |

### 下载与在线（手册 5.11.1）
| 工具 | 作用 |
|------|------|
| `tia_download` | 下载软件/硬件到 PLC（含下载前 STOP、下载后 RUN 控制） |
| `tia_upload` | 将 PLC 站上传到项目 |
| `tia_online_state` | 获取 PLC 在线状态 |
| `tia_compare_online` | 将离线软件与在线 PLC 软件比较，返回差异树 |

### 硬件与网络（手册 5.8 / 5.9 / 5.10）
| 工具 | 作用 |
|------|------|
| `tia_plug_module` | 向设备机架插入模块（PlugNew） |
| `tia_create_subnet` | 创建子网（Ethernet/Profibus/Mpi 等） |
| `tia_list_subnets` | 列出所有子网及其类型 |
| `tia_set_interface_mode` | 设置接口操作模式（IoController 主站 / IoDevice 从站） |

### 会话
| 工具 | 作用 |
|------|------|
| `tia_save` | 保存项目 |
| `tia_close` | 关闭项目并断开 |

## 5. 给 AI 的示例对话（自然语言 → 工具调用）

> “打开 C:\Projects\Demo.ap18，选择 PLC_1，建一张变量表 IO，包含
>  启动按钮 Start(Bool, M0.0) 和 速度设定 Speed(Real, MD10)；
>  再建一个 FB 叫 MotorCtrl，输入 Start:Bool、Speed:Real，静态 State:Int，
>  逻辑：Start 为 TRUE 时 State:=1 并置位运行标志；最后编译并保存。”

AI 会依次调用：`tia_open_project` → `tia_select_plc` → `tia_create_tag_table` →
`tia_create_tag`(×2) → `tia_create_function_block`(带 SCL) → `tia_compile` → `tia_save`。

### SCL 源码格式（AI 需提供完整、合法的 SCL）

FB 示例：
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
  IF Start THEN
    State := 1;
  ELSE
    State := 0;
  END_IF;
END_FUNCTION_BLOCK
```

FC 示例：
```scl
FUNCTION "Add" : Int
VAR_INPUT
  a : Int;
  b : Int;
END_VAR
BEGIN
  Add := a + b;
END_FUNCTION
```

## 6. 已知限制 / 注意事项

1. **SCL 块 XML**：服务用 Openness 的 `<SclSource>` 元素把 SCL 源码嵌入块 XML 再导入。
   绝大多数 V15–V18 版本兼容。若你的版本导入失败，可用 TIA Portal 先导出一个同类型块，
   参考其 XML 结构，再用 `tia_import_block_xml` 直接传入 XML。
2. **PLC 的 MLFB/订货号**：`tia_add_plc` 需要准确的 `OrderNumber:.../Vx.y`。请从硬件目录
   复制实际型号与固件版本（示例 `6ES7 511-1AK02-0AB0/V2.9` 仅供参考）。
3. **一个 TIA Portal 进程同一时刻通常只能被一个 Openness 应用连接**。若已 `tia_attach` 到
   运行实例，其它 Openness 程序需先断开。
4. 服务日志写入 `TiaOpennessMcp.log`（与 exe 同目录），排错时查看。
5. 启动 `WithoutUserInterface` 模式会新开一个 TIA Portal 后台进程；结束 AI 会话后
   建议调用 `tia_close` 释放资源。

## 7. 目录结构

```
TiaOpennessMcp/
├─ TiaOpennessMcp.csproj   # 项目文件（目标框架/Openness 引用）
├─ Program.cs              # 入口 + MCP(stdio/SSE 传输层，含 McpServer/MiniHttpServer)
├─ Tools.cs                # 工具定义(JSON Schema) 与分发
├─ TiaService.cs           # 封装 TIA Portal Openness API
├─ BlockXmlBuilder.cs      # 生成 DB / FB / FC / OB 的 Openness XML
├─ README.md
└─ bin\Release\net48\...   # 构建产物
```
