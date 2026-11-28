<#
.SYNOPSIS
    Interactive dual-monitor setup for Windows 11: taskbar on the vertical
    monitor, a 40/20/40 FancyZones layout for Discord / Spotify / Brave,
    Spotify Miniplayer check, and startup entries.

.DESCRIPTION
    Runs four numbered steps. Each step first prints what it is about to do,
    then asks for confirmation before changing anything. Every change is
    recorded in %LOCALAPPDATA%\DualMonitorSetup\state.json so that -Undo can
    reverse it.

    Step 1  Taskbar on the vertical monitor only
            - identifies both monitors (DisplayConfig module from the
              PowerShell Gallery; falls back to the Win32 display APIs)
            - makes the vertical monitor the main display
            - turns off "Show my taskbar on all displays" and restarts Explorer
    Step 2  FancyZones layout on the vertical monitor
            - installs Microsoft PowerToys with winget if missing
            - writes a 3-row grid layout (40% / 20% / 40%) into
              custom-layouts.json, applies it to the vertical monitor in
              applied-layouts.json, turns on "Move newly created windows to
              their last known zone" and Shift+drag snapping, then restarts
              PowerToys
            - pre-seeds app-zone-history.json for Discord (zone 1),
              Spotify (zone 2) and Brave (zone 3) when their executables are found
    Step 3  Spotify Miniplayer check (reports version, how to open it, and
            offers Rainmeter only if you say yes)
    Step 4  Startup shortcuts for Discord, Spotify and Brave

.PARAMETER Step
    Which steps to run. Default: all of them, in order. Example: -Step 2,4

.PARAMETER Undo
    Reverse everything recorded in the state file.

.PARAMETER Status
    Show current monitors, taskbar setting, PowerToys state and startup entries
    without changing anything.

.EXAMPLE
    Set-ExecutionPolicy -Scope Process Bypass
    .\Setup-DualMonitor.ps1

.EXAMPLE
    .\Setup-DualMonitor.ps1 -Step 2

.EXAMPLE
    .\Setup-DualMonitor.ps1 -Undo

.NOTES
    Run from a normal (non-admin) PowerShell window. Nothing here needs
    administrator rights; winget may show its own UAC prompt for PowerToys.
    Works in Windows PowerShell 5.1 and PowerShell 7.
#>
[CmdletBinding()]
param(
    [ValidateSet(1, 2, 3, 4)]
    [int[]]$Step = @(1, 2, 3, 4),
    [switch]$Undo,
    [switch]$Status
)

Set-StrictMode -Version 1
$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------------------
# Constants
# ---------------------------------------------------------------------------
$StateDir   = Join-Path $env:LOCALAPPDATA 'DualMonitorSetup'
$StateFile  = Join-Path $StateDir 'state.json'
$PtRoot     = Join-Path $env:LOCALAPPDATA 'Microsoft\PowerToys'
$FzDir      = Join-Path $PtRoot 'FancyZones'
$LayoutUuid = '{7D3C9B4A-0F2E-4F7B-9C1D-5A6B7C8D9E01}'   # fixed so re-runs replace, not duplicate
$LayoutName = 'Vertical: Discord 40 / Spotify 20 / Brave 40'
$NullGuid   = '{00000000-0000-0000-0000-000000000000}'
$Utf8NoBom  = New-Object System.Text.UTF8Encoding $false

# ---------------------------------------------------------------------------
# Output / prompt helpers
# ---------------------------------------------------------------------------
function Write-Title($text) { Write-Host ''; Write-Host ("=" * 78) -ForegroundColor DarkCyan; Write-Host " $text" -ForegroundColor Cyan; Write-Host ("=" * 78) -ForegroundColor DarkCyan }
function Write-Info($text)  { Write-Host "  $text" }
function Write-Ok($text)    { Write-Host "  [ok]   $text" -ForegroundColor Green }
function Write-Warn2($text) { Write-Host "  [warn] $text" -ForegroundColor Yellow }
function Write-Skip($text)  { Write-Host "  [skip] $text" -ForegroundColor DarkGray }
function Write-Manual($lines) {
    Write-Host '  Do this by hand instead:' -ForegroundColor Magenta
    foreach ($l in $lines) { Write-Host "    > $l" -ForegroundColor Magenta }
}

function Confirm-Action($question) {
    while ($true) {
        $a = Read-Host "  $question [y/n]"
        switch ($a.Trim().ToLower()) {
            'y' { return $true }
            'yes' { return $true }
            'n' { return $false }
            'no' { return $false }
        }
    }
}

function Select-FromList($prompt, $items, $labelScript) {
    for ($i = 0; $i -lt $items.Count; $i++) {
        Write-Host ("    [{0}] {1}" -f ($i + 1), (& $labelScript $items[$i]))
    }
    while ($true) {
        $a = Read-Host "  $prompt (1-$($items.Count))"
        $n = 0
        if ([int]::TryParse($a, [ref]$n) -and $n -ge 1 -and $n -le $items.Count) { return $items[$n - 1] }
    }
}

# ---------------------------------------------------------------------------
# State (for -Undo)
# ---------------------------------------------------------------------------
function Get-State {
    if (Test-Path $StateFile) { return Get-Content $StateFile -Raw | ConvertFrom-Json }
    return [pscustomobject]@{
        previousPrimaryDisplayId = $null
        previousPrimaryGdiName   = $null
        previousMMTaskbarEnabled = $null
        fancyZonesBackup         = $null
        powerToysInstalledByUs   = $false
        displayConfigInstalledByUs = $false
        rainmeterInstalledByUs   = $false
        startupShortcuts         = @()
    }
}
function Save-State($state) {
    New-Item -ItemType Directory -Path $StateDir -Force | Out-Null
    [IO.File]::WriteAllText($StateFile, (ConvertTo-Json -InputObject $state -Depth 6), $Utf8NoBom)
}

