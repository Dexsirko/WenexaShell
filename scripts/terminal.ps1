<#
.SYNOPSIS
    Terminal Wenexa : un PowerShell plus joli et plus pratique.

.DESCRIPTION
    - Installe (winget) : Starship (invite), fastfetch, JetBrains Mono Nerd Font.
    - Ecrit ~/.config/starship.toml aux couleurs du theme WenexaShell.
    - Ajoute un bloc au profil PowerShell (entre deux marqueurs, facile a retirer) :
      starship, suggestions en liste (PSReadLine), alias ll / lg / y, fastfetch au demarrage (optionnel).
    - Regle la police de Windows Terminal.
    Tout est reversible : terminal.ps1 -Uninstall.

.EXAMPLE
    .\terminal.ps1
    .\terminal.ps1 -NoFetch
    .\terminal.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [switch]$Uninstall,
    [switch]$NoFetch,
    [switch]$NoInstall,
    [switch]$NoPolicy,
    [string]$Primary = '#CBA6F7',
    [string]$Secondary = '#89B4FA',
    [string]$Tertiary = '#F5C2E7',
    [string]$Surface = '#1E1E2E',
    [string]$OnSurface = '#CDD6F4',
    [string]$ErrorColor = '#F38BA8'
)

$ErrorActionPreference = 'Stop'
$Begin = '# >>> WenexaShell terminal >>>'
$End = '# <<< WenexaShell terminal <<<'
$Font = 'JetBrainsMono Nerd Font'

function Say([string]$text) { Write-Host "  $text" -ForegroundColor Cyan }
function Ok([string]$text) { Write-Host "  [ok] $text" -ForegroundColor Green }
function Warn([string]$text) { Write-Host "  [!] $text" -ForegroundColor Yellow }

function Get-Profiles {
    $docs = [Environment]::GetFolderPath('MyDocuments')
    @(
        (Join-Path $docs 'PowerShell\Microsoft.PowerShell_profile.ps1'),
        (Join-Path $docs 'WindowsPowerShell\Microsoft.PowerShell_profile.ps1')
    )
}

function Remove-Block([string]$file) {
    if (-not (Test-Path $file)) { return }
    $text = Get-Content $file -Raw
    if ($null -eq $text -or -not $text.Contains($Begin)) { return }
    $pattern = '(?s)\r?\n?' + [regex]::Escape($Begin) + '.*?' + [regex]::Escape($End) + '\r?\n?'
    $text = [regex]::Replace($text, $pattern, "`r`n")
    Set-Content -Path $file -Value $text.TrimEnd() -Encoding UTF8
}

function Get-TerminalSettings {
    $local = $env:LOCALAPPDATA
    @(
        (Join-Path $local 'Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json'),
        (Join-Path $local 'Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState\settings.json'),
        (Join-Path $local 'Microsoft\Windows Terminal\settings.json')
    ) | Where-Object { Test-Path $_ }
}

function Set-Prop($obj, [string]$name, $value) {
    if ($null -eq $value) { if ($obj.PSObject.Properties[$name]) { $obj.PSObject.Properties.Remove($name) }; return }
    if ($obj.PSObject.Properties[$name]) { $obj.$name = $value } else { $obj | Add-Member -NotePropertyName $name -NotePropertyValue $value }
}

