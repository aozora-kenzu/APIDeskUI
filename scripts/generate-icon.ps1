<#
.SYNOPSIS
    Generates custom APIDeskUI application icons (appicon.png and multi-size icon.ico)
    in GitHub Dark visual style without external image dependencies.
#>
param(
    [string]$OutputDir = (Join-Path $PSScriptRoot '..\src\APIDeskUI.App\Assets')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing

function New-RoundedRectPath {
    param(
        [float]$X,
        [float]$Y,
        [float]$Width,
        [float]$Height,
        [float]$Radius
    )
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [float]([Math]::Min($Radius * 2.0, [Math]::Min($Width, $Height)))
    if ($d -le 0.5) {
        $path.AddRectangle((New-Object System.Drawing.RectangleF($X, $Y, $Width, $Height)))
        return $path
    }
    $path.AddArc($X, $Y, $d, $d, 180, 90)
    $path.AddArc([float]($X + $Width - $d), $Y, $d, $d, 270, 90)
    $path.AddArc([float]($X + $Width - $d), [float]($Y + $Height - $d), $d, $d, 0, 90)
    $path.AddArc($X, [float]($Y + $Height - $d), $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-APIDeskBitmap {
    param([int]$Size)

    $bmp = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$Size
    $pad = [float]([Math]::Max(1.0, $s * 0.045))
    $rectSize = [float]($s - ($pad * 2.0))
    $radius = [float]($s * 0.22)

    # GitHub Dark rounded tile (#161b22 -> #0d1117)
    $pt1 = New-Object System.Drawing.PointF($pad, $pad)
    $pt2 = New-Object System.Drawing.PointF([float]($pad + $rectSize), [float]($pad + $rectSize))
    $cTop = [System.Drawing.Color]::FromArgb(255, 22, 27, 34)
    $cBot = [System.Drawing.Color]::FromArgb(255, 13, 17, 23)

    $bgPath = New-RoundedRectPath -X $pad -Y $pad -Width $rectSize -Height $rectSize -Radius $radius
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($pt1, $pt2, $cTop, $cBot)
    $g.FillPath($bgBrush, $bgPath)

    # Subtle ambient radial glow top-left (#58a6ff) and bottom-right (#3fb950)
    $g.SetClip($bgPath)
    $glow1 = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glow1.AddEllipse($pad, $pad, [float]($rectSize * 0.88), [float]($rectSize * 0.88))
    $glowBrush1 = New-Object System.Drawing.Drawing2D.PathGradientBrush($glow1)
    $glowBrush1.CenterColor = [System.Drawing.Color]::FromArgb(52, 88, 166, 255)
    $glowBrush1.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 88, 166, 255))
    $g.FillPath($glowBrush1, $glow1)

    $glow2 = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glow2.AddEllipse([float]($pad + $rectSize * 0.24), [float]($pad + $rectSize * 0.24), [float]($rectSize * 0.85), [float]($rectSize * 0.85))
    $glowBrush2 = New-Object System.Drawing.Drawing2D.PathGradientBrush($glow2)
    $glowBrush2.CenterColor = [System.Drawing.Color]::FromArgb(44, 63, 185, 80)
    $glowBrush2.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 63, 185, 80))
    $g.FillPath($glowBrush2, $glow2)
    $g.ResetClip()

    # Outer border (#30363d)
    $borderWidth = [float]([Math]::Max(1.0, $s * 0.032))
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 48, 54, 61), $borderWidth)
    $g.DrawPath($borderPen, $bgPath)

    # API Desk hexagonal/rounded hub frame (#58a6ff)
    $stroke = [float]([Math]::Max(1.3, $s * 0.056))
    $bluePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 88, 166, 255), $stroke)
    $bluePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $bluePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $bluePen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $fgPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 230, 237, 243), [float]([Math]::Max(1.2, $stroke * 0.92)))
    $fgPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $fgPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $fgPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $blueFill = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(36, 47, 129, 247))
    $greenBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 63, 185, 80))
    $purpleBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 188, 140, 255))
    $blueBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 88, 166, 255))

    # Central API console card
    $cardW = [float]($s * 0.56)
    $cardH = [float]($s * 0.48)
    $cardX = [float](($s - $cardW) / 2.0)
    $cardY = [float](($s - $cardH) / 2.0)
    $cardR = [float]($s * 0.12)

    $cardPath = New-RoundedRectPath -X $cardX -Y $cardY -Width $cardW -Height $cardH -Radius $cardR
    $g.FillPath($blueFill, $cardPath)
    $g.DrawPath($bluePen, $cardPath)

    # Side API connector pins (left & right) symbolizing Multi-Protocol Custom API endpoints
    $pinLen = [float]($s * 0.09)
    $pinY1 = [float]($cardY + ($cardH * 0.32))
    $pinY2 = [float]($cardY + ($cardH * 0.68))
    $g.DrawLine($bluePen, [float]($cardX - $pinLen), $pinY1, $cardX, $pinY1)
    $g.DrawLine($bluePen, [float]($cardX - $pinLen), $pinY2, $cardX, $pinY2)
    $g.DrawLine($bluePen, [float]($cardX + $cardW), $pinY1, [float]($cardX + $cardW + $pinLen), $pinY1)
    $g.DrawLine($bluePen, [float]($cardX + $cardW), $pinY2, [float]($cardX + $cardW + $pinLen), $pinY2)

    # Inside glyph: stylized "{ / }" API symbol in crisp foreground (#e6edf3)
    $midY = [float]($cardY + ($cardH * 0.50))
    $halfH = [float]($cardH * 0.22)

    # Left chevron '<'
    $lx1 = [float]($cardX + ($cardW * 0.30))
    $lx2 = [float]($cardX + ($cardW * 0.19))
    $g.DrawLine($fgPen, $lx1, [float]($midY - $halfH), $lx2, $midY)
    $g.DrawLine($fgPen, $lx2, $midY, $lx1, [float]($midY + $halfH))

    # Center slash '/'
    $sx1 = [float]($cardX + ($cardW * 0.55))
    $sx2 = [float]($cardX + ($cardW * 0.45))
    $g.DrawLine($bluePen, $sx1, [float]($midY - $halfH), $sx2, [float]($midY + $halfH))

    # Right chevron '>'
    $rx1 = [float]($cardX + ($cardW * 0.70))
    $rx2 = [float]($cardX + ($cardW * 0.81))
    $g.DrawLine($fgPen, $rx1, [float]($midY - $halfH), $rx2, $midY)
    $g.DrawLine($fgPen, $rx2, $midY, $rx1, [float]($midY + $halfH))

    # 3 protocol indicator dots at bottom (#58a6ff OpenAI, #bc8cff Anthropic, #3fb950 Gemini)
    $dotR = [float]([Math]::Max(1.4, $s * 0.045))
    $dotY = [float]($cardY + $cardH + ($s * 0.115))
    $dotGap = [float]($s * 0.14)
    $centerX = [float]($s * 0.50)

    $g.FillEllipse($blueBrush, [float]($centerX - $dotGap - $dotR), [float]($dotY - $dotR), [float]($dotR * 2.0), [float]($dotR * 2.0))
    $g.FillEllipse($purpleBrush, [float]($centerX - $dotR), [float]($dotY - $dotR), [float]($dotR * 2.0), [float]($dotR * 2.0))
    $g.FillEllipse($greenBrush, [float]($centerX + $dotGap - $dotR), [float]($dotY - $dotR), [float]($dotR * 2.0), [float]($dotR * 2.0))

    $cardPath.Dispose()
    $blueBrush.Dispose()
    $purpleBrush.Dispose()
    $greenBrush.Dispose()
    $blueFill.Dispose()
    $fgPen.Dispose()
    $bluePen.Dispose()
    $borderPen.Dispose()
    $glowBrush2.Dispose()
    $glow2.Dispose()
    $glowBrush1.Dispose()
    $glow1.Dispose()
    $bgBrush.Dispose()
    $bgPath.Dispose()
    $g.Dispose()

    return $bmp
}

