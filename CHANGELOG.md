# 变更日志

本文件记录「枢途」的版本演进。格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/)。

## [1.0.6] — 2026-07-16

### 修复（多版本共存崩溃 · 进程生命周期）
- **多版本共存 `0xC0000142` 硬崩溃（P0）**：装有多版本 TIA Portal 时，`Assembly.LoadFrom` 加载某版本 `Siemens.Engineering.dll` 后，其原生依赖可能被系统 `PATH` 中其它版本的同名 DLL 错载，导致 `DllMain` 失败、进程直接崩溃。新增 `NativeDllSearch`，在每次 `LoadFrom` 前通过 `SetDllDirectory` + `PATH` 前置把原生 DLL 搜索路径钉定到同版本目录
- **读取项目信息不再误启动博途实例**：`GetProjectInfo` 改为无副作用——此前每打开一次连接/项目弹窗都会因 `EnsureProject→EnsurePortal` 而 `new TiaPortal()` 启动一个全新（最高版本）TIA Portal 实例。现仅校验既有会话，未打开项目时直接返回提示，不触发任何 Portal 启动
- **孤儿 TIA Portal 实例累积**：新增 MCP `/shutdown` 端点；WPF 在版本切换/退出前先优雅关闭服务器让其释放 `_portal`，再兜底 Kill，避免强杀导致 TIA Portal 变孤儿累积引发 `Connection to TiaPortal failed`
- **切换版本卡住**：版本切换前 `EnsureOldTiaPortalExited` 清理残留 Portal 进程；`ReconfigureAndConnectAsync` 异步等待旧服务器优雅退出，不冻结 UI

### 优化（UI）
- **弹窗不再遮挡其他软件**：移除 `BaseDialog`/`FluentMessageBox`/`ShowDialogWithMask` 的 `Topmost=true`，改为设置 `Owner`，弹窗不再强制悬浮于所有软件之上
- **路径栏内嵌浏览图标**：连接页「打开/新建项目」路径栏改为右侧内嵌无边框文件夹图标按钮（`FolderFill` 图标）；新建项目文件夹选择改用 .NET 8+ 原生 `OpenFolderDialog`
- **消除双重进度遮罩**：移除 `ConnectionView` 自带的页面级遮罩（`BaseDialog` 已统一提供），避免两个进度遮罩叠显
- **已安装版本枚举更准**：重写 `ListInstalledVersions`，直接扫描 `Portal Vxx\bin\Siemens.Automation.Portal.exe` 判定真实安装，不再依赖卸载后可能残留的注册表/Openness DLL

## [1.0.5] — 2026-07-16

### 修复（跨版本项目打开 · 破解进程级 Openness 版本锁定）
- **跨版本打开失败（P0）**：TIA Openness 铁律——进程一旦加载某版本 `Siemens.Engineering.dll` 即锁死整个进程生命周期。此前在装有多版本（如 V16+V20）的机器上，先接管/打开 V20 后再打开 `.ap16` 项目必报「只能打开 V16，当前 V20」。改为由 WPF 在打开前编排：检测项目 `.apXX` 目标版本与当前会话已锁定内核版本不一致时，自动以目标版本重启 MCP 子进程（版本经环境变量 `TIA_TARGET_VERSION` 传给全新子进程，在其加载 Openness 之前定向），并给出 Toast 提示
- **会话版本查询工具**：新增纯静态 MCP 工具 `tia_session_version`，查询当前会话已锁定的 Openness 内核版本与目标版本，**不加载任何 Openness 类型**，可安全预查询而不提前锁版本
- **版本锁定安全网**：`OpenProject` 在加载 Openness 前增加守卫，若会话已锁定版本与项目目标版本不同，抛出中英双语可操作的错误（覆盖绕过 WPF、外部 MCP 客户端直连的场景），避免模糊的兼容性报错
- **版本编排覆盖 attach / create_project（边界补齐）**：此前仅 `open_project` 有版本预检。新建项目新增「创建版本」下拉（本机已安装版本枚举，默认最高），以所选版本定向子进程内核后再创建；`attach` 在探测到多个不同版本 TIA Portal 实例并存时，显示「连接版本」选择器，按用户所选版本重启子进程（启动环境变量优先于「探测取最高」），消除多实例下 attach 误连最高版本的歧义。版本枚举纯 Win32/注册表实现，**不加载 Openness**，可安全预查询而不提前锁版本