# ---------------------------------------------------------------------------
# JSON helpers (UTF-8 without BOM, arrays preserved)
# ---------------------------------------------------------------------------
function Read-JsonFile($path, $default) {
    if (Test-Path $path) {
        try { return (Get-Content $path -Raw -Encoding UTF8 | ConvertFrom-Json) } catch { Write-Warn2 "Could not parse $path, starting fresh ($($_.Exception.Message))" }
    }
    return $default
}
function Write-JsonFile($path, $obj) {
    [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $obj -Depth 20), $Utf8NoBom)
}
function Get-Prop($obj, $name, $default) {
    if ($null -ne $obj -and $obj.PSObject.Properties[$name]) { return $obj.$name }
    return $default
}

# ---------------------------------------------------------------------------
# Monitor discovery
#   Returns objects with: DisplayId, GdiName (\\.\DISPLAYn), Number, Name,
#   Width, Height, Vertical, Primary, Monitor (e.g. GSM1388),
#   MonitorInstance (e.g. 4&125707d6&0&UID8388688), Source
# ---------------------------------------------------------------------------
function Install-DisplayConfigModule {
    if (Get-Module -ListAvailable -Name DisplayConfig) { return $true }
    Write-Info 'The DisplayConfig PowerShell module (PowerShell Gallery, by MartinGC94) is not installed.'
    Write-Info 'It identifies monitors and can set the main display through the modern CCD API.'
    Write-Info 'It installs for your user only (no admin) and is removed again by -Undo.'
    if (-not (Confirm-Action 'Install the DisplayConfig module now?')) { return $false }
    try {
        if (-not (Get-PackageProvider -Name NuGet -ListAvailable -ErrorAction SilentlyContinue)) {
            Install-PackageProvider -Name NuGet -Scope CurrentUser -Force | Out-Null
        }
        Install-Module -Name DisplayConfig -Scope CurrentUser -Force -AllowClobber
        $script:State.displayConfigInstalledByUs = $true
        Save-State $script:State
        Write-Ok 'DisplayConfig module installed.'
        return $true
    } catch {
        Write-Warn2 "Could not install DisplayConfig: $($_.Exception.Message)"
        return $false
    }
}

function Split-DevicePath($path) {
    # \\?\DISPLAY#GSM1388#4&125707d6&0&UID8388688#{guid}  ->  GSM1388 , 4&125707d6&0&UID8388688
    $parts = $path -split '#'
    if ($parts.Count -ge 3) { return @($parts[1], $parts[2]) }
    return @($path, '')
}

$Win32Display = @'
using System;
using System.Runtime.InteropServices;
public static class Win32Display {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DISPLAY_DEVICE {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);
    // Returns the monitor device interface path for a GDI display name, same as PowerToys uses.
    public static string GetMonitorDevicePath(string gdiDeviceName) {
        var dd = new DISPLAY_DEVICE(); dd.cb = Marshal.SizeOf(dd);
        uint i = 0;
        while (EnumDisplayDevices(gdiDeviceName, i, ref dd, 1 /*EDD_GET_DEVICE_INTERFACE_NAME*/)) {
            if ((dd.StateFlags & 1) != 0 && (dd.StateFlags & 8) == 0) return dd.DeviceID; // ACTIVE and not MIRRORING
            i++; dd = new DISPLAY_DEVICE(); dd.cb = Marshal.SizeOf(dd);
        }
        return "";
    }
}
'@

function Get-Monitors {
    $result = @()
    if (Get-Module -ListAvailable -Name DisplayConfig) {
        try {
            Import-Module DisplayConfig
            foreach ($d in (Get-DisplayInfo | Where-Object { $_.Active })) {
                $mi = Split-DevicePath $d.DevicePath
                $w = [int]$d.Mode.Width; $h = [int]$d.Mode.Height
                $rot = "$($d.Rotation)"   # Mode is the desktop (source) size, so a portrait monitor already reports height > width
                $result += [pscustomobject]@{
                    DisplayId = [int]$d.DisplayId; GdiName = $d.GdiDeviceName
                    Number = [int](($d.GdiDeviceName -replace '\D', '')); Name = $d.DisplayName
                    Width = $w; Height = $h; Vertical = ($h -gt $w); Primary = [bool]$d.Primary
                    Monitor = $mi[0]; MonitorInstance = $mi[1]; Rotation = $rot; Source = 'DisplayConfig'
                }
            }
            if ($result.Count -gt 0) { return $result }
        } catch { Write-Warn2 "DisplayConfig module failed ($($_.Exception.Message)); using the Win32 fallback." ; $result = @() }
    }
    # Fallback: System.Windows.Forms + EnumDisplayDevices (identification only; cannot set main display)
    Add-Type -AssemblyName System.Windows.Forms
    if (-not ('Win32Display' -as [type])) { Add-Type -TypeDefinition $Win32Display }
    foreach ($s in [System.Windows.Forms.Screen]::AllScreens) {
        $path = [Win32Display]::GetMonitorDevicePath($s.DeviceName)
        $mi = Split-DevicePath $path
        $result += [pscustomobject]@{
            DisplayId = $null; GdiName = $s.DeviceName
            Number = [int](($s.DeviceName -replace '\D', '')); Name = $s.DeviceName
            Width = $s.Bounds.Width; Height = $s.Bounds.Height; Vertical = ($s.Bounds.Height -gt $s.Bounds.Width)
            Primary = $s.Primary; Monitor = $mi[0]; MonitorInstance = $mi[1]; Rotation = 'n/a'; Source = 'Win32'
        }
    }
    return $result
}

