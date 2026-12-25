# Draws the Fincubed Vault icon: a folder with a vault dial. Writes every size Windows uses into one .ico file.
param([string]$Out = "$PSScriptRoot\..\src\FileVault\Assets\filevault.ico", [string]$Preview)
Add-Type -AssemblyName System.Drawing
function New-Rounded([single]$x,[single]$y,[single]$w,[single]$h,[single]$r){ $p=New-Object Drawing.Drawing2D.GraphicsPath; $d=$r*2
  $p.AddArc($x,$y,$d,$d,180,90); $p.AddArc($x+$w-$d,$y,$d,$d,270,90); $p.AddArc($x+$w-$d,$y+$h-$d,$d,$d,0,90); $p.AddArc($x,$y+$h-$d,$d,$d,90,90); $p.CloseFigure(); ,$p }
function New-Colour($hex){ [Drawing.ColorTranslator]::FromHtml($hex) }
function New-Picture([int]$size){
  # Drawn on a 256 grid at four times the size, then made smaller, so the edges are smooth.
  $big=New-Object Drawing.Bitmap ($size*4),($size*4); $g=[Drawing.Graphics]::FromImage($big); $g.SmoothingMode='AntiAlias'; $g.ScaleTransform($size/64.0,$size/64.0)
  $back=New-Object Drawing.Drawing2D.LinearGradientBrush ([Drawing.PointF]::new(0,0)),([Drawing.PointF]::new(0,256)),(New-Colour '#2563EB'),(New-Colour '#1E3A8A')
  $g.FillPath($back,(New-Rounded 8 8 240 240 52))
  $white=New-Object Drawing.SolidBrush (New-Colour '#FFFFFF'); $pale=New-Object Drawing.SolidBrush (New-Colour '#BFDBFE'); $navy=New-Colour '#1E3A8A'
  $g.FillPath($pale,(New-Rounded 48 62 84 60 14)); $g.FillPath($white,(New-Rounded 48 82 160 116 16))
  $thick= if($size -le 24){17}else{12}; $pen=New-Object Drawing.Pen $navy,$thick; $pen.StartCap='Round'; $pen.EndCap='Round'
  $r= if($size -le 24){34}else{33}; $g.DrawEllipse($pen,[single](128-$r),[single](140-$r),[single](2*$r),[single](2*$r))
  $dot=New-Object Drawing.SolidBrush $navy
  if($size -gt 24){ foreach($a in 45,135,225,315){ $c=[Math]::Cos($a*[Math]::PI/180);$s=[Math]::Sin($a*[Math]::PI/180); $g.DrawLine($pen,[single](128+$c*8),[single](140+$s*8),[single](128+$c*24),[single](140+$s*24)) } ; $g.FillEllipse($dot,116,128,24,24) } else { $g.FillEllipse($dot,114,126,28,28) }
  $g.Dispose(); $small=New-Object Drawing.Bitmap $size,$size; $g=[Drawing.Graphics]::FromImage($small); $g.InterpolationMode='HighQualityBicubic'; $g.PixelOffsetMode='HighQuality'; $g.DrawImage($big,0,0,$size,$size); $g.Dispose(); $big.Dispose(); $small }
$sizes=16,20,24,32,40,48,64,128,256; $pngs=@(foreach($s in $sizes){ $b=New-Picture $s; $m=New-Object IO.MemoryStream; $b.Save($m,[Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); ,$m.ToArray() })
$m=New-Object IO.MemoryStream; $w=New-Object IO.BinaryWriter $m; $w.Write([uint16]0);$w.Write([uint16]1);$w.Write([uint16]$sizes.Count); $at=6+16*$sizes.Count
for($i=0;$i -lt $sizes.Count;$i++){ $n=[byte]($sizes[$i] % 256); $w.Write($n);$w.Write($n);$w.Write([byte]0);$w.Write([byte]0);$w.Write([uint16]1);$w.Write([uint16]32);$w.Write([uint32]$pngs[$i].Length);$w.Write([uint32]$at);$at+=$pngs[$i].Length }
foreach($p in $pngs){ $w.Write($p) }; [IO.File]::WriteAllBytes([IO.Path]::GetFullPath($Out),$m.ToArray())
if($Preview){ $b=New-Object Drawing.Bitmap 640,300; $g=[Drawing.Graphics]::FromImage($b); $g.Clear((New-Colour '#F5F7FA')); $g.FillRectangle((New-Object Drawing.SolidBrush (New-Colour '#0B1120')),320,0,320,300)
  foreach($o in 0,320){ $x=$o+10; foreach($s in 128,48,32,24,16){ $pic=New-Picture $s; $g.DrawImage($pic,$x,20,$s,$s); $x+=$s+8 } }
  $g.InterpolationMode='NearestNeighbor'; $pic=New-Picture 16; $g.DrawImage($pic,20,165,120,120); $pic=New-Picture 32; $g.DrawImage($pic,160,165,120,120); $g.Dispose(); $b.Save($Preview) }
"wrote $Out"
