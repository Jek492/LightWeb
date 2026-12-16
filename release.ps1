# Crea l'installer di LightWeb e, con -Pubblica, invia l'aggiornamento a chi lo ha già installato.
#
#   .\release.ps1 1.0.0              -> crea Releases\LightWeb-win-Setup.exe (prova in locale)
#   .\release.ps1 1.0.1 -Pubblica    -> crea e pubblica su GitHub: gli utenti la ricevono da soli
#
# Per -Pubblica serve l'accesso a GitHub: 'gh auth login' (GitHub CLI) oppure la variabile GITHUB_TOKEN.
# La versione deve sempre crescere (1.0.0 -> 1.0.1 -> 1.1.0 ...).

param(
    [Parameter(Mandatory)][string]$Versione,
    [switch]$Pubblica
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Invoke-Step($label, [scriptblock]$cmd) {
    Write-Host "`n== $label" -ForegroundColor Cyan
    & $cmd
    if ($LASTEXITCODE -ne 0) { throw "Fallito: $label (codice $LASTEXITCODE)" }
}

$repo = (Select-String -Path Updater.cs -Pattern 'RepoUrl = "(.+?)"').Matches[0].Groups[1].Value
if ($repo -match 'TUO-UTENTE') { throw "Imposta prima l'indirizzo del repository in Updater.cs (RepoUrl)." }
if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) { throw "Manca vpk. Installalo con: dotnet tool install -g vpk" }
if (-not $env:GITHUB_TOKEN) {
    # Usa l'accesso di GitHub CLI (gh auth login), se c'è.
    $gh = Get-Command gh -ErrorAction SilentlyContinue
    $ghPath = if ($gh) { $gh.Source } else { "$env:ProgramFiles\GitHub CLI\gh.exe" }
    if (Test-Path $ghPath) { $env:GITHUB_TOKEN = (& $ghPath auth token 2>$null) }
}
if ($Pubblica -and -not $env:GITHUB_TOKEN) { throw "Per pubblicare esegui 'gh auth login' oppure imposta GITHUB_TOKEN (vedi README)." }

if (Test-Path publish) { Remove-Item publish -Recurse -Force }
# Si riparte da zero: la versione precedente viene riscaricata da GitHub qui sotto.
if (Test-Path Releases) { Remove-Item Releases -Recurse -Force }

Invoke-Step "Compilazione $Versione" {
    # ReadyToRun: codice già compilato, l'avvio è ~50 ms più rapido (misurato con StartupTrace)
    dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:PublishReadyToRun=true `
        -p:DebugType=none -p:Version=$Versione -o publish
}

# Scarica l'ultima versione pubblicata: serve a creare un aggiornamento "delta" (piccolo).
Write-Host "`n== Versione precedente da GitHub" -ForegroundColor Cyan
$dl = @('download', 'github', '--repoUrl', $repo, '-o', 'Releases')
if ($env:GITHUB_TOKEN) { $dl += @('--token', $env:GITHUB_TOKEN) }
vpk @dl
if ($LASTEXITCODE -ne 0) { Write-Host "Nessuna versione precedente (normale alla prima release)." -ForegroundColor Yellow }

Invoke-Step "Creazione installer" {
    # packId "LightWeb.App": il programma va in %LOCALAPPDATA%\LightWeb.App, separato dai dati
    # dell'utente in %LOCALAPPDATA%\LightWeb (così la disinstallazione non cancella cronologia e password).
    # --framework: se mancano, l'installer scarica .NET 8 Desktop Runtime e WebView2.
    vpk pack --packId LightWeb.App --packVersion $Versione --packDir publish --mainExe LightWeb.exe `
        --packTitle LightWeb --packAuthors LightWeb --icon Assets\LightWeb.ico `
        --framework net8.0-x64-desktop,webview2 --runtime win-x64 -o Releases
}

if ($Pubblica) {
    Invoke-Step "Pubblicazione su GitHub" {
        vpk upload github --repoUrl $repo --token $env:GITHUB_TOKEN -o Releases `
            --publish --releaseName "LightWeb $Versione" --tag "v$Versione"
    }
    Write-Host "`nPubblicata. Chi ha LightWeb la riceverà al prossimo avvio (o entro 6 ore)." -ForegroundColor Green
    Write-Host "Link per i nuovi utenti: $repo/releases/latest/download/LightWeb.App-win-Setup.exe" -ForegroundColor Green
}
else {
    Write-Host "`nPronto: $PSScriptRoot\Releases\LightWeb.App-win-Setup.exe" -ForegroundColor Green
}