### 修复（UI）
- **多级弹窗 z-order 遮挡**：无边框主窗 + WindowChrome 下二级弹窗落到下层被遮挡，统一在模态弹窗打开期间置顶

## [1.0.4] — 2026-07-16

### 优化（更新提示 UI）
- **状态栏新版本徽章美化**：底部状态栏「发现新版本」徽章由实心蓝底白字改为统一的「淡色描边药丸」风格（淡强调色底 + 1px 强调色描边 + 强调色图标/文字），呼吸动画调柔（透明度 1.0↔0.82、节奏放慢），并加悬停描边加粗反馈
- **关于页新版本徽章美化**：关于页「检查更新」旁的版本徽章同步改为淡色描边药丸样式，并由静态 `Border` 改为可点击按钮，点击直接触发检查更新
- **「发现新版本」对话框布局修复**：`FluentMessageBox` 内容区图标与左侧竖色条重叠——根因是二者同处一列且图标带负 `Margin`；重构为「色条 / 图标 / 正文」三独立列，消除重叠

## [1.0.3] — 2026-07-21

### 修复（多版本共存与环境检测）
- **Openness API 版本选择（P0）**：多台 TIA Portal 大版本共存（如 V15.1 + V18）或单安装内含多个 `PublicAPI\Vxx` 子目录时，此前一律「取最高」，导致打开 `.ap15_1` 项目却加载了不含 `ProjectBase` 的 V14 API，抛 `TypeLoadException`。新增 `OpennessVersionPreference` 统一版本选择策略：**精确匹配目标版本 > 取最高**；目标版本来源优先级为 **项目后缀（.apXX）> 环境变量 `TIA_TARGET_VERSION` > 运行中博途进程探测 > 取最高**
- **D 盘 / 非标准路径检测**：WPF 环境自检与 MCP 磁盘扫描此前对安装于 `D:\Siemens\Automation\Portal V*` 等非默认盘符的博途识别为「未安装」（红叉）。补注册表 + 全盘固定驱动器扫描，覆盖非 C 盘安装
- **进程版本探测**：`TiaService.Attach`/`EnsurePortal` 在加载 Openness 前，通过运行中的 `Siemens.Automation.Portal` 进程路径推断目标版本；WPF 启动 MCP 前同样探测并写入 `TIA_TARGET_VERSION` 环境变量

## [1.0.2] — 2026-07-19

### 修复（安全与纵深防御）
- **XXE（net48）**：`TiaService.ValidateSimaticMl` 此前在 .NET Framework 下用裸 `XDocument.Parse` 解析客户端传入的 XML（外部实体默认启用），改为统一走 `SafeParseXml`（DtdProcessing.Prohibit + XmlResolver=null）；修正此前错误注释（net48 默认并不禁止 DTD）
- **路径穿越 / 任意文件读取（P1）**：MCP 工具 `tia_import_block_from_file` 与 `tia_import_certificate` 直接使用客户端传入的 `filePath`，新增 `SafeResolveImportPath` 校验，仅允许从受控导出目录 `ExportDir` 内导入
- **更新链接白名单（P2）**：Gitee 返回的 `ReleaseUrl`/`DownloadUrl` 经 `Process.Start` 打开前，校验必须为 `https://gitee.com` 域，防止非常规 scheme 被 shell 误执行
- **进程启动参数（P2）**：WPF 本地 MCP 服务器启动由字符串拼接 `Arguments` 改为 `ArgumentList` 数组传参，消除任何命令行拼接风险
- **Openness 调用串行化（P0）**：`RunOpenness` 内部新增独立 `_opennessLock` 自串行化，覆盖此前漏锁的 Stdio 传输路径（SSE/HTTP 已加 `Program._toolLock`），避免多传输并发触碰非线程安全的 TIA Portal Openness 静态会话导致状态损坏/崩溃
- **危险确认标志可见性（P2）**：`_dangerousConfirmAllowed` 跨线程访问改为 `volatile`，保证 Openness COM 回调线程及时可见
- **WPF 未处理异常兜底（P2）**：`AddPlcWindow.Add_Click` 补 try/catch 吸收 async void 内 VM 异常；`NotificationService` 两个 `DispatcherTimer` tick lambda 加 try/catch，防止偶发集合异常冒泡到 Dispatcher 触发全局崩溃弹窗
- **编译修复（阻断级）**：修正两处导致项目无法编译的语法错误——`TiaService.ValidateSimaticMl` 报错消息中被误改为 ASCII 直引号（应中文弯引号，否则字符串提前闭合）；`Program.CloseTiaSession` 被误置于 `Program` 类闭合 `}` 之外（非法顶层方法，花括号不匹配）。实际 `dotnet build` 验证全仓相关工程均 0 错误