function Show-Monitors($mons) {
    $mons | Select-Object @{n = 'Id'; e = { $_.DisplayId } }, Number, Name, @{n = 'Resolution'; e = { "$($_.Width)x$($_.Height)" } },
        Rotation, Vertical, Primary, Monitor, MonitorInstance | Format-Table -AutoSize | Out-String | ForEach-Object { Write-Host $_ }
}

function Resolve-VerticalMonitor($mons) {
    $vert = @($mons | Where-Object { $_.Vertical })
    if ($vert.Count -eq 1) {
        Write-Ok "Vertical monitor detected: $($vert[0].Name) ($($vert[0].Width)x$($vert[0].Height), $($vert[0].GdiName))"
        return $vert[0]
    }
    if ($vert.Count -eq 0) { Write-Warn2 'No monitor is taller than it is wide. Is the second monitor rotated in Windows (Settings > System > Display > Display orientation = Portrait)?' }
    else { Write-Warn2 'More than one monitor is in portrait orientation.' }
    return Select-FromList 'Which one is the vertical (Discord/Spotify/Brave) monitor?' $mons { param($m) "$($m.Name)  $($m.Width)x$($m.Height)  $($m.GdiName)  primary=$($m.Primary)" }
}

# ---------------------------------------------------------------------------
# PowerToys helpers
# ---------------------------------------------------------------------------
function Get-PowerToysExe {
    foreach ($p in @("$env:LOCALAPPDATA\PowerToys\PowerToys.exe", "$env:ProgramFiles\PowerToys\PowerToys.exe", "${env:ProgramFiles(x86)}\PowerToys\PowerToys.exe")) {
        if (Test-Path $p) { return $p }
    }
    return $null
}
function Invoke-Native([scriptblock]$command) {
    $ErrorActionPreference = 'Continue'   # winget writes progress to stderr; do not treat that as a failure
    & $command
}
function Test-WingetPackage($id) {
    $ErrorActionPreference = 'Continue'
    $out = & winget list --id $id -e --accept-source-agreements 2>$null | Out-String
    return ($out -match [regex]::Escape($id))
}
function Stop-PowerToys {
    $procs = Get-Process -Name 'PowerToys*' -ErrorAction SilentlyContinue
    if ($procs) {
        Write-Info 'Stopping PowerToys so it does not overwrite the files while we edit them...'
        $procs | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }
}
function Start-PowerToys {
    $exe = Get-PowerToysExe
    if ($exe) { Start-Process -FilePath $exe; Write-Ok 'PowerToys started.' } else { Write-Warn2 'PowerToys.exe not found; start it from the Start menu.' }
}

function Get-CurrentVirtualDesktopGuid($appliedLayouts) {
    # 1) Reuse whatever PowerToys itself wrote for another monitor (most reliable).
    foreach ($e in @(Get-Prop $appliedLayouts 'applied-layouts' @())) {
        $vd = Get-Prop (Get-Prop $e 'device' $null) 'virtual-desktop' $null
        if ($vd -and $vd -ne $NullGuid) { return $vd }
    }
    # 2) Same registry values FancyZones reads.
    $sid = (Get-Process -Id $PID).SessionId
    foreach ($key in @("HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo\$sid\VirtualDesktops",
                       'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops')) {
        try {
            $bytes = (Get-ItemProperty -Path $key -Name CurrentVirtualDesktop -ErrorAction Stop).CurrentVirtualDesktop
            if ($bytes -and $bytes.Length -eq 16) { return ([guid]::new([byte[]]$bytes)).ToString('B').ToUpper() }
        } catch { }
    }
    # 3) FancyZones treats the null GUID as "the default desktop" and syncs it on start.
    return $NullGuid
}

function Find-AppExe($app) {
    switch ($app) {
        'Discord' {
            $c = Get-ChildItem "$env:LOCALAPPDATA\Discord\app-*\Discord.exe" -ErrorAction SilentlyContinue | Sort-Object { [version]($_.Directory.Name -replace '^app-', '') } | Select-Object -Last 1
            if ($c) { return $c.FullName }
        }
        'Spotify' {
            if (Test-Path "$env:APPDATA\Spotify\Spotify.exe") { return "$env:APPDATA\Spotify\Spotify.exe" }
            $pkg = Get-AppxPackage -Name 'SpotifyAB.SpotifyMusic' -ErrorAction SilentlyContinue
            if ($pkg) { return (Join-Path $pkg.InstallLocation 'Spotify.exe') }
        }
        'Brave' {
            foreach ($p in @("$env:ProgramFiles\BraveSoftware\Brave-Browser\Application\brave.exe",
                             "${env:ProgramFiles(x86)}\BraveSoftware\Brave-Browser\Application\brave.exe",
                             "$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\Application\brave.exe")) {
                if (Test-Path $p) { return $p }
            }
        }
    }
    return $null
}

