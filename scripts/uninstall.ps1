<#
.SYNOPSIS
    Desinstalle WenexaShell et remet Windows comme avant.

.DESCRIPTION
    Arrete le shell (toutes les fenetres sont rendues, la barre des taches revient),
    retire le lancement automatique et le programme, puis remet le theme, le Terminal
    et les optimisations a partir des sauvegardes faites par install.ps1.

.PARAMETER KeepSettings
    Garder la configuration (shell.json) et ne pas toucher au theme ni aux optimisations.

.PARAMETER Force
    Ne rien demander.

.EXAMPLE
    .\uninstall.ps1
    .\uninstall.ps1 -KeepSettings

.NOTES
    Fichier volontairement sans accents : il fonctionne quel que soit l'encodage.
#>
[CmdletBinding()]
param(
    [switch]$KeepSettings,
    [switch]$Force
)

$ErrorActionPreference = 'Continue'
$InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\WenexaShell'
$DataDir = Join-Path $env:LOCALAPPDATA 'WenexaShell'
$BackupDir = Join-Path $DataDir 'backup'
$ConfigDir = Join-Path $env:APPDATA 'WenexaShell'
$Exe = Join-Path $InstallDir 'WenexaShell.exe'
$StartupLnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'WenexaShell.lnk'

function Say($text, $color = 'Gray') { Write-Host $text -ForegroundColor $color }

if (-not $Force) {
    $a = Read-Host "Desinstaller WenexaShell et remettre Windows comme avant ? [O/n]"
    if ($a -and -not ($a.Trim().ToLower().StartsWith('o') -or $a.Trim().ToLower().StartsWith('y'))) { Say "Annule."; return }
}

Say "Arret de WenexaShell..." Cyan
if (Test-Path $Exe) {
    & $Exe msg shell.quit 2>$null
    Start-Sleep 3
    if (Get-Process WenexaShell -ErrorAction SilentlyContinue) {
        Get-Process WenexaShell | Stop-Process -Force
        Start-Sleep 1
    }
    # Rend les fenetres et la barre des taches meme si le shell s'est mal arrete
    & $Exe --recover 2>$null
    Start-Sleep 2
    # Remet les bannieres de notification de Windows, Spotify et Discord d'origine
    & $Exe --restore-integrations 2>$null
    Start-Sleep 2
}

# Securite : la barre des taches doit revenir quoi qu'il arrive
Add-Type -Namespace WxUninstall -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int c);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern System.IntPtr FindWindow(string c, string t);
'@
[WxUninstall.Native]::ShowWindow([WxUninstall.Native]::FindWindow('Shell_TrayWnd', $null), 5) | Out-Null

if (Test-Path $StartupLnk) { Remove-Item $StartupLnk -Force; Say "Lancement automatique retire." }
if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force; Say "Programme supprime." }

if (-not $KeepSettings) {
    $opt = if ($PSScriptRoot -and (Test-Path (Join-Path $PSScriptRoot 'optimize.ps1'))) { Join-Path $PSScriptRoot 'optimize.ps1' } else { Join-Path $env:LOCALAPPDATA 'WenexaShell\scripts\optimize.ps1' }
    if ((Test-Path (Join-Path $BackupDir 'optimize.json')) -and (Test-Path $opt)) {
        Say "Annulation des optimisations..." Cyan
        & $opt -Undo
    }

    $reg = Join-Path $BackupDir 'registry.json'
    if (Test-Path $reg) {
        (Get-Content $reg -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object {
            $parts = $_.Name.Split('|')
            if ($null -eq $_.Value) { Remove-ItemProperty -Path $parts[0] -Name $parts[1] -ErrorAction SilentlyContinue }
            else { Set-ItemProperty -Path $parts[0] -Name $parts[1] -Value $_.Value -ErrorAction SilentlyContinue }
        }
        Say "Theme Windows remis comme avant."
    }

    $acc = Join-Path $BackupDir 'accent.json'
    if (Test-Path $acc) {
        foreach ($v in (Get-Content $acc -Raw | ConvertFrom-Json)) {
            $path = 'HKCU:\' + $v.Key
            if (-not (Test-Path $path)) { New-Item -Path $path -Force | Out-Null }
            switch ($v.Kind) {
                'dword' { Set-ItemProperty -Path $path -Name $v.Name -Value ([int]$v.Value) -Type DWord }
                'binary' { Set-ItemProperty -Path $path -Name $v.Name -Value ([Convert]::FromBase64String($v.Value)) -Type Binary }
                'string' { Set-ItemProperty -Path $path -Name $v.Name -Value $v.Value -Type String }
                default { Remove-ItemProperty -Path $path -Name $v.Name -ErrorAction SilentlyContinue }
            }
        }
        Say "Couleur d'accent de Windows remise comme avant."
    }

    # bloc du terminal Wenexa dans les profils PowerShell
    $docs = [Environment]::GetFolderPath('MyDocuments')
    foreach ($prof in @((Join-Path $docs 'PowerShell\Microsoft.PowerShell_profile.ps1'), (Join-Path $docs 'WindowsPowerShell\Microsoft.PowerShell_profile.ps1'))) {
        if (-not (Test-Path $prof)) { continue }
        $text = Get-Content $prof -Raw
        if ($text -and $text.Contains('# >>> WenexaShell terminal >>>')) {
            $text = [regex]::Replace($text, '(?s)\r?\n?# >>> WenexaShell terminal >>>.*?# <<< WenexaShell terminal <<<\r?\n?', "`r`n")
            Set-Content -Path $prof -Value $text.TrimEnd() -Encoding UTF8
            Say "Profil PowerShell nettoye ($prof)."
        }
    }

    $wtBak = Join-Path $BackupDir 'terminal-settings.json'
    $wt = Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json'
    if ((Test-Path $wtBak) -and (Test-Path (Split-Path $wt))) { Copy-Item $wtBak $wt -Force; Say "Terminal Windows remis comme avant." }

    if (Test-Path $ConfigDir) { Remove-Item $ConfigDir -Recurse -Force }
    if (Test-Path $DataDir) { Remove-Item $DataDir -Recurse -Force }
    Say "Configuration et sauvegardes supprimees."
}

Say ""
Say "WenexaShell est desinstalle. Tes fonds d'ecran (Images\Wallpapers) sont gardes." Green
