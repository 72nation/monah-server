param([string]$OutDir)
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function New-Frame([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'; $g.Clear([System.Drawing.Color]::Transparent)
  $r = [Math]::Max(2, [int]($s * 0.24)); $d = $r * 2; $w = $s - 1
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($w - $d, 0, $d, $d, 270, 90)
  $path.AddArc($w - $d, $w - $d, $d, $d, 0, 90); $path.AddArc(0, $w - $d, $d, $d, 90, 90); $path.CloseFigure()
  $rect = New-Object System.Drawing.Rectangle 0, 0, $s, $s
  $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 79, 70, 229)), ([System.Drawing.Color]::FromArgb(255, 192, 38, 211)), 45.0
  $blend = New-Object System.Drawing.Drawing2D.ColorBlend 3
  $blend.Colors = @([System.Drawing.Color]::FromArgb(255, 67, 56, 202), [System.Drawing.Color]::FromArgb(255, 124, 58, 237), [System.Drawing.Color]::FromArgb(255, 219, 39, 119))
  $blend.Positions = @(0.0, 0.55, 1.0); $brush.InterpolationColors = $blend
  $g.FillPath($brush, $path)
  # "M" drawn as a thick polyline so it stays crisp at 16 px
  $pw = [Math]::Max(1.6, $s * 0.12)
  $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $pw
  $pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
  $m = $s * 0.26; $top = $s * 0.30; $bot = $s * 0.72
  $pts = @(
    (New-Object System.Drawing.PointF $m, $bot), (New-Object System.Drawing.PointF $m, $top),
    (New-Object System.Drawing.PointF ($s / 2), ($s * 0.56)),
    (New-Object System.Drawing.PointF ($s - $m), $top), (New-Object System.Drawing.PointF ($s - $m), $bot))
  $g.DrawLines($pen, $pts)
  if ($s -ge 32) {
    $dot = $s * 0.11
    $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 103, 232, 249))), ($s * 0.74), ($s * 0.12), $dot, $dot)
  }
  $g.Dispose(); return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $b = New-Frame $s; $ms = New-Object IO.MemoryStream; $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); if ($s -eq 48) { $b.Save("$OutDir\monah-48.png") }; if ($s -eq 256) { $b.Save("$OutDir\monah-256.png") }; $b.Dispose(); , $ms.ToArray() }

$fs = [IO.File]::Create("$OutDir\monah.ico"); $bw = New-Object IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $s = $sizes[$i]; $len = $pngs[$i].Length
  $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
  $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([UInt16]1); $bw.Write([UInt16]32)
  $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset); $offset += $len
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Close()
Get-ChildItem $OutDir | Select Name, Length