# ===========================================================================
# STEP 1 - Taskbar on the vertical monitor only
# ===========================================================================
function Invoke-Step1 {
    Write-Title 'Step 1 - Taskbar on the vertical monitor only'
    Write-Info 'What this does:'
    Write-Info '  a) lists both monitors and works out which one is vertical (height > width)'
    Write-Info '  b) makes the vertical monitor the MAIN display (the taskbar always lives on the main display)'
    Write-Info '  c) sets the registry value MMTaskbarEnabled=0 (= "Show my taskbar on all displays" off) and restarts Explorer'
    Write-Info 'Undo: -Undo restores the previous main display and the previous registry value.'
    Write-Host ''

    $haveModule = Install-DisplayConfigModule
    $mons = @(Get-Monitors)
    Show-Monitors $mons
    if ($mons.Count -lt 2) { Write-Warn2 "Only $($mons.Count) active monitor found. Connect/enable the second monitor and run -Step 1 again."; return }
    $vert = Resolve-VerticalMonitor $mons
    $script:VerticalMonitor = $vert
    $wide = $mons | Where-Object { $_.GdiName -ne $vert.GdiName } | Select-Object -First 1
    Write-Info "Ultrawide (gaming) monitor: $($wide.Name) $($wide.Width)x$($wide.Height)"

    # --- b) main display -------------------------------------------------
    Write-Host ''
    if ($vert.Primary) {
        Write-Ok 'The vertical monitor is already the main display.'
    } elseif ($haveModule -and $null -ne $vert.DisplayId) {
        Write-Info "Set-DisplayPrimary -DisplayId $($vert.DisplayId) will make '$($vert.Name)' the main display."
        Write-Info 'Effect: taskbar, Start menu and new windows default to that monitor. Games keep using their configured monitor.'
        Write-Info 'Easy to undo (Settings > System > Display, or -Undo).'
        if (Confirm-Action 'Make the vertical monitor the main display now?') {
            $prev = $mons | Where-Object { $_.Primary } | Select-Object -First 1
            $script:State.previousPrimaryDisplayId = $prev.DisplayId
            $script:State.previousPrimaryGdiName = $prev.GdiName
            Save-State $script:State
            try {
                Set-DisplayPrimary -DisplayId $vert.DisplayId
                Start-Sleep -Seconds 2
                $check = Get-Monitors | Where-Object { $_.GdiName -eq $vert.GdiName }
                if ($check.Primary) { Write-Ok 'Vertical monitor is now the main display.' }
                else { Write-Warn2 'Windows did not report the change.'; Write-Manual $script:MainDisplayClicks }
            } catch {
                Write-Warn2 "Set-DisplayPrimary failed: $($_.Exception.Message)"
                Write-Manual $script:MainDisplayClicks
            }
        } else {
            Write-Skip 'Main display unchanged.'; Write-Manual $script:MainDisplayClicks
        }
    } else {
        Write-Warn2 'Cannot change the main display from this script (DisplayConfig module unavailable).'
        Write-Manual $script:MainDisplayClicks
    }

    # --- c) taskbar on one display ----------------------------------------
    Write-Host ''
    $adv = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
    $cur = (Get-ItemProperty -Path $adv -Name MMTaskbarEnabled -ErrorAction SilentlyContinue).MMTaskbarEnabled
    if ($null -eq $cur) { $cur = 1 }   # Windows default: taskbar on all displays
    if ($cur -eq 0) {
        Write-Ok '"Show my taskbar on all displays" is already off.'
    } else {
        Write-Info 'Setting HKCU\...\Explorer\Advanced\MMTaskbarEnabled = 0, then restarting explorer.exe so the taskbar picks it up.'
        Write-Info 'Restarting Explorer closes open File Explorer windows (nothing else). Fully reversible.'
        if (Confirm-Action 'Turn off "Show my taskbar on all displays" and restart Explorer?') {
            $script:State.previousMMTaskbarEnabled = $cur
            Save-State $script:State
            Set-ItemProperty -Path $adv -Name MMTaskbarEnabled -Value 0 -Type DWord
            Restart-Explorer
            Write-Ok 'Taskbar now shows only on the main (vertical) display.'
        } else {
            Write-Skip 'Taskbar setting unchanged.'
            Write-Manual @('Settings > Personalization > Taskbar > Taskbar behaviors', 'Untick "Show my taskbar on all displays"')
        }
    }
}

$script:MainDisplayClicks = @(
    'Settings > System > Display',
    'Click "Identify" - a number appears on each physical screen; click the rectangle with the vertical monitor''s number',
    'Expand "Multiple displays" and tick "Make this my main display"'
)

