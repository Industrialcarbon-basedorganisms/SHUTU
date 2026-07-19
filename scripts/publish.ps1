# 枢途 - 发布脚本
# 用法：在仓库根目录用 PowerShell 执行
#   pwsh scripts/publish.ps1              # 默认 Release + 自包含单文件（含 .NET Runtime，用户免装）
#   pwsh scripts/publish.ps1 -Clean       # 发版前彻底清理 obj/bin/artifacts，避免旧编译产物（如已删的 PageAlertBar.g.cs）残留
#   pwsh scripts/publish.ps1 -NoSelfContained   # 框架依赖（体积小，但用户需自装 .NET 10 Runtime）
#
# 产物：artifacts\TiaOpennessWpf\  （可直接打包成安装包的完整目录）

[CmdletBinding()]
param(
    [switch]$NoSelfContained,
    # 彻底清理 obj/bin/artifacts 后再构建。发版前推荐使用，确保不残留旧编译产物。
    [switch]$Clean,
    # 旧参数名（已弃用）：曾经 -SelfContained 表示启用自包含，现在默认就是自包含。
    # 仍声明此 switch 只为让 $PSBoundParameters.ContainsKey("SelfContained") 能检测到老脚本调用并发出弃用警告。
    [switch]$SelfContained,
    [string]$Configuration = "Release",
    [string]$Version       = $null
)

# 兼容旧参数名：检测到老调用就发弃用警告（参数值本身不影响结果，默认恒为自包含）。
if ($PSBoundParameters.ContainsKey("SelfContained")) {
    Write-Warning "参数 -SelfContained 已弃用（默认就是自包含）。如需框架依赖请用 -NoSelfContained。"
}
$SelfContained = -not $NoSelfContained

# Fix #15: 如果未指定版本号，从 Directory.Build.props 读取统一版本号
if (-not $Version) {
    $propsPath = Join-Path (Split-Path -Parent $PSScriptRoot) "Directory.Build.props"
    if (Test-Path $propsPath) {
        $props = [xml](Get-Content $propsPath -Encoding UTF8)
        # 读 VersionPrefix（字面量 1.0.2），不要读 <Version>（其值为 $(VersionPrefix) 这种 MSBuild 表达式，NuGet 还原阶段无法展开）
        $verNode = $props.SelectSingleNode("//VersionPrefix")
        if ($null -ne $verNode) { $Version = $verNode.InnerText }
        if (-not $Version) { $Version = "1.0.2" }
    } else {
        $Version = "1.0.2"
    }
}

$ErrorActionPreference = "Stop"
$repoRoot   = Split-Path -Parent $PSScriptRoot
$artifacts  = Join-Path $repoRoot "artifacts"
$outDir     = Join-Path $artifacts "TiaOpennessWpf"

Write-Host "=== TIA Openness 发布脚本 ===" -ForegroundColor Cyan
Write-Host "配置：$Configuration  自包含：$SelfContained  版本：$Version"
Write-Host "仓库根：$repoRoot"
Write-Host ""

# 1. 清理旧产物
Write-Host "[1/6] 清理旧产物..." -ForegroundColor Yellow
if ($Clean) {
    # -Clean 模式：彻底 dotnet clean 所有项目，清掉 obj/ 里的旧编译产物
    # （发版前推荐，确保不残留已删除源文件的 .g.cs 等）
    Write-Host "  -Clean 模式：执行 dotnet clean（彻底清理 obj/bin）..."
    dotnet clean $repoRoot\TiaOpenness.slnx -c $Configuration
    if ($LASTEXITCODE -ne 0) { Write-Warning "dotnet clean 失败（继续构建）" }
}
if (Test-Path $artifacts) { Remove-Item $artifacts -Recurse -Force }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

# 2. 还原 + 构建整个解决方案（确保 MCP net48 先编译，CopyServer 才有内容）
Write-Host "[2/6] 还原 + 构建解决方案..." -ForegroundColor Yellow
dotnet restore $repoRoot\TiaOpenness.slnx
if ($LASTEXITCODE -ne 0) { throw "dotnet restore 失败" }
dotnet build $repoRoot\TiaOpenness.slnx -c $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw "dotnet build 失败" }

# 3. 发布 WPF 主项目（单文件）
Write-Host "[3/6] 发布 WPF 主项目（单文件）..." -ForegroundColor Yellow
# 注意：不能加 --no-build，单文件打包需要 publish 阶段的打包动作；
# --self-contained 是布尔开关，false 必须作为独立 token 传入（不能写成 "--self-contained false" 一串）。
$publishArgs = @(
    "publish", "$repoRoot\TiaOpennessWpf\TiaOpennessWpf.csproj",
    "-c", $Configuration,
    "-r", "win-x64",
    "-p:PublishSingleFile=true",
    "-p:Version=$Version",
    "-o", $outDir
)
if ($SelfContained) {
    $publishArgs += "--self-contained"
    $publishArgs += "-p:IncludeNativeLibrariesForSelfExtract=true"
} else {
    $publishArgs += "--self-contained"
    $publishArgs += "false"
}
dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败" }