# Police, marges, transparence floutee et curseur fin (foot de Caelestia : JetBrains Mono 12, pad 25, alpha 0.78)
function Set-TerminalFont([string]$face) {
    foreach ($file in Get-TerminalSettings) {
        try {
            $json = Get-Content $file -Raw | ConvertFrom-Json
            if (-not $json.profiles) { continue }
            if ($json.profiles -is [array]) { continue }
            if (-not $json.profiles.defaults) { $json.profiles | Add-Member -NotePropertyName defaults -NotePropertyValue ([pscustomobject]@{}) }
            $d = $json.profiles.defaults
            $on = [bool]$face
            Set-Prop $d 'font' $(if ($on) { [pscustomobject]@{ face = $face; size = 12 } } else { $null })
            Set-Prop $d 'padding' $(if ($on) { '25' } else { $null })
            Set-Prop $d 'opacity' $(if ($on) { 78 } else { $null })
            Set-Prop $d 'useAcrylic' $(if ($on) { $true } else { $null })
            Set-Prop $d 'cursorShape' $(if ($on) { 'bar' } else { $null })
            Set-Prop $d 'scrollbarState' $(if ($on) { 'hidden' } else { $null })
            # pas de texte "Windows PowerShell / Copyright" au demarrage
            foreach ($p in @($json.profiles.list)) {
                if ($p.guid -eq '{61c54bbd-c2c6-5271-96e7-009a87ff44bf}') {
                    $exe = '%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe'
                    Set-Prop $p 'commandline' $(if ($on) { "$exe -NoLogo" } else { $exe })
                }
            }
            Set-Prop $json 'alwaysShowTabs' $(if ($on) { $false } else { $null })
            Set-Prop $json 'showTabsInTitlebar' $(if ($on) { $true } else { $null })
            $json | ConvertTo-Json -Depth 32 | Set-Content -Path $file -Encoding UTF8
            Ok "Windows Terminal : $(if ($on) { "$face 12, marges, transparence floutee, curseur fin" } else { 'apparence par defaut' })"
        }
        catch { Warn "Windows Terminal ($file) : $($_.Exception.Message)" }
    }
}

Write-Host ''
Write-Host '  Terminal Wenexa' -ForegroundColor Magenta
Write-Host ''

if ($Uninstall) {
    foreach ($p in Get-Profiles) { Remove-Block $p }
    Ok 'Bloc retire du profil PowerShell'
    $toml = Join-Path $HOME '.config\starship.toml'
    if ((Test-Path $toml) -and (Get-Content $toml -Raw).Contains('WenexaShell')) { Remove-Item $toml -Force; Ok 'starship.toml retire' }
    Set-TerminalFont ''
    $ffc = Join-Path $HOME '.config\fastfetch\config.jsonc'
    if (Test-Path $ffc) { Remove-Item $ffc -Force; Ok 'config fastfetch retiree' }
    $saved = Join-Path $env:LOCALAPPDATA 'WenexaShell\backup\executionpolicy.txt'
    if (Test-Path $saved) {
        $old = (Get-Content $saved -Raw).Trim()
        if (-not $old) { $old = 'Undefined' }
        try { Set-ExecutionPolicy -Scope CurrentUser -ExecutionPolicy $old -Force; Remove-Item $saved -Force; Ok "Politique d'execution remise a $old" } catch { Warn $_.Exception.Message }
    }
    Say 'Les programmes (Starship, fastfetch, police) restent installes. Pour les retirer :'
    Say '  winget uninstall Starship.Starship ; winget uninstall Fastfetch-cli.Fastfetch ; winget uninstall DEVCOM.JetBrainsMonoNerdFont'
    return
}

# 1. programmes
if (-not $NoInstall) {
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        foreach ($id in 'Starship.Starship', 'Fastfetch-cli.Fastfetch', 'DEVCOM.JetBrainsMonoNerdFont') {
            Say "Installation de $id ..."
            & winget install --id $id -e --silent --accept-source-agreements --accept-package-agreements --disable-interactivity | Out-Null
            if ($LASTEXITCODE -eq 0 -or $LASTEXITCODE -eq -1978335189) { Ok $id } else { Warn "$id : code $LASTEXITCODE (deja installe ?)" }
        }
    }
    else { Warn 'winget introuvable : installe Starship, fastfetch et JetBrains Mono Nerd Font a la main.' }
}

