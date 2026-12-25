# Puts darklit_healer.js where ACT's (or IINACT's) cactbot loads it from. Changes nothing else.
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'
$source = 'https://raw.githubusercontent.com/meowmeowmeowie1/meow/claude/kind-bohr-pgrbbx/SimCallouts/cactbot/darklit_healer.js'
$config = 'RainbowMage.OverlayPlugin.config.json'
$apps = @(
    @{ Name = 'ACT'; Folder = [IO.Path]::Combine($env:APPDATA, 'Advanced Combat Tracker', 'Config'); Default = $null }
    @{ Name = 'IINACT'; Folder = [IO.Path]::Combine($env:APPDATA, 'XIVLauncher', 'pluginConfigs', 'IINACT'); Default = 'cactbot_user' }
)

$installed = 0
foreach ($app in $apps) {
    $file = Join-Path $app.Folder $config
    if (-not (Test-Path -LiteralPath $file)) { Write-Host "$($app.Name): not found."; continue }

    $text = [IO.File]::ReadAllText($file)
    $folder = ''
    if ($text -match '"CactbotUserDirectory"\s*:\s*"((?:[^"\\]|\\.)*)"') { $folder = $Matches[1] -replace '\\(.)', '$1' }
    if ($folder -like 'file:*') { $folder = ([Uri]$folder).LocalPath }
    if (-not $folder -and $app.Default) { $folder = Join-Path $app.Folder $app.Default }
    $isSet = [bool]$folder
    if (-not $isSet) { $folder = Join-Path $env:USERPROFILE 'cactbot-user' }

    $target = [IO.Path]::Combine($folder, 'raidboss')
    try {
        [IO.Directory]::CreateDirectory($target) | Out-Null
        Invoke-WebRequest -UseBasicParsing $source -OutFile ([IO.Path]::Combine($target, 'darklit_healer.js'))
    } catch {
        Write-Host "$($app.Name): could not save to $target. $($_.Exception.Message)"
        continue
    }
    $installed++
    Write-Host "$($app.Name): saved to $target"
    if (-not $isSet) { Write-Host "$($app.Name): ONE MORE STEP: set 'Cactbot user directory' to $folder" }
}

if ($installed -gt 0) { Write-Host 'Now restart ACT or IINACT, then type this in the game chat:  /echo healer test' }
else { Write-Host 'Nothing was installed. Copy this text and send it to Claude.' }
