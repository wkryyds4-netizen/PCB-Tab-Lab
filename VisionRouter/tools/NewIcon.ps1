$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing.Common
$bitmap = [System.Drawing.Bitmap]::new(64,64)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$graphics.Clear([System.Drawing.ColorTranslator]::FromHtml('#10283E'))
$p = [System.Drawing.Pen]::new([System.Drawing.ColorTranslator]::FromHtml('#48E1BD'),5)
foreach($x in 10,54){
  foreach($y in 10,54){
    $graphics.DrawLine($p,[int]$x,[int]$y,[int]($x + [Math]::Sign(32-$x)*13),[int]$y)
    $graphics.DrawLine($p,[int]$x,[int]$y,[int]$x,[int]($y + [Math]::Sign(32-$y)*13))
  }
}
$graphics.DrawEllipse($p,23,23,18,18)
$graphics.DrawLine($p,32,17,32,47)
$graphics.DrawLine($p,17,32,47,32)
$out = Join-Path $PSScriptRoot '../src/Router.Desktop/router.ico'
$stream=[System.IO.File]::Create($out)
$icon=[System.Drawing.Icon]::FromHandle($bitmap.GetHicon())
$icon.Save($stream)
$stream.Dispose()
$icon.Dispose()
$graphics.Dispose()
$bitmap.Dispose()
$p.Dispose()