# 2. starship.toml aux couleurs du theme
$cfgDir = Join-Path $HOME '.config'
New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
# glyphes (ecrits par code pour que le script reste en ASCII) : invite sur deux lignes facon Caelestia
$Home_ = [string][char]0x2302; $Tri = [string][char]0x25B3; $Ok_ = [string][char]0x25CE; $Ko = [string][char]0x25CB
$W = [string][char]0xE62A; $C = [string][char]0xF017; $Arrow = [string][char]0x276F
$toml = @"
# WenexaShell : invite Starship facon Caelestia, aux couleurs du theme
"`$schema" = 'https://starship.rs/config-schema.json'
add_newline = true
format = """
[$W](fg:primary) `$directory`$git_branch`$git_status`$fill`$cmd_duration`$time
`$character"""
palette = 'wenexa'

[palettes.wenexa]
primary = '$Primary'
secondary = '$Secondary'
tertiary = '$Tertiary'
surface = '$Surface'
text = '$OnSurface'
error = '$ErrorColor'

[directory]
style = 'bold fg:secondary'
format = '[`$path](`$style)[`$read_only](fg:error) '
truncation_length = 2
truncation_symbol = '.../'
home_symbol = '$Home_'
read_only = ' ro'

[git_branch]
symbol = '$Tri '
style = 'fg:tertiary'
format = '[`$symbol`$branch](`$style) '

[git_status]
style = 'fg:tertiary'
format = '[`$all_status`$ahead_behind](`$style) '

[fill]
symbol = ' '

[cmd_duration]
min_time = 1500
style = 'italic fg:tertiary'
format = '[`$duration ](`$style)'

[time]
disabled = false
time_format = '%R'
style = 'fg:primary'
format = '[$C `$time](`$style)'

[character]
success_symbol = '[$Ok_ $Arrow](bold italic fg:primary)'
error_symbol = '[$Ko $Arrow](italic fg:error)'
"@
[IO.File]::WriteAllText((Join-Path $cfgDir 'starship.toml'), $toml, (New-Object Text.UTF8Encoding $false))
Ok 'starship.toml ecrit'

# 2b. fastfetch : tableau encadre sans logo (comme Caelestia)
$ffDir = Join-Path $cfgDir 'fastfetch'
New-Item -ItemType Directory -Force -Path $ffDir | Out-Null
$tl = [string][char]0x256D; $tr = [string][char]0x256E; $bl = [string][char]0x2570; $br = [string][char]0x256F
$h = [string][char]0x2500; $v = [string][char]0x2502; $line = $h * 40
function Row([string]$type, [string]$key, [string]$glyph) {
    $g = [string][char][Convert]::ToInt32($glyph, 16)
    return "    { `"type`": `"$type`", `"key`": `"$v  $g  $key`", `"keyColor`": `"magenta`" }"
}
$rows = @(
    (Row 'title' 'user' 'F007'), (Row 'host' 'host' 'F108'), (Row 'os' 'os' 'E62A'), (Row 'kernel' 'kernel' 'F013'),
    (Row 'uptime' 'uptime' 'F017'), (Row 'shell' 'shell' 'F120'), (Row 'terminal' 'term' 'F489'), (Row 'cpu' 'cpu' 'F2DB'),
    (Row 'memory' 'mem' 'EFC5'), (Row 'packages' 'pkgs' 'F487')
) -join ",`r`n"
$ffJson = @"
{
  "`$schema": "https://github.com/fastfetch-cli/fastfetch/raw/dev/doc/json_schema.json",
  "logo": { "type": "none" },
  "display": { "separator": "  ", "key": { "width": 18 }, "color": { "keys": "magenta", "title": "blue" } },
  "modules": [
    { "type": "custom", "format": "$tl$line$tr" },
$rows,
    { "type": "custom", "format": "$bl$line$br" },
    { "type": "colors", "symbol": "circle", "paddingLeft": 2 }
  ]
}
"@
# fastfetch refuse le BOM UTF-8 que Set-Content ajoute sous PowerShell 5.1
[IO.File]::WriteAllText((Join-Path $ffDir 'config.jsonc'), $ffJson, (New-Object Text.UTF8Encoding $false))
Ok 'fastfetch configure'


