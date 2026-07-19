# 博途匠应用图标渲染脚本
# 把 Icon/app_icon.svg 的设计用 System.Drawing 渲染成多分辨率 PNG + ICO
# 用法：powershell -ExecutionPolicy Bypass -File Icon/render_icon.ps1

Add-Type -AssemblyName System.Drawing

$sizes = @(256, 128, 64, 48, 32, 24, 16)
$bmps = @{}

foreach ($size in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $bmp.SetResolution(96, 96)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $scale = $size / 256.0

    # 坐标缩放
    function S($v) { return [int]($v * $scale) }

    # === 1) 圆角方块底板 ===
    $r = S 48; $x = S 8; $y = S 8; $w = S 240; $h = S 240
    $tilePath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $tilePath.AddArc($x, $y, $d, $d, 180, 90)
    $tilePath.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $tilePath.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $tilePath.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $tilePath.CloseFigure()
    $g.FillPath([System.Drawing.Brushes]::White, $tilePath)

    # === 2) 梯形图（靛蓝）===
    $indigo = [System.Drawing.Color]::FromArgb(0x4F, 0x46, 0xE5)
    $penW = [Math]::Max(1, [int](7 * $scale))
    $pen = New-Object System.Drawing.Pen($indigo, $penW)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $brushIndigo = New-Object System.Drawing.SolidBrush($indigo)

    # 左母线
    $g.FillRectangle($brushIndigo, (S 56), (S 56), [Math]::Max(2, (S 8)), (S 144))

    # 第一行：常开触点 [ ]
    $y1 = S 92
    $g.DrawLine($pen, (S 64), $y1, (S 100), $y1)
    $g.DrawLine($pen, (S 108), (S 78), (S 108), (S 106))
    $g.DrawLine($pen, (S 128), (S 78), (S 128), (S 106))
    $g.DrawLine($pen, (S 136), $y1, (S 180), $y1)

    # 第二行：线圈 ( )
    $y2 = S 164
    $g.DrawLine($pen, (S 64), $y2, (S 100), $y2)
    $coilR = [Math]::Max(4, (S 18))
    $g.DrawEllipse($pen, (S 118) - $coilR, $y2 - $coilR, $coilR * 2, $coilR * 2)
    $g.DrawLine($pen, (S 136), $y2, (S 180), $y2)

    # 右母线（半透明）
    $fadeColor = [System.Drawing.Color]::FromArgb(90, $indigo)
    $penFade = New-Object System.Drawing.Pen($fadeColor, $penW)
    $g.DrawLine($penFade, (S 180), (S 92), (S 180), (S 164))

    # === 3) AI 节点六边形（青色实色 + 白边，简洁稳健）===
    $cyan = [System.Drawing.Color]::FromArgb(0x06, 0xB6, 0xD4)
    $brushCyan = New-Object System.Drawing.SolidBrush($cyan)
    $pts = @(
        (New-Object System.Drawing.PointF((S 190), (S 166)))
        (New-Object System.Drawing.PointF((S 211), (S 178)))
        (New-Object System.Drawing.PointF((S 211), (S 202)))
        (New-Object System.Drawing.PointF((S 190), (S 214)))
        (New-Object System.Drawing.PointF((S 169), (S 202)))
        (New-Object System.Drawing.PointF((S 169), (S 178)))
    )
    $polyPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $polyPath.AddPolygon($pts)
    $g.FillPath($brushCyan, $polyPath)
    $penWhite = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [Math]::Max(1, (S 3)))
    $g.DrawPath($penWhite, $polyPath)

    # 中心白点
    $dotR = [Math]::Max(2, (S 6))
    $g.FillEllipse([System.Drawing.Brushes]::White, (S 190) - $dotR, (S 190) - $dotR, $dotR * 2, $dotR * 2)

    $bmps[$size] = $bmp
    $g.Dispose()
}

# 保存 256 PNG（预览 + 关于页）
$bmps[256].Save((Join-Path $PSScriptRoot 'app_icon.png'), [System.Drawing.Imaging.ImageFormat]::Png)
Write-Host 'PNG saved: app_icon.png (256x256)'

# 合成多分辨率 ICO：用 ArrayList 按索引存 PNG 字节（避开 PowerShell 哈希表 int key 的坑）
$sorted = $sizes | Sort-Object -Descending
# 每个尺寸的 PNG 字节，按 sorted 顺序存数组
$pngList = New-Object System.Collections.ArrayList
foreach ($size in $sorted) {
    $ms = New-Object System.IO.MemoryStream
    $bmps[[int]$size].Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    [void]$pngList.Add($ms.ToArray())
    $ms.Dispose()
}

# 用 List[byte] 拼最终 ICO
$list = New-Object System.Collections.Generic.List[byte]
function Write-U16($v) { $list.Add([byte]($v -band 0xFF)); $list.Add([byte](($v -shr 8) -band 0xFF)) }
function Write-U32($v) {
    $list.Add([byte]($v -band 0xFF))
    $list.Add([byte](($v -shr 8) -band 0xFF))
    $list.Add([byte](($v -shr 16) -band 0xFF))
    $list.Add([byte](($v -shr 24) -band 0xFF))
}

# ICONDIR
Write-U16 0
Write-U16 1
Write-U16 $sorted.Count

# ICONDIRENTRY(16) × count
$dataOffset = 6 + 16 * $sorted.Count
for ($i = 0; $i -lt $sorted.Count; $i++) {
    $size = [int]$sorted[$i]
    $b = [byte[]]$pngList[$i]
    $dim = if ($size -eq 256) { 0 } else { $size }
    $list.Add([byte]$dim)
    $list.Add([byte]$dim)
    $list.Add([byte]0)
    $list.Add([byte]0)
    Write-U16 1
    Write-U16 32
    Write-U32 $b.Length
    Write-U32 $dataOffset
    $dataOffset += $b.Length
}
# 图像数据
for ($i = 0; $i -lt $pngList.Count; $i++) {
    $list.AddRange([byte[]]$pngList[$i])
}

[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'app_icon.ico'), $list.ToArray())
Write-Host ('ICO saved: app_icon.ico (' + $list.Count + ' bytes, ' + $sorted.Count + ' resolutions)')

foreach ($size in $sizes) { $bmps[$size].Dispose() }
Write-Host 'Done.'