# 4. 复制 MCP 服务器到 Server\ 子目录（net48，独立于 WPF 的单文件）
Write-Host "[4/6] 复制 MCP 服务器到 Server\..." -ForegroundColor Yellow
$mcpSrc = Join-Path $repoRoot "TiaOpennessMcp\bin\$Configuration\net48"
if (-not (Test-Path $mcpSrc)) {
    throw "MCP 构建输出未找到: $mcpSrc（请确认步骤 [2/6] 的 dotnet build 已成功产出 net48 产物）"
}
$serverDir = Join-Path $outDir "Server"
New-Item -ItemType Directory -Path $serverDir -Force | Out-Null
Copy-Item -Path "$mcpSrc\*" -Destination $serverDir -Recurse -Force

# 删除 MCP 目录里的开发期残留日志/PID 与运行时不需要的大目录（避免打包进安装包）。
# - *.log / *.pid：开发期产生的日志与 PID 文件
# - win-x64 / win-x86：WPF 单文件 publish 时经 ProjectReference 产生的 MCP 重复副本（Server 根目录已有）
# - HW Parameter description：Openness 自带的硬件参数描述（约 60MB，运行时按需从 TIA 安装目录读取）
# - Schemas：Openness XSD（调试用，运行时不需要）
Get-ChildItem -Path $serverDir -Recurse -Include "*.log","TiaOpennessMcp.*.pid" -ErrorAction SilentlyContinue |
    Remove-Item -Force -ErrorAction SilentlyContinue
foreach ($sub in @("win-x64", "win-x86", "x64", "x86", "HW Parameter description", "Schemas")) {
    $p = Join-Path $serverDir $sub
    if (Test-Path $p) {
        Write-Host "  删除 Server\$sub（运行时不需要）"
        Remove-Item $p -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# 防御性删除 Siemens.Engineering.* / Siemens.Engineering.Hmi.*（含 dll + xml）：
# Openness 程序集不允许随开源项目再分发，运行时由 OpennessAssemblyResolver 从用户本机
# TIA Portal 加载。即使开发者本地忘了 clean 或 csproj 配置漏改，这里也确保不发出去。
Get-ChildItem -Path $serverDir -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -like "Siemens.Engineering*.dll" -or $_.Name -like "Siemens.Engineering*.xml" } |
    ForEach-Object {
        Write-Host "  删除 Server\$($_.Name)（Siemens Openness 不随包分发，运行时从本机 TIA Portal 加载）"
        Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue
    }

# 5. 依赖瘦身：删除 PlcHmi.Framework 经 SqlSugarCore 拖入但本应用用不到的数据库/云 DLL
Write-Host "[5/6] 依赖瘦身（删除无关数据库/云驱动 DLL）..." -ForegroundColor Yellow
$slimList = @(
    "Oracle.ManagedDataAccess.dll",
    "MySqlConnector.dll",
    "Npgsql.dll",
    "Kdbndp.dll",
    "DM.DmProvider.dll",
    "Oscar.Data.SqlClient.dll",
    "Microsoft.Data.SqlClient.dll",
    "Azure.Core.dll",
    "Azure.Identity.dll",
    "Microsoft.Identity.Client.dll",
    "Microsoft.Identity.Client.Extensions.Msal.dll",
    "Microsoft.IdentityModel.*.dll",
    "System.IdentityModel.Tokens.Jwt.dll",
    "Microsoft.IdentityModel.Logging.dll",
    "Microsoft.IdentityModel.Protocols.dll",
    "Microsoft.IdentityModel.Protocols.WsFederation.dll",
    "Microsoft.IdentityModel.Tokens.dll",
    "Microsoft.IdentityModel.Validation.dll",
    "Microsoft.IdentityModel.Xml.dll"
)
foreach ($pattern in $slimList) {
    Get-ChildItem -Path $outDir -Filter $pattern -ErrorAction SilentlyContinue |
        ForEach-Object {
            Write-Host "  删除 $($_.Name)"
            Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue
        }
}

# 6. 复制 README/LICENSE/CHANGELOG/THIRD-PARTY-NOTICES 到产物根，并删除调试符号（pdb，发布版不需要）
Write-Host "[6/6] 复制文档 + 清理 pdb..." -ForegroundColor Yellow
Copy-Item (Join-Path $repoRoot "README.md") $outDir -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $repoRoot "CHANGELOG.md") $outDir -Force -ErrorAction SilentlyContinue
# 许可证与第三方声明为合规必需文件，缺失必须中断发版（不可静默跳过）
foreach ($doc in @("LICENSE", "THIRD-PARTY-NOTICES.txt")) {
    $docSrc = Join-Path $repoRoot $doc
    if (-not (Test-Path $docSrc)) { throw "发版必备文件缺失: $docSrc" }
    Copy-Item $docSrc $outDir -Force
}
Get-ChildItem -Path $outDir -Recurse -Include "*.pdb" -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "  删除 $($_.Name)"
    Remove-Item $_.FullName -Force -ErrorAction SilentlyContinue
}

# 统计体积
$totalSize = (Get-ChildItem $outDir -Recurse | Measure-Object -Property Length -Sum).Sum / 1MB
Write-Host ""
Write-Host "=== 发布完成 ===" -ForegroundColor Green
Write-Host ("产物目录：{0}" -f $outDir)
Write-Host ("总大小：{0:N1} MB" -f $totalSize)
Write-Host "exe：$outDir\TiaOpennessWpf.exe"
Write-Host ""
Write-Host "下一步：用 Inno Setup 编译 installer\TiaOpenness.iss 生成安装包。" -ForegroundColor Cyan
