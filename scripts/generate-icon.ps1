# Builds src/WattLens/Assets/wattlens.ico from the SVGs. Requires Windows and Microsoft Edge.
# The .github/workflows/icon.yml workflow runs this whenever an SVG changes.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = (Resolve-Path (Join-Path $PSScriptRoot '..\src\WattLens\Assets')).Path
$assetUrl = 'file:///' + ($assets -replace '\\', '/')
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

$edge = @(
    "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
    "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { throw 'Microsoft Edge was not found' }

$work = Join-Path ([IO.Path]::GetTempPath()) ("wattlens-icon-" + [Guid]::NewGuid())
New-Item -ItemType Directory $work | Out-Null
$sheet = $null
try {
    # Lay every size out on one transparent sheet, then crop them back out.
    $x = 0
    $tags = ''
    $slots = @{}
    foreach ($s in $sizes) {
        $file = if ($s -eq 16) { 'wattlens-16.svg' } else { 'wattlens.svg' }
        $tags += "<img src='$assetUrl/$file' width='$s' height='$s' style='position:absolute;left:${x}px;top:0'>"
        $slots[$s] = $x
        $x += $s + 4
    }
    $html = "$work\sheet.html"
    $sheetPng = "$work\sheet.png"
    "<!doctype html><style>html,body{margin:0;background:transparent}</style>$tags" | Out-File $html -Encoding utf8

    $edgeArgs = '--headless=new', '--disable-gpu', '--force-device-scale-factor=1', '--hide-scrollbars',
        '--no-first-run', '--default-background-color=00000000', '--allow-file-access-from-files',
        "--user-data-dir=`"$work\edge`"", "--screenshot=`"$sheetPng`"", "--window-size=$x,300",
        '--virtual-time-budget=2000', "`"file:///$($html -replace '\\', '/')`""
    $p = Start-Process $edge -ArgumentList $edgeArgs -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(60000)) { $p.Kill(); throw 'Edge timed out' }
    Start-Sleep -Milliseconds 500
    if (-not (Test-Path $sheetPng)) { throw 'Edge produced no screenshot' }

    $sheet = [System.Drawing.Bitmap]::FromFile($sheetPng)
    $images = New-Object System.Collections.ArrayList
    foreach ($s in $sizes) {
        $rect = New-Object System.Drawing.Rectangle $slots[$s], 0, $s, $s
        $bmp = $sheet.Clone($rect, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        # Corners are transparent apart from faint anti-aliasing, and the center is solid.
        if ($bmp.GetPixel(0, 0).A -gt 8) { throw "Size $s has an opaque corner" }
        if ($bmp.GetPixel([int]($s / 2), [int]($s / 2)).A -ne 255) { throw "Size $s has a transparent center" }

        $ms = New-Object System.IO.MemoryStream
        if ($s -eq 256) {
            $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        } else {
            # Classic 32-bit DIB: header, bottom-up BGRA pixels, then a 1-bit AND mask.
            $w = New-Object System.IO.BinaryWriter $ms
            $stride = [int]([math]::Floor(($s + 31) / 32) * 4)
            $w.Write([int]40); $w.Write([int]$s); $w.Write([int]($s * 2))
            $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]0)
            $w.Write([int]($s * $s * 4 + $stride * $s))
            $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
            for ($py = $s - 1; $py -ge 0; $py--) {
                for ($px = 0; $px -lt $s; $px++) {
                    $c = $bmp.GetPixel($px, $py)
                    $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A)
                }
            }
            for ($py = $s - 1; $py -ge 0; $py--) {
                $row = New-Object byte[] $stride
                for ($px = 0; $px -lt $s; $px++) {
                    if ($bmp.GetPixel($px, $py).A -eq 0) {
                        $i = [int][math]::Floor($px / 8)
                        $row[$i] = $row[$i] -bor (0x80 -shr ($px % 8))
                    }
                }
                $w.Write($row)
            }
            $w.Flush()
        }
        [void]$images.Add(@{ Size = $s; Data = $ms.ToArray() })
        $bmp.Dispose()
    }

    $out = New-Object System.IO.MemoryStream
    $o = New-Object System.IO.BinaryWriter $out
    $o.Write([int16]0); $o.Write([int16]1); $o.Write([int16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($i in $images) {
        $dim = if ($i.Size -eq 256) { 0 } else { $i.Size }
        $o.Write([byte]$dim); $o.Write([byte]$dim); $o.Write([byte]0); $o.Write([byte]0)
        $o.Write([int16]1); $o.Write([int16]32); $o.Write([int]$i.Data.Length); $o.Write([int]$offset)
        $offset += $i.Data.Length
    }
    foreach ($i in $images) { $o.Write([byte[]]$i.Data) }
    $o.Flush()
    [IO.File]::WriteAllBytes("$assets\wattlens.ico", $out.ToArray())
    "Wrote wattlens.ico: $($images.Count) sizes, $($out.Length) bytes"
}
finally {
    if ($sheet) { $sheet.Dispose() }
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
