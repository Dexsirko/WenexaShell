<#
.SYNOPSIS
    Installe WenexaShell petit a petit : theme, puis barre et lanceur, puis tuiles, puis optimisations.

.DESCRIPTION
    Chaque niveau inclut les precedents. Rien n'est fait en administrateur.
      1 - Theme      : mode sombre, transparence Windows, dossier de fonds d'ecran, theme du Terminal
      2 - Shell      : barre, cadre, lanceur (touche Windows), tableau de bord, demarrage auto
      3 - Tuiles     : gestion des fenetres en tuiles, 10 bureaux, barre des taches masquee
      4 - Optimiser  : reglages de performance reversibles (voir optimize.ps1)
    Sans -Level, le script demande ce que tu veux.
    Tout ce qui est modifie est sauvegarde dans %LOCALAPPDATA%\WenexaShell\backup.

.PARAMETER Level
    Niveau a installer (1 a 4).

.PARAMETER Zip
    Utiliser un WenexaShell-win-x64.zip local au lieu de telecharger la derniere version.

.PARAMETER NoStartup
    Ne pas lancer WenexaShell au demarrage de Windows.

.PARAMETER NoLaunch
    Ne pas lancer WenexaShell a la fin.

.EXAMPLE
    .\install.ps1
    .\install.ps1 -Level 3
    powershell -ExecutionPolicy Bypass -File .\install.ps1 -Level 2

.NOTES
    Fichier volontairement sans accents : il fonctionne quel que soit l'encodage.
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 4)][int]$Level = 0,
    [string]$Zip = "",
    [switch]$NoStartup,
    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'
$Repo = 'Dexsirko/WenexaShell'
$InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\WenexaShell'
$DataDir = Join-Path $env:LOCALAPPDATA 'WenexaShell'
$BackupDir = Join-Path $DataDir 'backup'
$ConfigDir = Join-Path $env:APPDATA 'WenexaShell'
$ConfigFile = Join-Path $ConfigDir 'shell.json'
$Exe = Join-Path $InstallDir 'WenexaShell.exe'
$StartupLnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'WenexaShell.lnk'

# Script voisin (optimize.ps1, uninstall.ps1) : a cote de ce script, ou telecharge depuis GitHub
# quand ce script a ete lance en une ligne (irm ... | iex), sans dossier.
function Get-Sibling([string]$name) {
    if ($PSScriptRoot) {
        $local = Join-Path $PSScriptRoot $name
        if (Test-Path $local) { return $local }
    }
    $dest = Join-Path $env:LOCALAPPDATA "WenexaShell\scripts\$name"
    New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
    Invoke-WebRequest "https://raw.githubusercontent.com/Dexsirko/WenexaShell/main/scripts/$name" -OutFile $dest -UseBasicParsing
    return $dest
}

function Say($text, $color = 'Gray') { Write-Host $text -ForegroundColor $color }
function Step($text) { Write-Host ""; Write-Host "==> $text" -ForegroundColor Cyan }

function Read-YesNo($question, $default = $true) {
    $hint = if ($default) { '[O/n]' } else { '[o/N]' }
    $a = Read-Host "$question $hint"
    if ([string]::IsNullOrWhiteSpace($a)) { return $default }
    return $a.Trim().ToLower().StartsWith('o') -or $a.Trim().ToLower().StartsWith('y')
}

# ---------------------------------------------------------------- verifications

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Say "Lance ce script dans un PowerShell normal (pas en administrateur)." Red
    Say "WenexaShell s'installe uniquement pour ton compte." Red
    exit 1
}
if ([Environment]::OSVersion.Version.Build -lt 19041) {
    Say "Windows 10 2004 ou plus recent est necessaire (Windows 11 conseille)." Red
    exit 1
}

New-Item -ItemType Directory -Force $DataDir, $BackupDir, $ConfigDir | Out-Null

