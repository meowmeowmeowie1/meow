# Go Tile the Sea · بلط البحر

A satirical cozy simulator built from the game design document. In the Gulf, when
your boss is done with you he says **"go tile the sea"** (روح بلط البحر): go do
something impossible. You took it literally. You are a tiler. Your job is the
sea. The sea does not cooperate.

This folder is a complete **Godot 4.4** project: the prototype milestone from the
design doc plus the systems that sit on top of it (contracts, economy,
upgrades, automation, five seas, story beats, two languages, Steam hooks).

## What is in the build

| System | Status |
| --- | --- |
| First-person tiler: walk on sand and tiles, swim, climb out | Done |
| Grid cells with states: empty → placed → drying → set | Done |
| Waves that sweep the grid and take every tile that is not dry | Done |
| Cement drying as the core tension, heat multiplier per sea | Done |
| Tides that open and close the deep half of the grid | Done |
| Rare events: storm, whale under your tiles, ship through your work | Done |
| Contracts with odd clients, pay per m², pattern bonus, lost-tile fine | Done |
| Economy and supplier shop: boat, fast dryer, breakwaters, tile lifter, workers, auto ship | Done |
| Automation phase: hired workers and a tiling ship work the contract area | Done |
| Five seas: Neighbors' Pool, Khobar Beach, Arabian Gulf, Red Sea (coral), endless Ocean | Done |
| Boss messages that go from angry to proud, beachgoer banter | Done |
| Ending ("they want a sea, go dig one") and endless post-game | Done |
| Satisfying top-down shot at the end of every contract | Done |
| Arabic (Gulf dialect) and English, RTL layout, bundled Noto fonts | Done |
| Four tile patterns (Classic, Najdi, Hijazi, Gulf stripes) | Done |
| Save/load, settings, pause, main menu | Done |
| Procedural placeholder sound effects | Done |
| Steamworks bridge (achievements, stats) via GodotSteam | Done, extension not bundled |
| Export presets for Windows and Linux, CI that builds both | Done |
| Music, final art, real water shader polish, co-op | Not started (out of scope for v1 per the doc) |

## Run it

1. Download Godot **4.4.1** (standard build) from https://godotengine.org/download.
2. Open Godot, click **Import**, pick `GoTileTheSea/project.godot`.
3. Press **F5**. The first open imports the fonts and sounds, which takes a moment.

Controls: WASD move, mouse look, Space jump (also climbs out of the water),
**left click** place tile, **right click** cement it, **E** refill tiles at the
pallet, **1-4** pattern, **B** drop a breakwater (after buying them),
**Shift + click** lay a row (after buying the tile lifter), **Tab** supplier,
**Esc** pause. Language toggles from the main menu or the pause menu.

Builds: every push that touches this folder runs
`.github/workflows/go-tile-the-sea.yml`, which exports Windows and Linux
binaries as workflow artifacts. You can also export from the editor with
**Project → Export** using the two presets in `export_presets.cfg`.

## Project layout

```
project.godot              engine settings, autoloads
scenes/main_menu.tscn      title screen (UI built in code)
scenes/game.tscn           one sea (world built in code)
scripts/autoload/loc.gd    all strings, en + ar, theme with Arabic fallback font
scripts/autoload/game.gd   money, progress, upgrades, save/load, input map
scripts/autoload/sfx.gd    sound pool + ambient loops
scripts/autoload/steam_bridge.gd  GodotSteam wrapper, safe when absent
scripts/data/seas.gd       the five seas, their contracts and shapes
scripts/data/upgrades.gd   the supplier catalogue and prices
scripts/world/tile_grid.gd cell states, drying, waves hitting cells, breakwaters
scripts/world/game_world.gd waves, tide, events, contracts, cinematic, workers
scripts/world/worker.gd    hired worker / auto ship behaviour
scripts/player/player.gd   first-person controller, aiming, swimming
scripts/ui/hud.gd          HUD, toasts, intro / pause / shop / summary / ending
scripts/ui/main_menu.gd    title screen
assets/shaders/water.gdshader  low-poly water with the travelling crest
assets/fonts               Noto Sans + Noto Sans Arabic (OFL licence included)
assets/audio               generated placeholder WAVs
steam/                     SteamPipe scripts and the achievement list
export_presets.cfg         Windows + Linux presets
steam_appid.txt            480 = Valve's test app; replace with your App ID
```

Tuning lives in `scripts/data/seas.gd` (wave period, dry time, tide, event
chances, contract shapes and pay) and `scripts/data/upgrades.gd` (prices).

## Putting it on Steam

The order below follows the production plan in the design doc.

### 1. Playtest the prototype first

The doc's first gate: if placing tiles against the wave is not fun with zero
decoration, fix that before anything else. Put the build in front of five
people. Watch where they stop smiling. Tune `wave_period`, `dry_time` and
contract sizes in `seas.gd`.

### 2. Steamworks account and App ID