function Write-MultiSizeIco {
    param(
        [string]$IcoPath,
        [int[]]$Sizes
    )

    $pngBuffers = New-Object System.Collections.ArrayList
    foreach ($sz in $Sizes) {
        $bmp = New-APIDeskBitmap -Size $sz
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        [void]$pngBuffers.Add(@($sz, $ms.ToArray()))
        $ms.Dispose()
        $bmp.Dispose()
    }

    $fs = [System.IO.File]::Open($IcoPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write)
    $bw = New-Object System.IO.BinaryWriter($fs)

    $bw.Write([UInt16]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]$pngBuffers.Count)

    $offset = 6 + (16 * $pngBuffers.Count)
    foreach ($entry in $pngBuffers) {
        $sz = [int]$entry[0]
        $bytes = [byte[]]$entry[1]
        $dim = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
        $bw.Write($dim)
        $bw.Write($dim)
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([UInt16]1)
        $bw.Write([UInt16]32)
        $bw.Write([UInt32]$bytes.Length)
        $bw.Write([UInt32]$offset)
        $offset += $bytes.Length
    }

    foreach ($entry in $pngBuffers) {
        $bytes = [byte[]]$entry[1]
        $bw.Write($bytes)
    }

    $bw.Flush()
    $bw.Dispose()
    $fs.Dispose()
}

if (-not (Test-Path $OutputDir)) {
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
}

$resolvedOut = (Resolve-Path $OutputDir).Path
$pngPath = Join-Path $resolvedOut 'appicon.png'
$icoPath = Join-Path $resolvedOut 'icon.ico'

$mainBmp = New-APIDeskBitmap -Size 256
$mainBmp.Save($pngPath, [System.Drawing.Imaging.ImageFormat]::Png)
$mainBmp.Dispose()

Write-MultiSizeIco -IcoPath $icoPath -Sizes @(16, 24, 32, 48, 64, 128, 256)

Write-Host "Generated PNG: $pngPath"
Write-Host "Generated ICO: $icoPath"
