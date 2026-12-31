<#
.SYNOPSIS
    Reglages de performance et de confort pour Windows, tous reversibles.

.DESCRIPTION
    Seulement des reglages de ton compte (pas d'administrateur, aucun service systeme coupe).
    Chaque valeur d'origine est sauvegardee dans %LOCALAPPDATA%\WenexaShell\backup\optimize.json.

      gamemode     Mode jeu active
      gamedvr      Enregistrement en arriere-plan de la Game Bar coupe (gain en jeu)
      menus        Menus plus rapides (delai 100 ms au lieu de 400)
      startup      Pas de delai au lancement des applis au demarrage
      ads          Suggestions, publicites et applis installees en douce coupees
      bingsearch   Recherche Bing retiree du menu Demarrer
      background   Applis du Store en arriere-plan coupees
      power        Plan d'alimentation "Performances elevees" (pas sur batterie)
      temp         Nettoyage des fichiers temporaires de plus de 7 jours

.PARAMETER Apply
    Applique les reglages (tous, ou ceux de -Only).

.PARAMETER Undo
    Remet les valeurs d'origine.

.PARAMETER Only
    Liste de reglages a appliquer, par exemple : -Only gamemode,menus

.EXAMPLE
    .\optimize.ps1            (menu)
    .\optimize.ps1 -Apply
    .\optimize.ps1 -Undo

.NOTES
    Fichier volontairement sans accents : il fonctionne quel que soit l'encodage.
#>
[CmdletBinding()]
param(
    [switch]$Apply,
    [switch]$Undo,
    [string[]]$Only = @()
)

$ErrorActionPreference = 'Stop'
$BackupDir = Join-Path $env:LOCALAPPDATA 'WenexaShell\backup'
$BackupFile = Join-Path $BackupDir 'optimize.json'
New-Item -ItemType Directory -Force $BackupDir | Out-Null

function Say($text, $color = 'Gray') { Write-Host $text -ForegroundColor $color }

$script:backup = @{}
if (Test-Path $BackupFile) {
    (Get-Content $BackupFile -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $script:backup[$_.Name] = $_.Value }
}
function Save-Backup { $script:backup | ConvertTo-Json -Depth 4 | Set-Content $BackupFile -Encoding UTF8 }

function Set-Reg($path, $name, $value, $type = 'DWord') {
    $key = "reg|$path|$name"
    if (-not $script:backup.ContainsKey($key)) {
        $old = $null
        try { $old = (Get-ItemProperty -Path $path -Name $name -ErrorAction Stop).$name } catch { }
        $script:backup[$key] = $old
    }
    if (-not (Test-Path $path)) { New-Item -Path $path -Force | Out-Null }
    Set-ItemProperty -Path $path -Name $name -Value $value -Type $type
}

$Cdm = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager'

$Tweaks = [ordered]@{
    gamemode   = @{ Text = 'Mode jeu active'; Do = { Set-Reg 'HKCU:\Software\Microsoft\GameBar' 'AutoGameModeEnabled' 1; Set-Reg 'HKCU:\Software\Microsoft\GameBar' 'AllowAutoGameMode' 1 } }
    gamedvr    = @{ Text = 'Enregistrement en arriere-plan coupe'; Do = { Set-Reg 'HKCU:\System\GameConfigStore' 'GameDVR_Enabled' 0; Set-Reg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR' 'AppCaptureEnabled' 0 } }
    menus      = @{ Text = 'Menus plus rapides'; Do = { Set-Reg 'HKCU:\Control Panel\Desktop' 'MenuShowDelay' '100' 'String' } }
    startup    = @{ Text = 'Pas de delai au demarrage'; Do = { Set-Reg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize' 'StartupDelayInMSec' 0 } }
    ads        = @{ Text = 'Suggestions et publicites coupees'; Do = {
                    foreach ($n in 'SystemPaneSuggestionsEnabled', 'SilentInstalledAppsEnabled', 'SoftLandingEnabled', 'SubscribedContent-338388Enabled',
                                   'SubscribedContent-338389Enabled', 'SubscribedContent-353694Enabled', 'SubscribedContent-353696Enabled', 'RotatingLockScreenOverlayEnabled') {
                        Set-Reg $Cdm $n 0
                    }
                    Set-Reg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'Start_IrisRecommendations' 0
                } }
    bingsearch = @{ Text = 'Recherche Bing retiree du menu Demarrer'; Do = { Set-Reg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Search' 'BingSearchEnabled' 0 } }
    background = @{ Text = 'Applis du Store en arriere-plan coupees'; Do = { Set-Reg 'HKCU:\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications' 'GlobalUserDisabled' 1 } }
    power      = @{ Text = 'Plan Performances elevees'; Do = {
                    $battery = Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue
                    if ($battery) { Say "    (ignore : PC portable, la batterie fondrait)" DarkGray; return }
                    $active = (powercfg /getactivescheme) -replace '.*:\s*([0-9a-fA-F-]{36}).*', '$1'
                    if (-not $script:backup.ContainsKey('power')) { $script:backup['power'] = $active.Trim() }
                    powercfg /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c 2>$null
                    if ($LASTEXITCODE -ne 0) { Say "    (plan non disponible sur ce PC)" DarkGray }
                } }
    temp       = @{ Text = 'Fichiers temporaires de plus de 7 jours nettoyes'; Do = {
                    $limit = (Get-Date).AddDays(-7)
                    $files = Get-ChildItem $env:TEMP -Recurse -File -Force -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -lt $limit }
                    $size = ($files | Measure-Object Length -Sum).Sum
                    $files | Remove-Item -Force -ErrorAction SilentlyContinue
                    Say ("    {0:N0} Mo liberes" -f ($size / 1MB)) DarkGray
                } }
}

function Invoke-Apply([string[]]$names) {
    foreach ($name in $names) {
        if (-not $Tweaks.Contains($name)) { Say "Reglage inconnu : $name" Yellow; continue }
        try { & $Tweaks[$name].Do; Say ("  [ok] {0}" -f $Tweaks[$name].Text) Green }
        catch { Say ("  [!!] {0} : {1}" -f $Tweaks[$name].Text, $_.Exception.Message) Yellow }
    }
    Save-Backup
    Say "Certains reglages prennent effet apres une deconnexion." DarkGray
}

function Invoke-Undo {
    if ($script:backup.Count -eq 0) { Say "Aucune sauvegarde : rien a remettre."; return }
    foreach ($key in @($script:backup.Keys)) {
        $value = $script:backup[$key]
        try {
            if ($key -eq 'power') { if ($value) { powercfg /setactive $value 2>$null }; continue }
            $parts = $key.Split('|')
            if ($parts[0] -ne 'reg') { continue }
            if ($null -eq $value) { Remove-ItemProperty -Path $parts[1] -Name $parts[2] -ErrorAction SilentlyContinue }
            else { Set-ItemProperty -Path $parts[1] -Name $parts[2] -Value $value }
        } catch { Say "  Impossible de remettre $key" Yellow }
    }
    Remove-Item $BackupFile -Force
    Say "Valeurs d'origine remises." Green
}

if ($Undo) { Invoke-Undo; return }
if ($Apply) { Invoke-Apply ($(if ($Only.Count) { $Only } else { @($Tweaks.Keys) })); return }

Say ""
Say "  Optimisations disponibles (toutes reversibles avec -Undo)" White
$i = 1
$keys = @($Tweaks.Keys)
foreach ($k in $keys) { Say ("  {0}. {1,-11} {2}" -f $i, $k, $Tweaks[$k].Text); $i++ }
Say ""
$answer = Read-Host "Numeros a appliquer (ex. 1,2,3), 'tout', ou Entree pour annuler"
if ([string]::IsNullOrWhiteSpace($answer)) { return }
if ($answer.Trim().ToLower() -in 'tout', 'all', 't') { Invoke-Apply $keys; return }
$chosen = $answer.Split(',') | ForEach-Object { $n = 0; if ([int]::TryParse($_.Trim(), [ref]$n) -and $n -ge 1 -and $n -le $keys.Count) { $keys[$n - 1] } }
Invoke-Apply @($chosen)