function Restart-Explorer {
    Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 3
    if (-not (Get-Process -Name explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe }
}

# ===========================================================================
# STEP 2 - FancyZones layout on the vertical monitor
# ===========================================================================
function Invoke-Step2 {
    Write-Title 'Step 2 - FancyZones 40/20/40 layout on the vertical monitor'
    Write-Info 'What this does:'
    Write-Info '  a) installs Microsoft PowerToys via winget if it is missing (winget install --id Microsoft.PowerToys -e)'
    Write-Info '  b) backs up %LOCALAPPDATA%\Microsoft\PowerToys\FancyZones, then writes:'
    Write-Info '       custom-layouts.json   grid, 3 rows x 1 column, rows 40% / 20% / 40%, no spacing'
    Write-Info '       applied-layouts.json  that layout applied to the vertical monitor only'
    Write-Info '       settings.json         "Move newly created windows to their last known zone" = on, Shift+drag = on'
    Write-Info '       app-zone-history.json Discord -> zone 1 (top), Spotify -> zone 2 (middle), Brave -> zone 3 (bottom)'
    Write-Info '  c) restarts PowerToys'
    Write-Info 'Undo: -Undo restores the backup folder (and uninstalls PowerToys only if this script installed it).'
    Write-Host ''

    # --- a) PowerToys ------------------------------------------------------
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        Write-Warn2 'winget is not available. Install "App Installer" from the Microsoft Store, then rerun -Step 2.'; return
    }
    if (Test-WingetPackage 'Microsoft.PowerToys') {
        Write-Ok 'Microsoft PowerToys is already installed.'
    } else {
        Write-Info 'PowerToys is not installed. winget will download the official installer from Microsoft (UAC prompt possible).'
        if (-not (Confirm-Action 'Install Microsoft PowerToys now?')) { Write-Skip 'Cannot continue step 2 without PowerToys.'; return }
        Invoke-Native { winget install --id Microsoft.PowerToys -e --source winget --accept-package-agreements --accept-source-agreements }
        if (-not (Test-WingetPackage 'Microsoft.PowerToys')) { Write-Warn2 'winget did not report a successful install. Check its output above.'; return }
        $script:State.powerToysInstalledByUs = $true
        Save-State $script:State
        Write-Ok 'PowerToys installed.'
    }
    if (-not (Test-Path $FzDir)) {
        Write-Info 'First run: starting PowerToys once so it creates its settings folder...'
        Start-PowerToys
        $t = 0; while (-not (Test-Path $FzDir) -and $t -lt 30) { Start-Sleep -Seconds 1; $t++ }
        if (-not (Test-Path $FzDir)) { New-Item -ItemType Directory -Path $FzDir -Force | Out-Null }
    }

    # --- identify vertical monitor in PowerToys' terms ----------------------
    if (-not $script:VerticalMonitor) {
        $mons = @(Get-Monitors)
        Show-Monitors $mons
        $script:VerticalMonitor = Resolve-VerticalMonitor $mons
    }
    $vm = $script:VerticalMonitor
    if (-not $vm.Monitor) { Write-Warn2 'Could not read the monitor hardware id; the layout will be created but you must apply it in the editor (see below).' }
    Write-Info "FancyZones device id for the vertical monitor: monitor='$($vm.Monitor)' instance='$($vm.MonitorInstance)' number=$($vm.Number)"
    Write-Info ("Zone sizes on {0}x{1}: Discord {0}x{2}, Spotify {0}x{3}, Brave {0}x{4}" -f $vm.Width, $vm.Height, [int]($vm.Height * 0.4), [int]($vm.Height * 0.2), [int]($vm.Height * 0.4))
    Write-Host ''
    if (-not (Confirm-Action 'Back up the FancyZones folder and write the layout files now?')) { Write-Skip 'FancyZones files unchanged.'; return }

    Stop-PowerToys

    # backup (kept forever; -Undo copies it back)
    $backup = Join-Path $PtRoot ("FancyZones.backup-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    Copy-Item -Path $FzDir -Destination $backup -Recurse -Force
    if (-not $script:State.fancyZonesBackup) { $script:State.fancyZonesBackup = $backup; Save-State $script:State }
    Write-Ok "Backup: $backup"

    # custom-layouts.json
    $clPath = Join-Path $FzDir 'custom-layouts.json'
    $cl = Read-JsonFile $clPath ([pscustomobject]@{ 'custom-layouts' = @() })
    $layout = @"
{
  "uuid": "$LayoutUuid",
  "name": "$LayoutName",
  "type": "grid",
  "info": {
    "rows": 3,
    "columns": 1,
    "rows-percentage": [4000, 2000, 4000],
    "columns-percentage": [10000],
    "cell-child-map": [[0], [1], [2]],
    "show-spacing": false,
    "spacing": 0,
    "sensitivity-radius": 20
  }
}
"@ | ConvertFrom-Json
    $others = @(Get-Prop $cl 'custom-layouts' @() | Where-Object { $_.uuid -ne $LayoutUuid })
    $cl = [pscustomobject]@{ 'custom-layouts' = @($others + @($layout)) }
    Write-JsonFile $clPath $cl
    Write-Ok "custom-layouts.json: layout '$LayoutName' written."

    # applied-layouts.json
    $alPath = Join-Path $FzDir 'applied-layouts.json'
    $al = Read-JsonFile $alPath ([pscustomobject]@{ 'applied-layouts' = @() })
    $vd = Get-CurrentVirtualDesktopGuid $al
    $applied = [ordered]@{ uuid = $LayoutUuid; type = 'custom'; 'show-spacing' = $false; spacing = 0; 'zone-count' = 3; 'sensitivity-radius' = 20 }
    $entries = @(Get-Prop $al 'applied-layouts' @())
    $matched = $false
    foreach ($e in $entries) {
        $d = Get-Prop $e 'device' $null
        if ($d -and (Get-Prop $d 'monitor' '') -eq $vm.Monitor -and (Get-Prop $d 'monitor-instance' '') -eq $vm.MonitorInstance) {
            $e.'applied-layout' = [pscustomobject]$applied; $matched = $true
        }
    }
    if (-not $matched) {
        $device = [ordered]@{ monitor = $vm.Monitor; 'monitor-instance' = $vm.MonitorInstance; 'monitor-number' = $vm.Number; 'serial-number' = ''; 'virtual-desktop' = $vd }
        $entries += [pscustomobject]@{ device = [pscustomobject]$device; 'applied-layout' = [pscustomobject]$applied }
    }
    Write-JsonFile $alPath ([pscustomobject]@{ 'applied-layouts' = @($entries) })
    Write-Ok "applied-layouts.json: layout applied to $($vm.Monitor)#$($vm.MonitorInstance) (virtual desktop $vd)."

    # FancyZones settings.json
    $fsPath = Join-Path $FzDir 'settings.json'
    $fs = Read-JsonFile $fsPath ([pscustomobject]@{ name = 'FancyZones'; version = '1.0'; properties = [pscustomobject]@{} })
    if (-not $fs.PSObject.Properties['properties']) { $fs | Add-Member -NotePropertyName properties -NotePropertyValue ([pscustomobject]@{}) }
    $want = @{
        'fancyzones_appLastZone_moveWindows'            = $true    # Move newly created windows to their last known zone
        'fancyzones_shiftDrag'                          = $true    # Hold Shift to activate zones while dragging
        'fancyzones_openWindowOnActiveMonitor'          = $false   # do not pull new windows to the active monitor
        'fancyzones_displayOrWorkAreaChange_moveWindows' = $true   # keep windows in zones when the display setup changes
    }
    foreach ($k in $want.Keys) {
        $v = [pscustomobject]@{ value = $want[$k] }
        if ($fs.properties.PSObject.Properties[$k]) { $fs.properties.$k = $v } else { $fs.properties | Add-Member -NotePropertyName $k -NotePropertyValue $v }
    }
    Write-JsonFile $fsPath $fs
    Write-Ok 'settings.json: last-known-zone = on, Shift+drag = on.'

    # make sure the FancyZones module itself is enabled
    $gsPath = Join-Path $PtRoot 'settings.json'
    $gs = Read-JsonFile $gsPath $null
    if ($gs -and $gs.PSObject.Properties['enabled']) {
        if ($gs.enabled.PSObject.Properties['FancyZones']) { $gs.enabled.FancyZones = $true } else { $gs.enabled | Add-Member -NotePropertyName FancyZones -NotePropertyValue $true }
        Write-JsonFile $gsPath $gs
    }

    # app-zone-history.json (so the first launch already lands in the right zone)
    $ahPath = Join-Path $FzDir 'app-zone-history.json'
    $ah = Read-JsonFile $ahPath ([pscustomobject]@{ 'app-zone-history' = @() })
    $hist = @(Get-Prop $ah 'app-zone-history' @())
    $zoneFor = [ordered]@{ Discord = 0; Spotify = 1; Brave = 2 }
    foreach ($app in $zoneFor.Keys) {
        $exe = Find-AppExe $app
        if (-not $exe) { Write-Warn2 "$app executable not found - snap it once with Shift+drag and FancyZones will remember it."; continue }
        $hist = @($hist | Where-Object { $_.'app-path' -ne $exe })
        $hist += [pscustomobject]@{
            'app-path' = $exe
            history    = @([pscustomobject]@{
                'zone-index-set' = @($zoneFor[$app])
                device           = [pscustomobject]([ordered]@{ monitor = $vm.Monitor; 'monitor-instance' = $vm.MonitorInstance; 'monitor-number' = $vm.Number; 'serial-number' = ''; 'virtual-desktop' = $vd })
                'zoneset-uuid'   = $LayoutUuid
            })
        }
        Write-Ok "$app -> zone $($zoneFor[$app] + 1)  ($exe)"
    }
    Write-JsonFile $ahPath ([pscustomobject]@{ 'app-zone-history' = @($hist) })

    Start-PowerToys
    Write-Host ''
    Write-Info 'Check it: press Win+Shift+` (backtick) to open the FancyZones editor. Select the vertical monitor at the top;'
    Write-Info "'$LayoutName' should be highlighted. If it is not, click it once there - that is all the editor fallback needs."
    Write-Info 'Note: Discord and Store-Spotify change their .exe folder on every update, so after an app update'
    Write-Info 'Shift+drag that window into its zone once and FancyZones remembers the new path.'
}

# ===========================================================================
# STEP 3 - Spotify Miniplayer
# ===========================================================================
function Invoke-Step3 {
    Write-Title 'Step 3 - Spotify smaller than its minimum window size'
    Write-Info 'What this does: reads your Spotify version and tells you how to open the built-in Miniplayer.'
    Write-Info 'It changes nothing unless you say yes to the optional Rainmeter install at the end.'
    Write-Host ''

    $exe = Find-AppExe 'Spotify'
    $ver = $null; $kind = 'not found'
    if ($exe -and (Test-Path $exe)) {
        $pkg = Get-AppxPackage -Name 'SpotifyAB.SpotifyMusic' -ErrorAction SilentlyContinue
        if ($exe -like "$env:APPDATA*") { $kind = 'desktop installer (spotify.com)'; $ver = (Get-Item $exe).VersionInfo.FileVersion }
        elseif ($pkg) { $kind = 'Microsoft Store'; $ver = "$($pkg.Version)" }
    }
    Write-Info "Spotify install: $kind"
    if ($ver) { Write-Info "Spotify version: $ver" }

    $vm = $script:VerticalMonitor
    if ($vm) { Write-Info ("The middle zone is {0} x {1} px. Spotify's main window enforces a minimum height taller than that, so the main window would spill into the Brave zone." -f $vm.Width, [int]($vm.Height * 0.2)) }
    Write-Host ''
    $hasMini = $false
    if ($ver) { try { $hasMini = ([version]([regex]::Match($ver, '^\d+(\.\d+){1,3}').Value)) -ge [version]'1.2.26' } catch { } }
    if ($hasMini) { Write-Ok 'This version is new enough for the built-in Miniplayer (desktop 1.2.26+, 2024 or later).' }
    elseif ($ver) { Write-Warn2 'This version is older than the Miniplayer rollout. Update Spotify first (it updates itself on restart, or via winget upgrade Spotify.Spotify).' }
    Write-Info 'The Miniplayer requires Spotify Premium. On a free account the button is simply not shown.'
    Write-Info 'How to open it:'
    Write-Info '  1. Play something in Spotify.'
    Write-Info '  2. In the bottom-right player bar, between the volume slider and the full-screen button, click the Miniplayer icon'
    Write-Info '     (a small square inside a larger outlined square).'
    Write-Info '  3. A small always-resizable window opens. Shift+drag it into the middle zone once; FancyZones remembers it.'
    Write-Info '  Tip: the Miniplayer shares Spotify.exe with the main window, so keep the main window on the ultrawide or minimized.'
    Write-Host ''
    Write-Info 'If the Miniplayer is not available (free account / icon missing), the lightest alternative is Rainmeter with a'
    Write-Info 'Spotify "now playing" skin. Rainmeter itself is small (winget install Rainmeter.Rainmeter), but most Spotify skins'
    Write-Info 'additionally need the WebNowPlaying plugin plus its Spotify adapter, which is more moving parts than the Miniplayer.'
    if (Confirm-Action 'Install Rainmeter now (skins are chosen by you afterwards)?') {
        if (Test-WingetPackage 'Rainmeter.Rainmeter') { Write-Ok 'Rainmeter already installed.' }
        else {
            Invoke-Native { winget install --id Rainmeter.Rainmeter -e --source winget --accept-package-agreements --accept-source-agreements }
            if (Test-WingetPackage 'Rainmeter.Rainmeter') { $script:State.rainmeterInstalledByUs = $true; Save-State $script:State; Write-Ok 'Rainmeter installed.' }
        }
        Write-Info 'Next: open Rainmeter > Manage > "Get more skins online" and pick a Spotify/WebNowPlaying skin; place it over the middle zone.'
    } else {
        Write-Skip 'Rainmeter not installed. Use the Spotify Miniplayer.'
    }
}

# ===========================================================================
# STEP 4 - Startup
# ===========================================================================
function Get-ExistingAutostart($app) {
    $hits = @()
    foreach ($k in @('HKCU:\Software\Microsoft\Windows\CurrentVersion\Run', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run')) {
        $p = Get-ItemProperty -Path $k -ErrorAction SilentlyContinue
        if ($p) { foreach ($n in $p.PSObject.Properties.Name) { if ($n -like "PS*") { continue }; if ("$n $($p.$n)" -match $app) { $hits += "$k\$n" } } }
    }
    $startup = [Environment]::GetFolderPath('Startup')
    Get-ChildItem $startup -Filter '*.lnk' -ErrorAction SilentlyContinue | Where-Object { $_.BaseName -match $app } | ForEach-Object { $hits += $_.FullName }
    if ($app -eq 'Spotify') {
        # Microsoft Store Spotify registers a StartupTask; State 2 = enabled
        $task = Get-ChildItem 'HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\SpotifyAB.SpotifyMusic*' -Recurse -ErrorAction SilentlyContinue |
            Where-Object { (Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue).State -eq 2 }
        if ($task) { $hits += 'Store startup task (Settings > Apps > Startup > Spotify)' }
    }
    return $hits
}

function New-StartupShortcut($name, $target, $arguments) {
    $startup = [Environment]::GetFolderPath('Startup')
    $path = Join-Path $startup "$name (DualMonitorSetup).lnk"
    $ws = New-Object -ComObject WScript.Shell
    $s = $ws.CreateShortcut($path)
    $s.TargetPath = $target
    if ($arguments) { $s.Arguments = $arguments }
    $s.WorkingDirectory = Split-Path $target
    $s.Save()
    return $path
}

function Invoke-Step4 {
    Write-Title 'Step 4 - Launch Discord, Spotify and Brave at sign-in'
    Write-Info 'What this does: puts a shortcut for each app into your Startup folder'
    Write-Info "  ($([Environment]::GetFolderPath('Startup')))"
    Write-Info 'Apps that already auto-start through their own setting are left alone to avoid double launches.'
    Write-Info 'FancyZones then moves each window to its last known zone as it opens (Step 2 setting).'
    Write-Info 'Undo: -Undo deletes the shortcuts this script created.'
    Write-Host ''

    $plan = @(
        @{ Name = 'Discord'; Exe = (Find-AppExe 'Discord'); Target = "$env:LOCALAPPDATA\Discord\Update.exe"; Args = '--processStart Discord.exe'
           Note = 'Discord: User Settings > Windows Settings > turn "Start Minimized" OFF, otherwise it opens to the tray and never reaches its zone.' }
        @{ Name = 'Spotify'; Exe = (Find-AppExe 'Spotify'); Target = $null; Args = $null
           Note = 'Spotify: Settings > Startup and window behaviour > "Open Spotify automatically after you log into the computer" = No (the shortcut does it) or Yes (not Minimized).' }
        @{ Name = 'Brave';   Exe = (Find-AppExe 'Brave');   Target = (Find-AppExe 'Brave'); Args = $null
           Note = 'Brave: brave://settings/getStarted > "Continue where you left off" keeps your tabs.' }
    )
    foreach ($p in $plan) {
        Write-Host ''
        if (-not $p.Exe) { Write-Warn2 "$($p.Name) is not installed (or not where expected). Skipped."; continue }
        $existing = Get-ExistingAutostart $p.Name
        if ($existing) {
            Write-Ok "$($p.Name) already starts with Windows:"; $existing | ForEach-Object { Write-Info "    $_" }
            Write-Info "  $($p.Note)"
            continue
        }
        $target = $p.Target; $arguments = $p.Args
        if ($p.Name -eq 'Spotify') {
            if ($p.Exe -like "$env:APPDATA*") { $target = $p.Exe }
            else { $target = "$env:WINDIR\explorer.exe"; $arguments = 'shell:AppsFolder\SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify' }
        }
        if ($p.Name -eq 'Discord' -and -not (Test-Path $target)) { $target = $p.Exe; $arguments = $null }
        Write-Info "Shortcut: `"$target`" $arguments"
        if (Confirm-Action "Add $($p.Name) to Startup?") {
            $lnk = New-StartupShortcut $p.Name $target $arguments
            $script:State.startupShortcuts = @($script:State.startupShortcuts) + @($lnk)
            Save-State $script:State
            Write-Ok "Created $lnk"
            Write-Info "  $($p.Note)"
        } else { Write-Skip "$($p.Name) not added." }
    }
    Write-Host ''
    Write-Info 'Startup apps can also be toggled in Settings > Apps > Startup.'
}

# ===========================================================================
# STATUS / UNDO
# ===========================================================================
function Invoke-Status {
    Write-Title 'Status'
    Show-Monitors (Get-Monitors)
    $cur = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name MMTaskbarEnabled -ErrorAction SilentlyContinue).MMTaskbarEnabled
    Write-Info ("Show my taskbar on all displays: {0}" -f $(if ($cur -eq 0) { 'OFF' } else { 'ON (default)' }))
    Write-Info ("PowerToys: {0}" -f $(if (Get-PowerToysExe) { Get-PowerToysExe } else { 'not installed' }))
    if (Test-Path (Join-Path $FzDir 'custom-layouts.json')) {
        $cl = Read-JsonFile (Join-Path $FzDir 'custom-layouts.json') $null
        $has = @(Get-Prop $cl 'custom-layouts' @() | Where-Object { $_.uuid -eq $LayoutUuid }).Count -gt 0
        Write-Info ("FancyZones custom layout present: {0}" -f $has)
    }
    foreach ($a in 'Discord', 'Spotify', 'Brave') { Write-Info ("{0} autostart: {1}" -f $a, ((Get-ExistingAutostart $a) -join '; ')) }
    Write-Info "State file: $StateFile"
    if (Test-Path $StateFile) { Get-Content $StateFile | ForEach-Object { Write-Info "  $_" } }
}

function Invoke-Undo {
    Write-Title 'Undo'
    $s = $script:State
    if (-not (Test-Path $StateFile)) { Write-Warn2 'No state file found; nothing recorded to undo.'; return }

    if ($null -ne $s.previousPrimaryDisplayId -and (Get-Module -ListAvailable DisplayConfig)) {
        if (Confirm-Action "Restore main display to display id $($s.previousPrimaryDisplayId) ($($s.previousPrimaryGdiName))?") {
            Import-Module DisplayConfig; Set-DisplayPrimary -DisplayId $s.previousPrimaryDisplayId; $s.previousPrimaryDisplayId = $null; Save-State $s; Write-Ok 'Main display restored.'
        }
    } elseif ($null -ne $s.previousPrimaryDisplayId) { Write-Manual $script:MainDisplayClicks }

    if ($null -ne $s.previousMMTaskbarEnabled) {
        if (Confirm-Action "Restore MMTaskbarEnabled=$($s.previousMMTaskbarEnabled) (taskbar on all displays) and restart Explorer?") {
            Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name MMTaskbarEnabled -Value ([int]$s.previousMMTaskbarEnabled) -Type DWord
            Restart-Explorer; $s.previousMMTaskbarEnabled = $null; Save-State $s; Write-Ok 'Taskbar setting restored.'
        }
    }

    if ($s.fancyZonesBackup -and (Test-Path $s.fancyZonesBackup)) {
        if (Confirm-Action "Restore FancyZones files from $($s.fancyZonesBackup)?") {
            Stop-PowerToys
            Remove-Item $FzDir -Recurse -Force -ErrorAction SilentlyContinue
            Copy-Item $s.fancyZonesBackup $FzDir -Recurse -Force
            Start-PowerToys; $s.fancyZonesBackup = $null; Save-State $s; Write-Ok 'FancyZones files restored.'
        }
    }

    foreach ($lnk in @($s.startupShortcuts)) {
        if ($lnk -and (Test-Path $lnk)) { Remove-Item $lnk -Force; Write-Ok "Removed $lnk" }
    }
    $s.startupShortcuts = @(); Save-State $s

    if ($s.powerToysInstalledByUs -and (Confirm-Action 'This script installed PowerToys. Uninstall it (winget uninstall Microsoft.PowerToys)?')) {
        Stop-PowerToys; Invoke-Native { winget uninstall --id Microsoft.PowerToys -e }; $s.powerToysInstalledByUs = $false; Save-State $s
    }
    if ($s.rainmeterInstalledByUs -and (Confirm-Action 'This script installed Rainmeter. Uninstall it?')) {
        Invoke-Native { winget uninstall --id Rainmeter.Rainmeter -e }; $s.rainmeterInstalledByUs = $false; Save-State $s
    }
    if ($s.displayConfigInstalledByUs -and (Confirm-Action 'This script installed the DisplayConfig module. Remove it?')) {
        Remove-Module DisplayConfig -ErrorAction SilentlyContinue; Uninstall-Module DisplayConfig -AllVersions -Force; $s.displayConfigInstalledByUs = $false; Save-State $s
    }
    Write-Ok 'Undo finished.'
}

# ===========================================================================
# Main
# ===========================================================================
$script:State = Get-State
$script:VerticalMonitor = $null

if ($Status) { Invoke-Status; return }
if ($Undo)   { Invoke-Undo;   return }

Write-Host ''
Write-Host 'Dual-monitor setup: ultrawide for games, vertical monitor for Discord / Spotify / Brave.' -ForegroundColor Cyan
Write-Host 'Each step explains itself and asks before changing anything. Ctrl+C aborts at any prompt.' -ForegroundColor Cyan

foreach ($n in ($Step | Sort-Object -Unique)) {
    switch ($n) {
        1 { Invoke-Step1 }
        2 { Invoke-Step2 }
        3 { Invoke-Step3 }
        4 { Invoke-Step4 }
    }
}

Write-Title 'Done'
Write-Info "Everything this run changed is recorded in $StateFile"
Write-Info 'Undo all of it with:  .\Setup-DualMonitor.ps1 -Undo'
Write-Info 'Check the result with: .\Setup-DualMonitor.ps1 -Status'