1. Create a Steamworks partner account at https://partner.steamgames.com and
   complete the tax and bank forms. This takes a few days to be approved.
2. Pay the **Steam Direct fee (USD 100)** for one app. It is refunded once the
   game earns USD 1,000.
3. Steam creates an **App ID**. Put it in `steam_appid.txt` (replace `480`).
   Note the two **Depot IDs** Steam creates for you (make one for Windows and
   one for Linux under *SteamPipe → Depots*).

### 3. Install GodotSteam

Steam integration is through the GodotSteam GDExtension. It is not bundled.

1. Download the GDExtension release for Godot 4.4 from https://godotsteam.com/.
2. Extract it so you get `GoTileTheSea/addons/godotsteam/` containing the
   `.gdextension` file and the platform binaries (`steam_api64.dll`,
   `libsteam_api.so`, and the godotsteam libraries).
3. Open the project once in the editor so it registers the extension. The game
   logs `[Steam] Initialized for app ...` on launch when it works.
4. Steam must be running on the machine for the overlay and achievements to
   work during development.

`scripts/autoload/steam_bridge.gd` calls Steam only through `call()`, so the
project runs with or without the extension.

### 4. Achievements

Create the ten achievements in *Steamworks → Stats & Achievements* using the API
names in `steam/achievements.csv`. The display names and descriptions in that
file are already written in both languages. Upload a 64x64 icon per
achievement (locked and unlocked versions). Publish the Steamworks changes.

### 5. Store page and marketing

The doc says: open the Steam page and publish the first clip in the same week,
because the needle-in-a-haystack clones appeared within days.

Required store assets (PNG or JPG unless noted):

| Asset | Size |
| --- | --- |
| Header capsule | 920 x 430 |
| Small capsule | 462 x 174 |
| Main capsule | 1232 x 706 |
| Vertical capsule | 748 x 896 |
| Library capsule | 600 x 900 |
| Library hero | 3840 x 1240 |
| Library logo | 1280 x 720, transparent PNG |
| Screenshots | at least 5, 1920 x 1080 |
| Trailer | 1920 x 1080, MP4, under 1 minute is best |
| Client icon | 32 x 32 JPG and 16 x 16 ICO |

Write the description in English and Arabic (Steam supports Arabic store text).
Tags: Simulation, Casual, Relaxing, Comedy, Building, First-Person, Singleplayer.
Price per the doc: USD 5-8 (Steam will suggest regional prices).

Set the page to **Coming Soon** as early as possible so it collects wishlists,
then post the 15-second clip (the wave taking the tiles, the proverb on
screen) to TikTok and X.

### 6. Upload a build with SteamPipe

1. Export the game (the CI artifact or **Project → Export**) so you have
   `build/windows/GoTileTheSea.exe` and `build/linux/GoTileTheSea.x86_64`.
   With GodotSteam installed, the Steam API libraries end up next to the
   executable automatically.
2. Install the Steamworks SDK and find `steamcmd`.
3. Edit `steam/app_build.vdf`, `steam/depot_windows.vdf` and
   `steam/depot_linux.vdf`: put in your App ID and depot IDs.
4. Run:

   ```
   steamcmd +login YOUR_STEAM_ACCOUNT +run_app_build /absolute/path/GoTileTheSea/steam/app_build.vdf +quit
   ```

5. In Steamworks → *SteamPipe → Builds*, set the uploaded build live on the
   `default` branch.
6. Under *Installation → General Installation*, add launch options:
   `GoTileTheSea.exe` for Windows and `GoTileTheSea.x86_64` for Linux
   (SteamOS + Linux).

### 7. Demo for Steam Next Fest

Steam Next Fest is the doc's biggest visibility bet. Register for the next
edition from the Steamworks dashboard. A demo is a separate app: request a
**demo App ID**, upload a build with the first two seas (set `SeaData.count()`
or gate `advance_sea()` at index 2) and link it from the main page.

### 8. Review and release

1. Submit the **store page for review** (2-5 business days).
2. Submit the **build for review** from the *Release* tab. Steam runs it on
   Windows; make sure the game launches with Steam running and the overlay
   shows (Shift+Tab).
3. Pick a release date at least two weeks after review approval. Fill in the
   Steam Deck compatibility questionnaire if you want a Verified badge; the
   game already supports gamepad-free mouse and keyboard, so add controller
   bindings before that.
4. On release day press the green button. Patches go through the same
   SteamPipe upload and "set live" flow.

### Open questions from the design doc

- Who programs and whether they know Godot (this folder answers "how to start").
- Art: asset packs or a collaborator. The game currently uses coloured boxes.
- Developer and publisher name on the store page.
- Whether "dig a sea" is a second game or an extra mode (the ending leaves it open).
- Final price once content size is known.

## Licences

Fonts: Noto Sans and Noto Sans Arabic, SIL Open Font License 1.1
(`assets/fonts/OFL.txt`). Godot Engine: MIT. GodotSteam: MIT. Steamworks SDK
is covered by Valve's Steamworks SDK agreement.
