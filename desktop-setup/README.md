# Dual-monitor setup (ultrawide for games, vertical for Discord / Spotify / Brave)

`Setup-DualMonitor.ps1` configures Windows 11 for two monitors: the ultrawide
stays a clean gaming screen, the vertical monitor gets the taskbar and a
three-zone FancyZones layout (Discord 40 % / Spotify 20 % / Brave 40 %).

The script is interactive. Every step prints what it is about to do, then
asks `[y/n]` before changing anything. Nothing needs administrator rights
(winget may show its own UAC prompt when it installs PowerToys).

## Run it

```powershell
# in a normal PowerShell window, from this folder
Set-ExecutionPolicy -Scope Process Bypass
.\Setup-DualMonitor.ps1            # all four steps, in order
.\Setup-DualMonitor.ps1 -Step 2    # just the FancyZones step
.\Setup-DualMonitor.ps1 -Status    # look, don't touch
.\Setup-DualMonitor.ps1 -Undo      # reverse everything the script recorded
```

Works in Windows PowerShell 5.1 and PowerShell 7.

## What each step does

### Step 1 – Taskbar on the vertical monitor only

1. Installs the `DisplayConfig` PowerShell module (PowerShell Gallery, user
   scope, asks first). It lists both monitors with their hardware id, desktop
   resolution, rotation and primary flag. The monitor whose height is larger
   than its width is picked as the vertical one; if that is ambiguous you
   choose from a list.
2. `Set-DisplayPrimary -DisplayId <vertical>` makes it the main display. The
   taskbar, Start menu and notifications always live on the main display.
   The module uses the modern CCD display API, which avoids the known
   Windows 11 24H2 problem with the older `ChangeDisplaySettingsEx` call.
3. Sets `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\MMTaskbarEnabled = 0`
   ("Show my taskbar on all displays" off) and restarts Explorer.

If the module cannot be installed or the API call fails, the script prints the
click path instead:

* **Main display:** Settings > System > Display > click **Identify**, click the
  rectangle whose number appeared on the vertical screen > expand
  **Multiple displays** > tick **Make this my main display**.
* **Taskbar:** Settings > Personalization > Taskbar > **Taskbar behaviors** >
  untick **Show my taskbar on all displays**.

### Step 2 – FancyZones layout on the vertical monitor

1. `winget install --id Microsoft.PowerToys -e` if PowerToys is missing.
2. Stops PowerToys, backs up `%LOCALAPPDATA%\Microsoft\PowerToys\FancyZones`
   to `FancyZones.backup-<timestamp>` next to it, then writes:

   | File | Change |
   |------|--------|
   | `custom-layouts.json` | grid layout `Vertical: Discord 40 / Spotify 20 / Brave 40`: 3 rows × 1 column, rows 40 / 20 / 40 %, no spacing, fixed uuid `{7D3C9B4A-0F2E-4F7B-9C1D-5A6B7C8D9E01}` so re-runs replace instead of duplicate |
   | `applied-layouts.json` | that layout applied to the vertical monitor's device id (`monitor` + `monitor-instance` + `monitor-number`, as PowerToys derives them from `EnumDisplayDevices`). Serial number is left empty so PowerToys falls back to id matching; the virtual-desktop GUID is reused from an existing entry, else read from the registry, else the null GUID that FancyZones syncs on start. |
   | `FancyZones\settings.json` | `fancyzones_appLastZone_moveWindows = true` (Move newly created windows to their last known zone), `fancyzones_shiftDrag = true`, `fancyzones_openWindowOnActiveMonitor = false`, `fancyzones_displayOrWorkAreaChange_moveWindows = true` |
   | `app-zone-history.json` | Discord → zone 1 (top), Spotify → zone 2 (middle), Brave → zone 3 (bottom), keyed by each app's `.exe` path |
   | `..\PowerToys\settings.json` | makes sure the FancyZones module is enabled |

3. Starts PowerToys again.

Check it with **Win + Shift + `** (backtick): the FancyZones editor opens;
select the vertical monitor at the top and the custom layout should be
highlighted. If it is not, click it once there. That editor click is the only
fallback needed if the device id written by the script does not match.

Caveat: Discord (`app-1.0.90xx\Discord.exe`) and Store Spotify change their
executable folder on every update. After an app update, Shift + drag that window
into its zone once and FancyZones remembers the new path.

### Step 3 – Spotify smaller than its minimum window size

Reports the Spotify install type (Store or spotify.com installer) and version,
and explains the built-in **Miniplayer**: play something, then click the
Miniplayer icon in the bottom-right player bar between the volume slider and
the full-screen button (a small square inside an outlined square). It shipped
in the 1.2.26-era desktop builds in 2024 and **requires Spotify Premium**; on a
free account the icon is simply absent. Shift + drag the Miniplayer window into
the middle zone once.

Only if you answer **y** does it install Rainmeter (`winget install Rainmeter.Rainmeter`).
Most Spotify Rainmeter skins additionally need the WebNowPlaying plugin plus
its Spotify adapter, so the Miniplayer is the lighter option when available.

### Step 4 – Startup

Puts a shortcut per app in `shell:startup`
(`%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup`), named
`<App> (DualMonitorSetup).lnk`:

* Discord: `%LOCALAPPDATA%\Discord\Update.exe --processStart Discord.exe`
* Spotify: `Spotify.exe`, or `explorer.exe shell:AppsFolder\SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify` for the Store version
* Brave: `brave.exe`

Apps that already auto-start (a `Run` registry entry, an existing Startup
shortcut, or the Store startup task) are left alone so nothing launches twice.
In-app settings that matter: Discord > User Settings > Windows Settings >
**Start Minimized** off; Spotify > Settings > Startup and window behaviour >
**Open Spotify automatically** = Yes or No (not *Minimized*). A window that
starts minimized never reaches its zone.

## Undo

Everything the script changes is recorded in
`%LOCALAPPDATA%\DualMonitorSetup\state.json`; `-Undo` walks that list and asks
before each reversal.

| Change | Undo |
|--------|------|
| Main display | `-Undo` restores the previous display id, or Settings > System > Display > select the ultrawide > **Make this my main display** |
| Taskbar on one display | `-Undo` restores `MMTaskbarEnabled` and restarts Explorer, or re-tick **Show my taskbar on all displays** |
| FancyZones files | `-Undo` stops PowerToys, copies the `FancyZones.backup-<timestamp>` folder back and restarts PowerToys |
| PowerToys / Rainmeter / DisplayConfig module | removed by `-Undo` only when this script installed them (`winget uninstall`, `Uninstall-Module`) |
| Startup shortcuts | `-Undo` deletes the `* (DualMonitorSetup).lnk` files; or Settings > Apps > Startup |
