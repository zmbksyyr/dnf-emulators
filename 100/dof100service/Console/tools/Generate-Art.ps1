# 生成控制台的原创壁纸和图标（不使用任何游戏官方素材）。结果提交在 Console\src\Assets，平时不需要重跑。
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File Console\tools\Generate-Art.ps1
# 风格：深紫到洋红的夜空 + 金色光带、光点、细线拱门；图标是紫色玻璃底 + 金边宝石。
[CmdletBinding()]
param([string]$Out='',[int]$Seed=1031)
$ErrorActionPreference='Stop'
if(!$Out){ $Out=Join-Path (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)) 'src\Assets' }
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$rnd=New-Object Random $Seed
function C([int]$a,[int]$r,[int]$g,[int]$b){ [Drawing.Color]::FromArgb($a,$r,$g,$b) }
function P([double]$x,[double]$y){ New-Object Drawing.PointF ([float]$x),([float]$y) }

# 柔和的径向光斑
function Glow($g,[double]$cx,[double]$cy,[double]$radius,[Drawing.Color]$col,[int]$alpha){
    $path=New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddEllipse([float]($cx-$radius),[float]($cy-$radius),[float](2*$radius),[float](2*$radius))
    $br=New-Object Drawing.Drawing2D.PathGradientBrush $path
    $br.CenterColor=[Drawing.Color]::FromArgb($alpha,$col); $br.SurroundColors=@([Drawing.Color]::FromArgb(0,$col))
    $g.FillPath($br,$path); $br.Dispose(); $path.Dispose()
}

# ───────── 壁纸 1920x1080 ─────────
$W=1920;$H=1080
$bmp=New-Object Drawing.Bitmap $W,$H
$g=[Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode='AntiAlias'
$bg=New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.Rectangle 0,0,$W,$H),(C 255 28 14 52),(C 255 70 18 70),35
$g.FillRectangle($bg,0,0,$W,$H)
Glow $g 420 380 620 (C 255 150 60 220) 150
Glow $g 1500 300 560 (C 255 220 60 160) 130
Glow $g 1100 880 700 (C 255 90 40 190) 150
Glow $g 1700 900 420 (C 255 230 70 90) 90
# 星点
for($i=0;$i -lt 260;$i++){
    $x=$rnd.Next(0,$W);$y=$rnd.Next(0,$H);$s=$rnd.NextDouble()*2.4+0.6
    $br=New-Object Drawing.SolidBrush (C ($rnd.Next(70,200)) 255 ($rnd.Next(220,255)) 255); $g.FillEllipse($br,[float]$x,[float]$y,[float]$s,[float]$s); $br.Dispose()
}
# 金色光带：沿一条斜线叠很多层半透明光斑
for($i=0;$i -lt 120;$i++){
    $t=$i/119; $x=-200+$t*2400; $y=820-$t*360
    Glow $g $x $y (70+90*[Math]::Sin([Math]::PI*$t)) (C 255 255 196 90) 26
}
for($i=0;$i -lt 70;$i++){
    $t=$rnd.NextDouble(); $x=-200+$t*2400+$rnd.Next(-60,60); $y=820-$t*360+$rnd.Next(-70,70); $s=$rnd.Next(3,9)
    Glow $g $x $y ($s*3) (C 255 255 214 130) 200
}
# 细线拱门（装饰框）
$gold=New-Object Drawing.Pen (C 120 230 180 96),3
$thin=New-Object Drawing.Pen (C 70 230 180 96),1.5
foreach($ax in @(160,640,1120,1600)){
    $wA=300;$top=150
    $path=New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddLine([float]$ax,[float]($H+10),[float]$ax,[float]($top+$wA/2))
    $path.AddArc([float]$ax,[float]$top,[float]$wA,[float]$wA,180,180)
    $path.AddLine([float]($ax+$wA),[float]($top+$wA/2),[float]($ax+$wA),[float]($H+10))
    $g.DrawPath($gold,$path)
    $inner=New-Object Drawing.Drawing2D.GraphicsPath
    $inner.AddArc([float]($ax+18),[float]($top+18),[float]($wA-36),[float]($wA-36),180,180)
    $g.DrawPath($thin,$inner)
    $g.DrawEllipse($thin,[float]($ax+$wA/2-22),[float]($top-30),44,44)
    $path.Dispose();$inner.Dispose()
}
$gold.Dispose();$thin.Dispose();$g.Dispose()
$jpg=[Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
$ep=New-Object Drawing.Imaging.EncoderParameters 1; $ep.Param[0]=New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality),([long]90)
$bmp.Save((Join-Path $Out 'wallpaper.jpg'),$jpg,$ep); $bmp.Dispose()

