<#
.SYNOPSIS
    Compile WenexaShell en un seul fichier .exe (aucun .NET a installer pour l'utilisateur).

.DESCRIPTION
    Produit dist\WenexaShell-win-x64.zip et son empreinte SHA-256.
    Necessite le SDK .NET 10 : https://dotnet.microsoft.com/download

.PARAMETER Output
    Dossier de sortie (par defaut : dist a la racine du depot).

.EXAMPLE
    .\scripts\build.ps1

.NOTES
    Fichier volontairement sans accents : il fonctionne quel que soit l'encodage.
#>
[CmdletBinding()]
param(
    [string]$Output = ""
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Output) { $Output = Join-Path $root 'dist' }
$project = Join-Path $root 'src\WenexaShell\WenexaShell.csproj'

# On cherche un dotnet qui possede un SDK 10 (pas seulement le runtime)
$candidates = @()
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($cmd) { $candidates += $cmd.Source }
$candidates += (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe')
$candidates += (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe')
$dotnet = $null
foreach ($c in $candidates) {
    if (-not (Test-Path $c)) { continue }
    $sdks = & $c --list-sdks 2>$null
    if ($sdks -match '^10\.') { $dotnet = $c; break }
}
if (-not $dotnet) { throw "SDK .NET 10 introuvable. Installe-le : https://dotnet.microsoft.com/download" }

# Dossier de travail court : evite la limite de 260 caracteres de Windows
$work = Join-Path $env:TEMP 'wenexa-build'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
$publish = Join-Path $work 'publish'

Write-Host "Compilation de WenexaShell..." -ForegroundColor Cyan
& $dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    --artifacts-path (Join-Path $work 'artifacts') -o $publish
if ($LASTEXITCODE -ne 0) { throw "La compilation a echoue." }

New-Item -ItemType Directory -Force $Output | Out-Null
$zip = Join-Path $Output 'WenexaShell-win-x64.zip'
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$zip.sha256" -Value "$hash  WenexaShell-win-x64.zip" -Encoding ascii

$size = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "Termine : $zip ($size Mo)" -ForegroundColor Green
Write-Host "SHA-256 : $hash"
