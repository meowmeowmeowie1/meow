# MyTweak mitigation overlay for ACT

An [OverlayPlugin](https://github.com/OverlayPlugin/OverlayPlugin) overlay that shows which mitigation to press,
from the boss's castbars:

- **In the ultimates** (UCoB, UWU, TEA, DSR, TOP, FRU, UMAD) it follows the same fight plans as the MyTweak
  plugin (the community mitigation sheets): the next hits, a countdown, and your job's actions for each hit.
  When it is time, the row turns red and the actions to press pulse. Actions you pressed get a ✓; actions on
  cooldown are grey with the seconds left.
- **Everywhere else** (optional) it suggests mitigation when a raidwide castbar starts, and tank cooldowns when a
  tankbuster castbar targets you.

It only reads ACT's log; it does not need the plugin. It runs inside ACT, so it works the same with or without
Dalamud.

## Install

1. Download `mytweak-mit-overlay.html` from the
   [latest release](https://github.com/meowmeowmeowie1/meow/releases/latest) and save it somewhere permanent
   (for example `Documents\ACT\mytweak-mit-overlay.html`).
2. In ACT: **Plugins → OverlayPlugin.dll → New**. Name: `Mits`. Preset: **Custom**, type: **MiniParse**. OK.
3. In the new overlay's **General** tab, set **URL** to the file, for example
   `file:///C:/Users/you/Documents/ACT/mytweak-mit-overlay.html`, and press **Reload overlay**.
4. Untick **Lock overlay** / tick off **Enable clickthrough**, drag and size the overlay (about 480 × 260),
   then lock it again.

To change the settings, unlock the overlay and click the gear (⚙) at the top right.

## Settings

- **Job**: automatic from the game, or fixed (to preview another job).
- **Tank role**: automatic (a castbar aimed at a tank decides; otherwise the tank the boss auto-attacks first this
  pull is the main tank), or *I am MT* / *I am OT*.
- **Press when**: how many seconds before a hit its row turns red (default 5; plan rows can set their own).
- **Show rows up to / Rows at most**: how far ahead to show hits, and how many.
- **Fight plan and hits**: the plan for your job (automatic picks the one that fits your party's tanks and
  healers), and every hit with a checkbox. Untick a hit to hide it, for example when your co-tank invulns it.
- **From the MyTweak plugin**: in game, open `/mytweak mitpage` → *ACT overlay* → *Copy my settings for the ACT
  overlay*, then paste the text here and press *Import*. This brings your plan choices, hit toggles, action
  changes, tank role and lead. (Your own plan files are not carried over: the overlay has the shipped plans.)
- **Play a demo**: plays a few castbars of your plan, to place and size the overlay without a pull.
- **Say the actions out loud**: uses ACT's text to speech when a row turns red.

Icons are loaded from xivapi.com; without internet the overlay shows the action names only.

## Notes

- If the overlay starts in the middle of a pull, rows that depend on "the Nth time this castbar" are hidden until
  the next pull (the count is unknown).
- Rows triggered by a castbar can only show once the castbar starts, so a plan row's countdown starts with the
  castbar. Rows timed after a castbar ("6.5 s after Heavenly Heel") show as soon as that castbar starts.
- Opened in a normal browser, it says *Not in ACT*; the demo still works there.
- OverlayPlugin's WebSocket server also works: open the file with `?OVERLAY_WS=ws://127.0.0.1:10501/ws`.

## For developers

- `src/`: `index.html`, `style.css`, `overlay.js` (ACT events and display), `engine.js` (the plan timing, a port
  of the plugin's `MitigationPlans.cs`), `overlayplugin.js` (the OverlayPlugin API), `data.js` (generated).
- `tools/build_data.py <Action.csv>` regenerates `src/data.js` from `WrathCombo/Resources/MitPlans`, the plugin's
  action vocabulary (`tools/vocab.json`, dumped from the built plugin by `tools/vocabdump`) and the game's
  Action sheet (ffxiv-datamining `csv/en/Action.csv`). Run it whenever the shipped plans change; the tests fail
  until you do.
- `tools/bundle.py` builds `dist/mytweak-mit-overlay.html` (one file with everything inlined). The release
  workflow runs it and attaches the page to each release.
- Tests: `node test/timing.test.js`, `node test/engine.test.js`, and with Playwright
  `node test/render.test.js [screenshot dir]` (after bundling).
