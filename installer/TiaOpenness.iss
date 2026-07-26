; 枢途 — Inno Setup 安装脚本
; 用法：iscc installer\TiaOpenness.iss
; 环境要求：Inno Setup 6.3.0+（WizardStyle=modern windows11 需要该版本，老版本会报错）
; 发布建议：用 signtool 对安装包与卸载程序做数字签名，否则用户安装时出现 SmartScreen 警告
;           （可选在 [Setup] 加 SignedUninstaller=yes）
;
; 前置：先运行 scripts\publish.ps1（默认自包含）生成 artifacts\TiaOpennessWpf\ 完整目录。
; 自包含模式已内置 .NET 10 Runtime，安装包不再需要单独分发 Runtime，用户机器零依赖。
;
; 版本号单源：MyAppVersion 从产物 exe 的 FileVersion 读取（由 Directory.Build.props 注入），
; 发版时只需改 Directory.Build.props 的 VersionPrefix 一处，iss 自动跟随，无需手动同步。

#define MyAppName        "枢途"
#define MyAppNameLong    "枢途 — TIA Portal 自动化生成台"
#define MyAppPublisher   "工业碳基生命体"
#define MyAppURL         "https://gitee.com/zmx371525/shutu"
#define MyAppExeName     "TiaOpennessWpf.exe"

; 仓库根目录（相对本 iss 文件所在目录 installer\ 往上一级）。
#define RepoRoot ".."

; 版本号从已发布的 exe 文件版本信息读取（GetFileVersion 返回 "1.0.0.0" 4 段）。
; 取前 3 段组成显示版本 "1.0.2"，与 UpdateService 比对的 Version(3) 一致。
; 这样发版只需改 Directory.Build.props 的 VersionPrefix，避免 iss 与 csproj 版本号漂移。
; 实现方式：用 RPos 找最后一个 '.'，Copy 它之前的部分。GetFileVersion 无效时（exe 不存在）
; 退回兜底 "0.0.0" 让 iscc 编译报错可见（避免静默用错版本）。
#define FullVersion      GetFileVersion(RepoRoot + "\artifacts\TiaOpennessWpf\" + MyAppExeName)
#define MyAppVersion     FullVersion == "" ? "0.0.0" : Copy(FullVersion, 1, RPos(".", FullVersion) - 1)