## [1.0.1] — 2026-07-19

### 修复（发版链路与运行时稳定性）
- **发布脚本**：`publish.ps1` 复制 MCP 服务器时使用 `-Filter` 数组触发参数绑定错误（脚本中断、文档未复制、pdb 未清理），改为 `Where-Object` 通配匹配；MCP 源路径缺失分支由静默赋值改为直接 `throw`；LICENSE / THIRD-PARTY-NOTICES 缺失时中断发版而非静默跳过
- **在线更新**：`UpdateService` Gitee 跳转链接补 `/tag/` 段，修复「去下载」跳 404
- **工艺流程总览**：导入布局时后台线程修改 ObservableCollection 可能导致崩溃，改为统一封送到 UI 线程；补订阅预填充节点的故障自动滚动事件
- **MCP 客户端**：重建客户端时先退订再订阅 `ServerExited`，避免匿名 lambda 叠加
- 版本号统一对齐至 1.0.1（Directory.Build.props / iss 注释 / 关于页与标题栏兜底）

## [1.0.0] — 2026-07-19

### 首个正式版本

#### 新增
- **WPF 操作台**（.NET 10）：Fluent 风格界面，浅/深双主题，265 个 MCP 工具的图形化操作
- **MCP 服务器**（net48 + TIA Portal Openness）：支持 stdio 与 HTTP/SSE 双传输
- **离线工程生成器**：把变量表 + 多个程序块组织成 `.tiaopen.json`，一键生成到 TIA
- **在线创建块**：FB/FC/OB（SCL 源码）与 DB（成员表格）在线创建入口
- **版本控制**：项目快照 + Git 集成 + 整包备份/恢复 + XML 语义化 diff
- **文档导出**：变量表 / 硬件清单 / 块清单 一键导出 Excel（多选项卡）或 CSV（UTF-8 BOM）
- **项目审计**：未使用块检测、地址冲突、重名变量、交叉引用分析
- **关于页**：版本号 / 运行时 / 技术栈 / 数据目录，快捷打开日志目录

#### 安全
- MCP HTTP 服务器本地托管模式启用 Bearer token 鉴权（防止本机其他进程无鉴权驱动 PLC）
- GitService 全部改用 ArgumentList 传参，SHA/remoteName/remoteUrl 校验防命令注入
- XML 解析统一禁用 DTD（XXE 防护）
- TIA 危险确认框（删除/擦除/格式化）默认拒绝自动确认，删除类工具显式声明放行
- 操作超时后会话标记为脏污，拒绝后续调用避免级联失败

#### 稳定性
- 修复 MCP HTTP 模式 Process WaitForExit+ReadToEnd 死锁
- MCP 子进程崩溃主动通知（订阅 Exited），避免 UI 误显示"运行中"空等超时
- 修复删除类工具被自家安全刹车误伤导致失效的高危回归
- 异步化 Git push/pull/commit，彻底解决 UI 冻结
- 12 个 async void 命令方法改 async Task，恢复重入保护与异常兜底
- 6 个导航 VM 实现 IDisposable + INavigationAware 单例，根治累积内存泄漏
- TaskScheduler.UnobservedTaskException 兜底
- 日志改后台批量写入（AsyncFileLogger），不阻塞 UI；跨午夜自动切文件

#### 用户体验
- 应用图标 / 版本号显示 / 关于页
- 主窗口最小尺寸约束（1024×640），对话框可缩放（小屏笔记本不再被截断）
- 高 DPI 下状态栏行高自适应
- 用户日志友好化：英文异常映射中文提示（45 处），完整堆栈写入 crash.log
- 深色主题视觉一致性（硬编码色改走主题资源）
- 危险操作二次确认统一 FluentMessageBox 风格

#### 工程
- 仓库清理：移除 12MB PDF 手册、TIA 测试工程二进制、17 份构建日志
- 完善的 .gitignore / .gitattributes
- 统一的应用元数据（版本/公司/版权）注入所有项目
- README 工具数与能力清单对齐

### 已知限制
- HMI 画面创建/导出为 MCP 接口能力，UI 仅做盘点（后续版本补全）
- 在线监控/强制变量为 MCP 接口能力，UI 暂未暴露
- 超大项目（数百块）下部分列表未虚拟化，后续优化