if ($Level -eq 0) {
    Say ""
    Say "  WenexaShell - installation progressive" White
    Say "  -------------------------------------"
    Say "  1  Theme      : mode sombre, transparence, theme du Terminal"
    Say "  2  Shell      : + barre, cadre, lanceur, tableau de bord"
    Say "  3  Tuiles     : + fenetres en tuiles, 10 bureaux, barre des taches masquee"
    Say "  4  Optimiser  : + reglages de performance (reversibles)"
    Say ""
    do { $answer = Read-Host "Jusqu'a quel niveau ? (1-4, conseille : 3)" } until ($answer -match '^[1-4]$')
    $Level = [int]$answer
}

# ---------------------------------------------------------------- outils

function Save-RegBackup($path, $name) {
    $file = Join-Path $BackupDir 'registry.json'
    $data = @{}
    if (Test-Path $file) {
        (Get-Content $file -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $data[$_.Name] = $_.Value }
    }
    $key = "$path|$name"
    if ($data.ContainsKey($key)) { return }
    $value = $null
    try { $value = (Get-ItemProperty -Path $path -Name $name -ErrorAction Stop).$name } catch { }
    $data[$key] = $value
    $data | ConvertTo-Json | Set-Content $file -Encoding UTF8
}

function Set-Reg($path, $name, $value, $type = 'DWord') {
    Save-RegBackup $path $name
    if (-not (Test-Path $path)) { New-Item -Path $path -Force | Out-Null }
    Set-ItemProperty -Path $path -Name $name -Value $value -Type $type
}

function Set-ShellConfig([hashtable]$values) {
    # Ecrit seulement les cles demandees ; le reste garde les valeurs par defaut de WenexaShell.
    $cfg = New-Object PSObject
    if (Test-Path $ConfigFile) {
        try { $cfg = Get-Content $ConfigFile -Raw | ConvertFrom-Json } catch { Say "shell.json illisible, il sera recree." Yellow }
        Copy-Item $ConfigFile (Join-Path $BackupDir 'shell.json.bak') -Force
    }
    foreach ($k in $values.Keys) {
        $parts = $k.Split('.')
        if ($parts.Count -eq 1) {
            $cfg | Add-Member -NotePropertyName $parts[0] -NotePropertyValue $values[$k] -Force
        } else {
            $section = $cfg.($parts[0])
            if ($null -eq $section) {
                $section = New-Object PSObject
                $cfg | Add-Member -NotePropertyName $parts[0] -NotePropertyValue $section -Force
            }
            $section | Add-Member -NotePropertyName $parts[1] -NotePropertyValue $values[$k] -Force
        }
    }
    $json = $cfg | ConvertTo-Json -Depth 8
    [IO.File]::WriteAllText($ConfigFile, $json, (New-Object Text.UTF8Encoding($false)))
}

function Stop-OtherShells {
    $others = Get-Process -Name 'MotionWM', 'caelestia-win', 'glazewm', 'komorebi', 'zebar' -ErrorAction SilentlyContinue
    if (-not $others) { return }
    Say "Autres gestionnaires de fenetres en cours : $(($others | Select-Object -ExpandProperty Name -Unique) -join ', ')" Yellow
    Say "Ils entrent en conflit avec WenexaShell." Yellow
    if (Read-YesNo "Les arreter maintenant ?") {
        $cae = Join-Path $env:LOCALAPPDATA 'Programs\caelestia-win\caelestia-win.exe'
        if (Test-Path $cae) { & $cae --exit 2>$null; Start-Sleep 1 }
        Get-Process -Name 'MotionWM', 'caelestia-win', 'glazewm', 'komorebi', 'zebar' -ErrorAction SilentlyContinue | Stop-Process -Force
        Say "Arretes. Pense a retirer leur lancement automatique s'ils en ont un." Yellow
    }
}

# ---------------------------------------------------------------- niveau 1 : theme

