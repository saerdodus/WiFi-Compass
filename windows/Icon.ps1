# Render a PNG at each shell icon size, then write their offsets into the ICO directory.
Add-Type -AssemblyName System.Drawing
$images=@()
foreach($size in 16,24,32,48,64,128,256){
 $im=[Drawing.Bitmap]::new($size,$size);$g=[Drawing.Graphics]::FromImage($im);$g.SmoothingMode='AntiAlias';$g.ScaleTransform($size/128.0,$size/128.0)
 $path=[Drawing.Drawing2D.GraphicsPath]::new();$path.AddArc(2,2,54,54,180,90);$path.AddArc(72,2,54,54,270,90);$path.AddArc(72,72,54,54,0,90);$path.AddArc(2,72,54,54,90,90);$path.CloseFigure()
 $bg=[Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(0,0,128,128),[Drawing.ColorTranslator]::FromHtml('#326BF0'),[Drawing.ColorTranslator]::FromHtml('#1341BB'),45.0);$g.FillPath($bg,$path)
 $p=[Drawing.Pen]::new([Drawing.Color]::White,10);$p.StartCap='Round';$p.EndCap='Round';$g.DrawArc($p,7,29,114,114,226,88);$g.DrawArc($p,27,49,74,74,226,88);$g.FillEllipse([Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#70F3D1')),52,72,24,24)
 $m=[IO.MemoryStream]::new();$im.Save($m,[Drawing.Imaging.ImageFormat]::Png);$images+=,@($size,$m.ToArray());$m.Dispose();$g.Dispose();$im.Dispose();$p.Dispose();$path.Dispose();$bg.Dispose()
}
$w=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'app.ico')));$w.Write([uint16]0);$w.Write([uint16]1);$w.Write([uint16]$images.Count);$offset=6+16*$images.Count
foreach($im in $images){$w.Write([byte]($im[0]%256));$w.Write([byte]($im[0]%256));$w.Write([uint16]0);$w.Write([uint16]1);$w.Write([uint16]32);$w.Write([int]$im[1].Length);$w.Write([int]$offset);$offset+=$im[1].Length}
foreach($im in $images){$w.Write([byte[]]$im[1])};$w.Close()
