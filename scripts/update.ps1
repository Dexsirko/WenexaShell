<#
.SYNOPSIS
    Remplace WenexaShell par une version deja telechargee et verifiee, puis le relance.

.DESCRIPTION
    Lance par WenexaShell lui-meme (Parametres > A propos > Mettre a jour). Ne pas lancer a la main.
    1. attend que le shell se ferme (il rend les fenetres avant de quitter) ;
    2. met l'ancienne version de cote ;
    3. copie la nouvelle version ; en cas d'echec, remet l'ancienne ;
    4. relance WenexaShell.
    Journal : %LOCALAPPDATA%\WenexaShell\update\update.log

.NOTES
    Fichier volontairement sans accents : il fonctionne quel que soit l'encodage.
#>
param(
    [Parameter(Mandatory = $true)][string]$Staging,
    [Parameter(Mandatory = $true)][string]$InstallDir,
    [int]$ProcessId = 0
)

$ErrorActionPreference = 'Stop'
$UpdateDir = Join-Path $env:LOCALAPPDATA 'WenexaShell\update'
$LogFile = Join-Path $UpdateDir 'update.log'
$Previous = Join-Path $UpdateDir 'previous'
$Exe = Join-Path $InstallDir 'WenexaShell.exe'

function Write-Log($text) {
    $line = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '  ' + $text
    Add-Content -Path $LogFile -Value $line -Encoding ascii
}

New-Item -ItemType Directory -Force $UpdateDir | Out-Null
Write-Log "Debut de la mise a jour depuis $Staging"

if (-not (Test-Path (Join-Path $Staging 'WenexaShell.exe'))) { Write-Log 'Paquet prepare introuvable : abandon'; exit 1 }

# 1. attendre la fermeture du shell (20 s), sinon l'arreter
if ($ProcessId -gt 0) {
    $p = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if ($p) {
        if (-not $p.WaitForExit(20000)) {
            Write-Log 'Le shell ne s est pas ferme a temps : arret force'
            Stop-Process -Id $ProcessId -Force -ErrorAction SilentlyContinue
            Start-Sleep 1
        }
    }
}
# autres copies eventuelles lancees depuis le dossier d'installation
Get-Process WenexaShell -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 800

# 2. mettre l'ancienne version de cote
try {
    if (Test-Path $Previous) { Remove-Item $Previous -Recurse -Force }
    if (Test-Path $InstallDir) { Move-Item $InstallDir $Previous }
    Write-Log 'Ancienne version mise de cote'
} catch {
    Write-Log ("Impossible de deplacer l'ancienne version : " + $_.Exception.Message + " ; relance de l'ancienne")
    if (Test-Path $Exe) { Start-Process $Exe }
    exit 1
}

# 3. copier la nouvelle version (retour en arriere si echec)
try {
    New-Item -ItemType Directory -Force $InstallDir | Out-Null
    Copy-Item (Join-Path $Staging '*') $InstallDir -Recurse -Force
    if (-not (Test-Path $Exe)) { throw 'WenexaShell.exe absent apres la copie' }
    Write-Log 'Nouvelle version copiee'
} catch {
    Write-Log ('Echec de la copie : ' + $_.Exception.Message + ' ; retour a l ancienne version')
    try {
        if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
        Move-Item $Previous $InstallDir
    } catch { Write-Log ('Retour en arriere impossible : ' + $_.Exception.Message) }
    if (Test-Path $Exe) { Start-Process $Exe }
    exit 1
}

# 4. relancer et nettoyer
Start-Process $Exe
Write-Log 'WenexaShell relance'
try { Remove-Item $Staging -Recurse -Force } catch { }