# ───────── 图标：紫色玻璃圆角方块 + 金色多面宝石 ─────────
function Icon-Png([int]$s){
    $b=New-Object Drawing.Bitmap $s,$s
    $g=[Drawing.Graphics]::FromImage($b); $g.SmoothingMode='AntiAlias'; $g.Clear([Drawing.Color]::Transparent)
    $m=[float]($s*0.04); $r=[float]($s*0.24); $d=2*$r; $e=[float]($s-$m)
    $p=New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddArc($m,$m,$d,$d,180,90); $p.AddArc($e-$d,$m,$d,$d,270,90); $p.AddArc($e-$d,$e-$d,$d,$d,0,90); $p.AddArc($m,$e-$d,$d,$d,90,90); $p.CloseFigure()
    $bg=New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.Rectangle 0,0,$s,$s),(C 255 132 72 230),(C 255 70 20 120),60
    $g.FillPath($bg,$p)
    $g.SetClip($p)
    $hl=New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.Rectangle 0,0,$s,([int]($s*0.55))),(C 90 255 255 255),(C 0 255 255 255),90
    $g.FillRectangle($hl,0,0,$s,[int]($s*0.5))
    $g.ResetClip()
    $rim=New-Object Drawing.Pen (C 220 240 196 110),([float][Math]::Max(1,$s*0.035)); $g.DrawPath($rim,$p)
    $cx=$s/2; $top=$s*0.24; $mid=$s*0.42; $bot=$s*0.8; $hw=$s*0.27; $tw=$s*0.15
    $crownL=@((P ($cx-$tw) $top),(P $cx $top),(P $cx $mid),(P ($cx-$hw) $mid))
    $crownR=@((P $cx $top),(P ($cx+$tw) $top),(P ($cx+$hw) $mid),(P $cx $mid))
    $pavL=@((P ($cx-$hw) $mid),(P $cx $mid),(P $cx $bot))
    $pavR=@((P $cx $mid),(P ($cx+$hw) $mid),(P $cx $bot))
    foreach($f in @(@($crownL,(C 255 255 236 190)),@($crownR,(C 255 250 214 140)),@($pavL,(C 255 236 178 82)),@($pavR,(C 255 200 134 50)))){
        $br=New-Object Drawing.SolidBrush $f[1]; $g.FillPolygon($br,[Drawing.PointF[]]$f[0]); $br.Dispose()
    }
    $edge=New-Object Drawing.Pen (C 160 120 70 20),([float][Math]::Max(0.6,$s*0.012))
    $g.DrawPolygon($edge,[Drawing.PointF[]]@((P ($cx-$tw) $top),(P ($cx+$tw) $top),(P ($cx+$hw) $mid),(P $cx $bot),(P ($cx-$hw) $mid)))
    $g.DrawLine($edge,(P ($cx-$hw) $mid),(P ($cx+$hw) $mid))
    if($s -ge 48){
        $sp=New-Object Drawing.SolidBrush (C 230 255 255 255)
        $sx=$s*0.76;$sy=$s*0.22;$k=$s*0.07
        $g.FillPolygon($sp,[Drawing.PointF[]]@((P $sx ($sy-$k)),(P ($sx+$k*0.25) ($sy-$k*0.25)),(P ($sx+$k) $sy),(P ($sx+$k*0.25) ($sy+$k*0.25)),(P $sx ($sy+$k)),(P ($sx-$k*0.25) ($sy+$k*0.25)),(P ($sx-$k) $sy),(P ($sx-$k*0.25) ($sy-$k*0.25))))
        $sp.Dispose()
    }
    $g.Dispose()
    $ms=New-Object IO.MemoryStream; $b.Save($ms,[Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); return ,$ms.ToArray()
}
$sizes=@(16,24,32,48,64,128,256)
$images=@(); foreach($s in $sizes){ $images+=,(Icon-Png $s) }
$fs=[IO.File]::Create((Join-Path $Out 'app.ico')); $bw=New-Object IO.BinaryWriter $fs
$bw.Write([uint16]0);$bw.Write([uint16]1);$bw.Write([uint16]$sizes.Count)
$offset=6+16*$sizes.Count
for($i=0;$i -lt $sizes.Count;$i++){
    $s=$sizes[$i]; $v=if($s -ge 256){0}else{$s}
    $bw.Write([byte]$v);$bw.Write([byte]$v);$bw.Write([byte]0);$bw.Write([byte]0);$bw.Write([uint16]1);$bw.Write([uint16]32)
    $bw.Write([uint32]$images[$i].Length);$bw.Write([uint32]$offset); $offset+=$images[$i].Length
}
foreach($img in $images){ $bw.Write($img) }
$bw.Close()
[IO.File]::WriteAllBytes((Join-Path $Out 'app-256.png'),$images[-1])
Write-Host "已生成：$Out"