function Install-Theme {
    Step "Niveau 1 : theme"
    $p = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
    Set-Reg $p 'AppsUseLightTheme' 0
    Set-Reg $p 'SystemUsesLightTheme' 0
    Set-Reg $p 'EnableTransparency' 1
    Say "Mode sombre et transparence actives."

    $walls = Join-Path ([Environment]::GetFolderPath('MyPictures')) 'Wallpapers'
    New-Item -ItemType Directory -Force $walls | Out-Null
    Say "Dossier des fonds d'ecran : $walls (mets-y tes images, puis >wallpaper dans le lanceur)."

    $wt = Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json'
    if (Test-Path $wt) {
        try {
            $bak = Join-Path $BackupDir 'terminal-settings.json'
            if (-not (Test-Path $bak)) { Copy-Item $wt $bak }
            $s = Get-Content $wt -Raw | ConvertFrom-Json
            $scheme = [ordered]@{
                name = 'Wenexa'; background = '#16131f'; foreground = '#e6e0f0'; cursorColor = '#ceb8f8'; selectionBackground = '#3b3352'
                black = '#2a2438'; red = '#f38ba8'; green = '#a6e3a1'; yellow = '#f9e2af'; blue = '#89b4fa'; purple = '#ceb8f8'; cyan = '#94e2d5'; white = '#cdc6dc'
                brightBlack = '#5c5470'; brightRed = '#f5a3ba'; brightGreen = '#b9eab5'; brightYellow = '#fbe9c2'; brightBlue = '#a3c4fb'; brightPurple = '#dccbfa'; brightCyan = '#abe9de'; brightWhite = '#f2eefa'
            }
            $list = @($s.schemes | Where-Object { $_.name -ne 'Wenexa' }) + (New-Object PSObject -Property $scheme)
            $s | Add-Member -NotePropertyName schemes -NotePropertyValue $list -Force
            if ($null -eq $s.profiles.defaults) { $s.profiles | Add-Member -NotePropertyName defaults -NotePropertyValue (New-Object PSObject) -Force }
            $d = $s.profiles.defaults
            foreach ($kv in @{ colorScheme = 'Wenexa'; opacity = 85; useAcrylic = $true; padding = '14'; cursorShape = 'bar' }.GetEnumerator()) {
                $d | Add-Member -NotePropertyName $kv.Key -NotePropertyValue $kv.Value -Force
            }
            $s | Add-Member -NotePropertyName theme -NotePropertyValue 'dark' -Force
            [IO.File]::WriteAllText($wt, ($s | ConvertTo-Json -Depth 32), (New-Object Text.UTF8Encoding($false)))
            Say "Theme Wenexa applique au Terminal Windows (sauvegarde faite)."
        } catch { Say "Terminal Windows non modifie : $($_.Exception.Message)" Yellow }
    }
}

# ---------------------------------------------------------------- niveau 2 : shell

function Get-Package {
    if ($Zip) {
        if (-not (Test-Path $Zip)) { throw "Fichier introuvable : $Zip" }
        return (Resolve-Path $Zip).Path
    }
    Say "Recherche de la derniere version sur GitHub..."
    $rel = Invoke-RestMethod "https://api.github.com/repos/$Repo/releases/latest" -Headers @{ 'User-Agent' = 'WenexaShell-installer' }
    $asset = $rel.assets | Where-Object { $_.name -eq 'WenexaShell-win-x64.zip' } | Select-Object -First 1
    $sum = $rel.assets | Where-Object { $_.name -eq 'WenexaShell-win-x64.zip.sha256' } | Select-Object -First 1
    if (-not $asset) { throw "Aucun paquet WenexaShell-win-x64.zip dans la version $($rel.tag_name)." }
    $tmp = Join-Path $env:TEMP 'WenexaShell-win-x64.zip'
    Say "Telechargement de la version $($rel.tag_name) ($([math]::Round($asset.size / 1MB)) Mo)..."
    $old = $ProgressPreference; $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest $asset.browser_download_url -OutFile $tmp -UseBasicParsing
    $ProgressPreference = $old
    if ($sum) {
        # GitHub envoie ce fichier en binaire : on l'enregistre puis on le lit comme du texte
        $sumFile = "$tmp.sha256"
        Invoke-WebRequest $sum.browser_download_url -OutFile $sumFile -UseBasicParsing
        $expected = ((Get-Content $sumFile -Raw).Trim() -split '\s+')[0].ToLower()
        Remove-Item $sumFile -Force
        $actual = (Get-FileHash $tmp -Algorithm SHA256).Hash.ToLower()
        if ($expected -ne $actual) { Remove-Item $tmp -Force; throw "Empreinte SHA-256 differente : fichier abime ou modifie. Installation annulee." }
        Say "Empreinte SHA-256 verifiee."
    }
    return $tmp
}

