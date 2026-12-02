<#
.SYNOPSIS
  Draws the fiypdf mark into the PNG and ICO files in assets/brand (docs/fiypdf-plan.md, phase 1).

.DESCRIPTION
  The shapes are those of assets/brand/fiypdf-mark.svg, drawn at each size rather than scaled down
  from one large picture, so small icons stay sharp. The files are committed: packaging copies them
  and needs no drawing tools. Run this again only when the mark changes.

  Writes fiypdf-<size>.png for each size below, and fiypdf.ico with the sizes Windows uses for the
  program, its shortcuts and its taskbar button. Windows only (System.Drawing); Windows PowerShell 5.1
  or PowerShell 7.

  With -InstallerPictures, writes only the installer's page pictures, as BMP files at 100, 125, 150
  and 200 % display scaling. tools/package/package-installer.ps1 makes them when it builds the
  installer, so they are not committed.

.EXAMPLE
  powershell -File tools/brand/make-icons.ps1
  powershell -File tools/brand/make-icons.ps1 -InstallerPictures -Output artifacts/installer-pictures
#>
param([string] $Output, [switch] $InstallerPictures)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path (Split-Path $PSScriptRoot)
if (-not $Output) { $Output = Join-Path $RepoRoot 'assets/brand' }
Add-Type -AssemblyName System.Drawing

$TileColour = [System.Drawing.Color]::FromArgb(0x0F, 0x6E, 0x62)
$FoldColour = [System.Drawing.Color]::FromArgb(0x4C, 0xC2, 0xAE)
$LetterColour = [System.Drawing.Color]::White

# PNG sizes: the ICO's, the MSIX logos (44, 50, 150), Linux (256) and the macOS master (1024).
$PngSizes = 16, 20, 24, 32, 40, 44, 48, 50, 64, 150, 256, 1024
$IcoSizes = 16, 20, 24, 32, 40, 48, 64, 256

function New-MarkPicture([int] $Size) {
    $bitmap = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.ScaleTransform($Size / 40.0, $Size / 40.0)

        # The tile: x 2 to 38, corners of radius 9.
        $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
        $tile.AddArc(2, 2, 18, 18, 180, 90)
        $tile.AddArc(20, 2, 18, 18, 270, 90)
        $tile.AddArc(20, 20, 18, 18, 0, 90)
        $tile.AddArc(2, 20, 18, 18, 90, 90)
        $tile.CloseFigure()
        $brush = New-Object System.Drawing.SolidBrush $TileColour
        $g.FillPath($brush, $tile)
        $brush.Dispose()

        # The folded corner, inside the tile: its outer edge is the tile's corner.
        $fold = New-Object System.Drawing.Drawing2D.GraphicsPath
        $fold.AddLine(28, 2, 29, 2)
        $fold.AddArc(20, 2, 18, 18, 270, 90)
        $fold.AddLine(38, 11, 38, 12)
        $fold.AddLine(38, 12, 31, 12)
        $fold.AddArc(28, 6, 6, 6, 90, 90)
        $fold.CloseFigure()
        $g.SetClip($tile)
        $brush = New-Object System.Drawing.SolidBrush $FoldColour
        $g.FillPath($brush, $fold)
        $brush.Dispose()
        $g.ResetClip()

        # The f: a stem with a rounded top, and its bar.
        $pen = New-Object System.Drawing.Pen $LetterColour, 3.6
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
        $stem = New-Object System.Drawing.Drawing2D.GraphicsPath
        $stem.AddLine(15, 31, 15, 16.5)
        $stem.AddArc(15, 11, 11, 11, 180, 90)
        $stem.AddLine(20.5, 11, 23, 11)
        $g.DrawPath($pen, $stem)
        $g.DrawLine($pen, 11.5, 19.5, 22.5, 19.5)
        $pen.Dispose()
    }
    finally { $g.Dispose() }
    $bitmap
}

function Get-PngBytes([int] $Size) {
    $picture = New-MarkPicture $Size
    $stream = New-Object System.IO.MemoryStream
    try {
        $picture.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        , $stream.ToArray()
    }
    finally { $picture.Dispose(); $stream.Dispose() }
}

function Save-InstallerPicture([int] $Width, [int] $Height, [int] $MarkSize, [System.Drawing.Color] $Background, [string] $Path) {
    $canvas = New-Object System.Drawing.Bitmap $Width, $Height, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($canvas)
    $mark = New-MarkPicture $MarkSize
    try {
        $g.Clear($Background)
        $g.DrawImage($mark, [int](($Width - $MarkSize) / 2), [int](($Height - $MarkSize) / 2), $MarkSize, $MarkSize)
        $canvas.Save($Path, [System.Drawing.Imaging.ImageFormat]::Bmp)
    }
    finally { $mark.Dispose(); $g.Dispose(); $canvas.Dispose() }
}

New-Item -ItemType Directory -Force $Output | Out-Null
if ($InstallerPictures) {
    # The large picture is on the installer's last page, the small one in the corner of the others.
    $tint = [System.Drawing.Color]::FromArgb(0xE6, 0xF2, 0xEF)
    foreach ($scale in 100, 125, 150, 200) {
        $f = $scale / 100
        Save-InstallerPicture ([int](164 * $f)) ([int](314 * $f)) ([int](96 * $f)) $tint (Join-Path $Output "installer-large-$scale.bmp")
        Save-InstallerPicture ([int](55 * $f)) ([int](55 * $f)) ([int](44 * $f)) ([System.Drawing.Color]::White) (Join-Path $Output "installer-small-$scale.bmp")
    }
    Get-ChildItem $Output -Filter 'installer-*.bmp' | ForEach-Object { '{0,-24} {1,8:N0} bytes' -f $_.Name, $_.Length }
    return
}

$pngs = @{}
foreach ($size in $PngSizes) {
    $pngs[$size] = Get-PngBytes $size
    [System.IO.File]::WriteAllBytes((Join-Path $Output "fiypdf-$size.png"), $pngs[$size])
}

# An ICO of PNG images, which Windows reads from Vista on: a 6-byte header, a 16-byte entry per
# image, then the images.
$ico = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $ico
$writer.Write([UInt16]0)
$writer.Write([UInt16]1)
$writer.Write([UInt16]$IcoSizes.Count)
$offset = 6 + 16 * $IcoSizes.Count
foreach ($size in $IcoSizes) {
    $edge = if ($size -ge 256) { 0 } else { $size }
    $writer.Write([byte]$edge)
    $writer.Write([byte]$edge)
    $writer.Write([byte]0)
    $writer.Write([byte]0)
    $writer.Write([UInt16]1)
    $writer.Write([UInt16]32)
    $writer.Write([UInt32]$pngs[$size].Length)
    $writer.Write([UInt32]$offset)
    $offset += $pngs[$size].Length
}
foreach ($size in $IcoSizes) { $writer.Write($pngs[$size]) }
$writer.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $Output 'fiypdf.ico'), $ico.ToArray())
$writer.Dispose()

Get-ChildItem $Output -File | Where-Object Extension -in '.png', '.ico' | ForEach-Object { '{0,-18} {1,8:N0} bytes' -f $_.Name, $_.Length }
