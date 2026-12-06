param([switch]$SkipIcons)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$edge = "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

function Rasterize-Svg($svgPath, $outPng, $trimToEdge = $false) {
    if (-not (Test-Path $edge)) { throw "Microsoft Edge not found at $edge" }
    $tmpDir = Join-Path $env:TEMP "agent-cli-hud-build"
    New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null
    $html = Join-Path $tmpDir "wrap.html"
    $raw  = Join-Path $tmpDir "raw.png"
    $profile = Join-Path $tmpDir "edge-profile"
    $url = "file:///" + ((Resolve-Path $svgPath).Path -replace '\\', '/')
    $w = if ($trimToEdge) { 1200 } else { 128 }
    $h = if ($trimToEdge) { 900 } else { 128 }
    $imgStyle = if ($trimToEdge) { "width:800px;height:500px;display:block" } else { "width:128px;height:128px;object-fit:contain" }
    "<html><body style='margin:0;background:transparent;overflow:visible'><img src='$url' style='$imgStyle'></body></html>" | Set-Content $html -Encoding utf8
    $htmlUrl = "file:///$($html -replace '\\','/')"
    $args = "--headless=new","--disable-gpu","--no-first-run","--no-default-browser-check","--disable-extensions","--user-data-dir=`"$profile`"","--hide-scrollbars","--default-background-color=00000000","--window-size=$w,$h","--screenshot=`"$raw`"","`"$htmlUrl`""
    for ($try = 1; $try -le 2; $try++) {
        Remove-Item $raw -Force -ErrorAction SilentlyContinue
        $p = Start-Process $edge -ArgumentList $args -PassThru -WindowStyle Hidden
        if (-not $p.WaitForExit(25000)) { $p.Kill(); throw "Edge timed out rendering $svgPath" }
        for ($i = 0; $i -lt 20 -and -not (Test-Path $raw); $i++) { Start-Sleep -Milliseconds 100 }
        if (Test-Path $raw) { break }
    }
    if (-not (Test-Path $raw)) { throw "Edge failed to produce $raw for $svgPath (try .\build.ps1 -SkipIcons if Assets/*.png already exist)" }

    if (-not $trimToEdge) {
        Copy-Item $raw $outPng -Force
        return
    }
    Add-Type -AssemblyName System.Drawing
    $b = [Drawing.Bitmap]::FromFile($raw)
    $minX = $b.Width; $minY = $b.Height; $maxX = 0; $maxY = 0
    for ($y = 0; $y -lt $b.Height; $y++) {
        for ($x = 0; $x -lt $b.Width; $x++) {
            if ($b.GetPixel($x, $y).A -gt 5) {
                if ($x -lt $minX) { $minX = $x }; if ($y -lt $minY) { $minY = $y }
                if ($x -gt $maxX) { $maxX = $x }; if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }
    $cw = $maxX - $minX + 1; $ch = $maxY - $minY + 1; $side = [Math]::Max($cw, $ch)
    $dst = New-Object Drawing.Bitmap 128, 128
    $g = [Drawing.Graphics]::FromImage($dst)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.SmoothingMode = 'AntiAlias'
    $sc = 128.0 / $side; $dw = $cw * $sc; $dh = $ch * $sc
    $g.DrawImage($b, (New-Object Drawing.RectangleF ((128-$dw)/2), ((128-$dh)/2), $dw, $dh), (New-Object Drawing.RectangleF $minX, $minY, $cw, $ch), 'Pixel')
    $g.Dispose(); $b.Dispose()
    $dst.Save($outPng, [Drawing.Imaging.ImageFormat]::Png); $dst.Dispose()
}

if (-not $SkipIcons) {
    $assets = Join-Path $root "src\Assets"
    New-Item -ItemType Directory -Force -Path $assets | Out-Null
    foreach ($n in 'claude', 'chatgpt', 'antigravity', 'pi') {
        Rasterize-Svg (Join-Path $root "icons\$n.svg") (Join-Path $assets "$n.png") $false
    }
    $iconMap = @{ 'grokbuild' = 'grok'; 'kimicode' = 'kimi'; 'ohmypi' = 'omp' }
    foreach ($kv in $iconMap.GetEnumerator()) {
        $svg = Join-Path $root "icons\$($kv.Key).svg"
        if (Test-Path $svg) { Rasterize-Svg $svg (Join-Path $assets "$($kv.Value).png") $false }
    }
    $copSvg = Join-Path $root "icons\copilot.svg"
    if (Test-Path $copSvg) { Rasterize-Svg $copSvg (Join-Path $assets "copilot.png") $false }
    $appPng = Join-Path $assets "app.png"
    Rasterize-Svg (Join-Path $root "icons\app.svg") $appPng $true

    Add-Type -AssemblyName System.Drawing
    $src = [Drawing.Bitmap]::FromFile($appPng)
    $pngs = @()
    foreach ($s in 16, 32, 48, 64, 128, 256) {
        $b = New-Object Drawing.Bitmap $s, $s
        $g = [Drawing.Graphics]::FromImage($b)
        $g.InterpolationMode = 'HighQualityBicubic'; $g.SmoothingMode = 'AntiAlias'
        $g.DrawImage($src, 0, 0, $s, $s); $g.Dispose()
        $ms = New-Object IO.MemoryStream
        $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
        $pngs += ,@($s, $ms.ToArray()); $ms.Dispose()
    }
    $src.Dispose()
    $fs = [IO.File]::Create((Join-Path $assets "app.ico"))
    $bw = New-Object IO.BinaryWriter $fs
    $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$pngs.Count)
    $off = 6 + 16 * $pngs.Count
    foreach ($p in $pngs) {
        $bw.Write([byte]($p[0] -band 0xFF)); $bw.Write([byte]($p[0] -band 0xFF)); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$p[1].Length); $bw.Write([uint32]$off)
        $off += $p[1].Length
    }
    foreach ($p in $pngs) { $bw.Write($p[1]) }
    $bw.Dispose(); $fs.Dispose()
}

Stop-Process -Name Agent-CLI-Hud -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500
dotnet publish (Join-Path $root "src\Agent-CLI-Hud.csproj") -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o (Join-Path $root "dist") -v q --nologo
Get-Item (Join-Path $root "dist\Agent-CLI-Hud.exe") | Select-Object Name, Length, LastWriteTime