function Install-Shell([bool]$tiling) {
    Step "Niveau 2 : shell (barre, cadre, lanceur, tableau de bord)"
    Stop-OtherShells

    if (Test-Path $Exe) {
        & $Exe msg shell.quit 2>$null
        Start-Sleep 2
        Get-Process WenexaShell -ErrorAction SilentlyContinue | Stop-Process -Force
    }
    $pkg = Get-Package
    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    New-Item -ItemType Directory -Force $InstallDir | Out-Null
    Expand-Archive -Path $pkg -DestinationPath $InstallDir -Force
    if (-not (Test-Path $Exe)) { throw "WenexaShell.exe introuvable apres extraction." }
    Say "Installe dans $InstallDir"

    if ($tiling) {
        Step "Niveau 3 : fenetres en tuiles"
        Set-ShellConfig @{ 'windowManager.enabled' = $true; 'taskbar' = 'hide' }
        Say "Tuiles activees, barre des taches masquee (elle revient si tu vas en bas de l'ecran)."
    } else {
        Set-ShellConfig @{ 'windowManager.enabled' = $false; 'taskbar' = 'keep' }
        Say "Tuiles desactivees pour l'instant (relance avec -Level 3 pour les activer)."
    }

    if (-not $NoStartup) {
        $sh = New-Object -ComObject WScript.Shell
        $l = $sh.CreateShortcut($StartupLnk)
        $l.TargetPath = $Exe
        $l.WorkingDirectory = $InstallDir
        $l.Description = 'WenexaShell'
        $l.Save()
        Say "Lancement automatique au demarrage de Windows active."
    }
}

# ---------------------------------------------------------------- deroulement

Install-Theme
if ($Level -ge 2) { Install-Shell -tiling ($Level -ge 3) }
if ($Level -ge 4) {
    Step "Niveau 4 : optimisations"
    & (Get-Sibling 'optimize.ps1') -Apply
}

Set-Content -Path (Join-Path $DataDir 'installed-level.txt') -Value $Level -Encoding ascii
# garde de quoi desinstaller, meme si ce script a ete lance en une ligne
try { [void](Get-Sibling 'uninstall.ps1'); [void](Get-Sibling 'optimize.ps1') } catch { }

if ($Level -ge 2 -and -not $NoLaunch) {
    Start-Process $Exe
    Step "WenexaShell est lance"
    Say "  Touche Windows      : lanceur (applis, calcul, > actions)"
    Say "  Win + N             : tableau de bord"
    Say "  Win + Echap         : menu d'alimentation"
    if ($Level -ge 3) {
        Say "  Win + 1..9          : changer de bureau"
        Say "  Win + fleches       : changer de fenetre   (Win + Maj + fleches : deplacer)"
        Say "  Win + Q / C / V / F : terminal / fermer / flottante / plein ecran (style Hyprland)"
        Say "  Win + M / D / (2)    : musique / Discord / terminal deroulant (bureaux speciaux)"
        Say "  Win + Alt + S       : parametres (raccourcis, theme, favoris, integrations)"
    }
    Say "  Configuration       : $ConfigFile (rechargee automatiquement)"
    Say "  Probleme ?          : `"$Exe`" --recover  rend toutes les fenetres"
}
Write-Host ""
Say "Termine ! Pour tout enlever : .\uninstall.ps1" Green
