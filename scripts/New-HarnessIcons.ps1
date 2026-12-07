<#
.SYNOPSIS
  Generates the rounded-tile .ico files for both harnesses (multi-size PNG ICO).
  Re-run after changing colours or glyphs.
#>
Add-Type -AssemblyName System.Drawing

function New-TileIcon {
    param([string]$Path, [string]$From, [string]$To, [int]$Glyph)

    $sizes = 16, 24, 32, 48, 64, 128, 256
    $pngs = foreach ($s in $sizes) {
        $bmp = [System.Drawing.Bitmap]::new($s, $s)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $g.TextRenderingHint = 'AntiAliasGridFit'
        $g.Clear([System.Drawing.Color]::Transparent)

        $pad = [math]::Max(1, [math]::Round($s * 0.04))
        $rect = [System.Drawing.RectangleF]::new($pad, $pad, $s - 2 * $pad, $s - 2 * $pad)
        $r = $rect.Width * 0.28
        $gp = [System.Drawing.Drawing2D.GraphicsPath]::new()
        $gp.AddArc($rect.X, $rect.Y, $r, $r, 180, 90)
        $gp.AddArc($rect.Right - $r, $rect.Y, $r, $r, 270, 90)
        $gp.AddArc($rect.Right - $r, $rect.Bottom - $r, $r, $r, 0, 90)
        $gp.AddArc($rect.X, $rect.Bottom - $r, $r, $r, 90, 90)
        $gp.CloseFigure()

        $brush = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
            $rect, [System.Drawing.ColorTranslator]::FromHtml($From), [System.Drawing.ColorTranslator]::FromHtml($To), 45.0)
        $g.FillPath($brush, $gp)

        $fontName = if ((New-Object System.Drawing.Text.InstalledFontCollection).Families.Name -contains 'Segoe Fluent Icons') { 'Segoe Fluent Icons' } else { 'Segoe MDL2 Assets' }
        $font = [System.Drawing.Font]::new($fontName, [single]($s * 0.42), [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
        $fmt = [System.Drawing.StringFormat]::new()
        $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
        $g.DrawString([string][char]$Glyph, $font, [System.Drawing.Brushes]::White, $rect, $fmt)

        $ms = [System.IO.MemoryStream]::new()
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $g.Dispose(); $bmp.Dispose()
        , @($s, $ms.ToArray())
    }

    $out = [System.IO.MemoryStream]::new()
    $w = [System.IO.BinaryWriter]::new($out)
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
    $offset = 6 + 16 * $pngs.Count
    foreach ($p in $pngs) {
        $s = $p[0]; $data = $p[1]
        $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
        $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
        $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32)
        $w.Write([uint32]$data.Length); $w.Write([uint32]$offset)
        $offset += $data.Length
    }
    foreach ($p in $pngs) { $w.Write([byte[]]$p[1]) }
    $w.Flush()
    New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null
    [System.IO.File]::WriteAllBytes($Path, $out.ToArray())
    Write-Host "Wrote $Path"
}

$root = Split-Path $PSScriptRoot
New-TileIcon -Path (Join-Path $root 'src\Harness.CodeApps\Assets\codeapps.ico') -From '#7C3AED' -To '#06B6D4' -Glyph 0xE943
New-TileIcon -Path (Join-Path $root 'src\Harness.ModelDriven\Assets\modeldriven.ico') -From '#2563EB' -To '#0EA5E9' -Glyph 0xE80A
