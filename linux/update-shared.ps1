# Copia nella versione Linux le parti in comune con quella Windows (pagina Nuova scheda e script delle pagine),
# prendendole dal codice C#: così si modificano in un posto solo.
#   .\linux\update-shared.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $PSScriptRoot 'lightweb\data'
New-Item -ItemType Directory -Force $out | Out-Null

function Get-RawString([string]$file, [string]$name) {
    $src = [IO.File]::ReadAllText((Join-Path $root $file))
    $m = [regex]::Match($src, "const string $name = `"`"`"\r?\n([\s\S]*?)\r?\n(\s*)`"`"`";")
    if (-not $m.Success) { throw "Non trovo $name in $file" }
    $indent = $m.Groups[2].Value.Length
    ($m.Groups[1].Value -split "\r?\n" | ForEach-Object { if ($_.Length -ge $indent) { $_.Substring($indent) } else { $_.TrimStart() } }) -join "`n"
}

$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText((Join-Path $out 'newtab.html'), (Get-RawString 'Pages.cs' 'Html'), $utf8)
[IO.File]::WriteAllText((Join-Path $out 'cookie-reject.js'), (Get-RawString 'AdBlock\CookieReject.cs' 'Template'), $utf8)
[IO.File]::WriteAllText((Join-Path $out 'youtube.js'), (Get-RawString 'AdBlock\FilterEngine.cs' 'YouTubeScript'), $utf8)
[IO.File]::WriteAllText((Join-Path $out 'scriptlets.js'), (Get-RawString 'AdBlock\FilterEngine.cs' 'ScriptletTemplate'), $utf8)
[IO.File]::WriteAllText((Join-Path $out 'night.js'), (Get-RawString 'Pages.cs' 'Script'), $utf8)
# Icona: dal .ico di Windows due PNG per Linux (256 e 48 px)
Add-Type -AssemblyName PresentationCore
$dec = New-Object System.Windows.Media.Imaging.IconBitmapDecoder((New-Object Uri (Join-Path $root 'Assets\LightWeb.ico')),
    [System.Windows.Media.Imaging.BitmapCreateOptions]::None, [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
$big = $dec.Frames | Sort-Object PixelWidth -Descending | Select-Object -First 1
foreach ($size in 256, 48) {
    $frame = $big
    if ($big.PixelWidth -ne $size) {
        $k = $size / $big.PixelWidth
        $frame = New-Object System.Windows.Media.Imaging.TransformedBitmap($big, (New-Object System.Windows.Media.ScaleTransform($k, $k)))
    }
    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($frame))
    $name = if ($size -eq 256) { 'lightweb.png' } else { 'lightweb-48.png' }
    $fs = [IO.File]::Create((Join-Path $out $name)); $enc.Save($fs); $fs.Close()
}
Write-Host "Aggiornati i file condivisi in $out" -ForegroundColor Green