[Setup]
; AppId 唯一标识本应用，升级时靠它识别同一产品（切勿与其他应用重复）。
; 值为 "{{GUID}" 形式，由 Inno 渲染为带花括号的 {GUID}（合法 AppId，非 32 字符裸 GUID）。1.x 全生命周期保持不变。
AppId={{B8F3A2E1-2026-4F1A-9C3B-A1B2C3D4E5F6}
; AppMutex 与 App.xaml.cs 的 Mutex 名必须完全字符串匹配（包括 Global\ 前缀）。
; Inno Setup 用 OpenMutex 探测内核对象，不会自动补 Global\，丢前缀会导致升级时检测不到
; 正在运行的实例，继续覆盖写文件时 main exe 被占用 → 升级失败/文件损坏。
AppMutex=Global\TiaOpennessWpf_SingleInstance
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
; 安装包文件名：枢途_1.0.2_安装程序.exe
OutputDir={#RepoRoot}\artifacts\installer
OutputBaseFilename=枢途_{#MyAppVersion}_安装程序
; 安装程序自身图标（setup.exe 在任务栏/文件管理器的图标）
SetupIconFile={#RepoRoot}\TiaOpennessWpf\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}

; 控制面板"程序和功能"里的版本信息
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}.0
VersionInfoCompany={#MyAppPublisher}
; 压缩与外观
SolidCompression=yes
WizardStyle=modern windows11
; 压缩：lzma2 + ultra（最高压缩率，且比 ultra64 省内存、打包更快）；
;   若安装包体积优先于打包耗时，可改回 lzma2/ultra64。
Compression=lzma2/ultra
; 仅 64 位（WPF 单文件发布为 win-x64）
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; 安装到 Program Files 需管理员
PrivilegesRequired=admin
; 升级时自动关闭占用文件的进程（Restart Manager 检测锁），避免“无法替换文件”错误。
; force = 不弹“关闭应用”确认框，直接关闭（安装包已在 PrepareToInstall 提前处理）。
CloseApplications=force
RestartApplications=no

[Languages]
; 简体中文语言包（ChineseSimplified.isl）是 Inno Setup 官方非内置语言，需单独下载放到
; Languages 目录。若机器上没有该文件则回退为英文（Default.isl），不影响安装包功能。
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; 主程序 + Server 子目录（publish.ps1 产物整体打包）。
; 自包含模式：WPF 单文件已内置 .NET 10 Runtime，无需单独分发或安装。
Source: "{#RepoRoot}\artifacts\TiaOpennessWpf\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; 安装完成可选启动
Filename: "{app}\{#MyAppExeName}"; Description: "立即启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 清理程序运行时写入本地的用户数据（位于 %LOCALAPPDATA%，默认不在 {app} 内，卸载不会自动删）
Type: filesandordirs; Name: "{localappdata}\TiaOpennessWpf"
Type: filesandordirs; Name: "{localappdata}\TiaOpennessMcp"

[Code]
// ============================================================================
// 升级清理：安装前确保主程序与 MCP 服务器进程已退出，释放文件锁。
// 解决“软件更新时无法替换文件”问题：TiaOpennessWpf.exe 或 TiaOpennessMcp.exe
// 仍在运行导致安装包无法覆写。
// ============================================================================

procedure KillProcess(Name: string);
var
  ResultCode: Integer;
begin
  // taskkill /F /IM 强制结束指定名称的所有进程（找不到时 ResultCode≠0，无害）。
  Exec('taskkill', '/F /IM ' + Name, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  NeedsRestart := False;
  // 先关闭 MCP 服务器（子进程，锁住 Server\ 目录下文件）
  KillProcess('TiaOpennessMcp.exe');
  // 再关闭主程序（锁住主 exe 及运行时 DLL）
  KillProcess('TiaOpennessWpf.exe');
  // 给进程退出的缓冲时间（单文件 exe 释放可能有延迟）
  Sleep(800);
end;

// ============================================================================
// 前置依赖检查：本软件依赖本机已安装 TIA Portal（V18 或更高版本）及其 Openness API。
// 缺少时博途自动化功能不可用，故安装前提示用户，允许继续或终止安装。
// ============================================================================

function IsTiaPortalInstalled(): Boolean;
begin
  // 只要存在以下任一注册表项即视为已安装 TIA Portal / Openness：
  //   - Siemens Openness API 注册键（核心依赖，决定能否加载 Siemens.Engineering.dll）
  //   - TIA Portal V18 安装键（各版本键名形如 "Portal V18"）
  Result :=
    RegKeyExists(HKEY_LOCAL_MACHINE, 'SOFTWARE\Siemens\Automation\Openness') or
    RegKeyExists(HKEY_LOCAL_MACHINE, 'SOFTWARE\WOW6432Node\Siemens\Automation\Openness') or
    RegKeyExists(HKEY_LOCAL_MACHINE, 'SOFTWARE\Siemens\Automation\Portal V18') or
    RegKeyExists(HKEY_LOCAL_MACHINE, 'SOFTWARE\WOW6432Node\Siemens\Automation\Portal V18');
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not IsTiaPortalInstalled() then
  begin
    if MsgBox('未检测到本机已安装 TIA Portal（V18 或更高版本）。' + #13#10 +
              '本软件依赖 TIA Portal Openness 才能操作博途项目，缺少它将无法使用核心功能。' + #13#10#13#10 +
              '是否仍要继续安装？',
              mbConfirmation, MB_YESNO) = IDNO then
      Result := False;
  end;
end;