# 3. profil PowerShell
$fetch = if ($NoFetch) { '' } else { "if (Get-Command fastfetch -ErrorAction SilentlyContinue) { fastfetch }" }
$block = @"
$Begin
if (Get-Command starship -ErrorAction SilentlyContinue) { Invoke-Expression (&starship init powershell) }
if (Get-Module PSReadLine) {
    `$rl = (Get-Module PSReadLine).Version
    Set-PSReadLineOption -HistoryNoDuplicates -BellStyle None
    # suggestions en liste : PSReadLine 2.2 ou plus (Windows PowerShell 5.1 n'a souvent que la 2.0)
    if (`$rl -ge [version]'2.2') { Set-PSReadLineOption -PredictionSource History -PredictionViewStyle ListView }
    Set-PSReadLineOption -Colors @{ Command = '$Primary'; Parameter = '$Tertiary'; String = '$Secondary' }
    if (`$rl -ge [version]'2.1') { Set-PSReadLineOption -Colors @{ InlinePrediction = '$Secondary' } }
    if (`$rl -ge [version]'2.2') { Set-PSReadLineOption -Colors @{ ListPrediction = '$Primary' } }
    Set-PSReadLineKeyHandler -Key Tab -Function MenuComplete
    Set-PSReadLineKeyHandler -Key UpArrow -Function HistorySearchBackward
    Set-PSReadLineKeyHandler -Key DownArrow -Function HistorySearchForward
}
function ll { Get-ChildItem -Force @args | Format-Table Mode, LastWriteTime, Length, Name -AutoSize }
if (Get-Command lazygit -ErrorAction SilentlyContinue) { Set-Alias lg lazygit }
if (Get-Command yazi -ErrorAction SilentlyContinue) {
    function y { `$tmp = [IO.Path]::GetTempFileName(); yazi @args --cwd-file="`$tmp"; `$cwd = Get-Content `$tmp -ErrorAction SilentlyContinue; if (`$cwd -and `$cwd -ne `$PWD.Path) { Set-Location -LiteralPath `$cwd }; Remove-Item `$tmp -ErrorAction SilentlyContinue }
}
$fetch
$End
"@
foreach ($p in Get-Profiles) {
    New-Item -ItemType Directory -Force -Path (Split-Path $p) | Out-Null
    Remove-Block $p
    Add-Content -Path $p -Value ("`r`n" + $block) -Encoding UTF8
}
Ok 'Profil PowerShell mis a jour (PowerShell 7 et Windows PowerShell)'

# Windows bloque les scripts par defaut (Restricted) : le profil ne se chargerait pas.
# RemoteSigned pour l'utilisateur courant = les scripts locaux tournent, ceux telecharges doivent etre signes.
$policy = Get-ExecutionPolicy -Scope CurrentUser
$effective = Get-ExecutionPolicy
if ($effective -in @('Restricted', 'AllSigned', 'Undefined')) {
    if ($NoPolicy) {
        Warn "Les scripts sont bloques ($effective) : le profil ne se chargera pas. Pour l'autoriser : Set-ExecutionPolicy -Scope CurrentUser RemoteSigned"
    } else {
        try {
            Set-ExecutionPolicy -Scope CurrentUser -ExecutionPolicy RemoteSigned -Force
            $state = Join-Path $env:LOCALAPPDATA 'WenexaShell\backup'
            New-Item -ItemType Directory -Force -Path $state | Out-Null
            Set-Content -Path (Join-Path $state 'executionpolicy.txt') -Value $policy -Encoding ASCII
            Ok 'Scripts PowerShell autorises pour ton compte (RemoteSigned), sinon le profil ne se charge pas'
        } catch { Warn "Impossible de changer la politique d'execution : $($_.Exception.Message)" }
    }
}

# 4. police du terminal
Set-TerminalFont $Font

Write-Host ''
Ok 'Termine. Ouvre un nouveau terminal pour voir le resultat (Win+Q en mode Hyprland, Win+T en mode Wenexa).'
Say 'Pour tout retirer : relance ce script avec -Uninstall (ou le bouton dans les parametres de WenexaShell).'
