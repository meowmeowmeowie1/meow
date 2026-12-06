# MyTweak mitigation overlay for ACT

An [OverlayPlugin](https://github.com/OverlayPlugin/OverlayPlugin) overlay that shows which mitigation to press:

- **The callout, in the middle of the screen**: when it is time for your mitigation, your actions in big bold
  text, and your co-healer's / co-tank's actions under them in smaller text (a setting adds the mechanic name and
  the seconds left above them). An action you press drops out; the callout goes away once everything is pressed.
  During the game's pull countdown (`/countdown`) it shows your plan's pre-pull actions (for example the Sage
  sheet's pre-pull shield).
- **The table, at the side**: the coming hits, one per line: time left, cast name, the mitigation needed (yours,
  then your co-healer's / co-tank's in small type). No header, no lines.
- **The party panel, under the table** (can be turned off): everyone's party-wide mitigation (Reprisal, Feint,
  Addle, Divine Veil, Shake It Off, Troubadour, Temperance, Kerachole, Expedient, Collective Unconscious, ...),
  each one **active** (green, seconds left), **ready**, or **on cooldown** (crossed out, seconds until it is back),
  from everyone's presses in the log, with a count of what is up and what is on cooldown.

In the ultimates (UCoB, UWU, TEA, DSR, TOP, FRU, UMAD) it follows the same fight plans as the MyTweak plugin
(the community mitigation sheets). The callout comes from the boss's castbars, as in the plugin; the table also
lists the hits whose castbar has not started yet, from the fight's timeline (cactbot's), kept in step with the
fight. Elsewhere (optional) it suggests mitigation when a raidwide castbar starts, and tank cooldowns when a
tankbuster castbar targets you.

It only reads ACT's log; it does not need the plugin or cactbot.

## Install

1. Download `mytweak-mit-overlay.html` from the
   [latest release](https://github.com/meowmeowmeowie1/meow/releases/latest) and save it somewhere permanent
   (for example `Documents\ACT\mytweak-mit-overlay.html`).
2. In ACT: **Plugins → OverlayPlugin.dll → New**. Name: `Mits`. Preset: **Custom**, type: **MiniParse**. OK.
3. In the new overlay's **General** tab, set **URL** to the file, for example
   `file:///C:/Users/you/Documents/ACT/mytweak-mit-overlay.html`, and press **Reload overlay**.
4. Untick **Lock overlay** / **Enable clickthrough** and place it:
   - **One overlay (simplest)**: size it to cover the whole game window. The callout shows in the middle and the
     table at the left (or right) side.
   - **Or two overlays**, to place each yourself: make a second overlay the same way, and add `?view=callout` to
     the first one's URL and `?view=table` to the other's (for example
     `file:///C:/Users/you/Documents/ACT/mytweak-mit-overlay.html?view=table`). Settings changed in one are
     used by both. `?view=party` gives the party panel its own overlay.
5. Lock it again (and tick clickthrough) so it does not catch your mouse.

To change the settings, unlock the overlay and click the gear (⚙) next to the status line. **Play a demo** plays
the first two minutes of a fight (FRU by default) so you can place and size it without a pull.

## Settings

- **Job**: automatic from the game, or fixed (to preview another job).
- **Tank role**: automatic (a castbar aimed at a tank decides; otherwise the tank the boss is auto-attacking is
  the main tank, as in the plugin), or *I am MT* / *I am OT*.
- **Also show (small type)**: automatic shows your co-healer when you heal (the other healer in your party) and
  your co-tank when you tank; or off; or a job. Their actions come from your plan when it has rows for their job
  (one sheet for both healers), else from their own best plan; **Plan for (their job)** under *Fight plan and
  hits* picks their sheet when they follow another one. Their presses are seen in the log too.
- **Layout**: callout + table, callout only, table only, or the list with icons. Callout height and size, table
  side, how far ahead and how many rows the table shows, text size, and **Press when** (how many seconds before
  a hit the callout shows it, default 5; plan rows can set their own).
- **Fight plan and hits**: the plan for your job (automatic picks the one that fits your party's tanks and
  healers), and every hit with a checkbox. Untick a hit to hide it, for example when your co-tank invulns it.
- **From the MyTweak plugin**: in game, open `/mytweak mitpage` → *ACT overlay* → *Copy my settings for the ACT
  overlay*, then paste the text here and press *Import*. This brings your plan choices, hit toggles, action
  changes, tank role and lead. (Your own plan files are not carried over: the overlay has the shipped plans.)
- **Party mitigation panel**: on or off.
- **Say my actions out loud**: uses ACT's text to speech when the callout shows.

The list view loads action icons from xivapi.com; without internet it shows the action names only.

## Notes

- If the overlay starts in the middle of a pull, rows that depend on "the Nth time this castbar" are hidden until
  the next pull (the count is unknown).
- The callout only uses castbars (as the plugin does). A row triggered by a castbar shows in the callout once the
  castbar starts; a row timed after a castbar ("6.5 s after Heavenly Heel") as soon as that castbar starts.
- The table's times for hits whose castbar has not started are the timeline's estimates. They are exact when the
  fight follows the timeline, and catch up at the next phase when a phase is pushed early; they are rougher in the
  fights whose timelines branch (UCoB's Nael quotes, UMAD).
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
- `tools/build_data.py <Action.csv> <cactbot checkout>` also rebuilds the fight timelines from cactbot's
  `ui/raidboss/data/*/ultimate/*.txt` (Apache-2.0); without the checkout it keeps the ones in `src/data.js`.
- Tests: `node test/timing.test.js`, `node test/engine.test.js`, `node test/timeline.test.js` (cactbot sync
  rules, and a replayed pull of every ultimate checking the table's estimates against the castbars), and with
  Playwright `node test/render.test.js [screenshot dir]` (after bundling).

## Credits

Fight timelines: [cactbot](https://github.com/OverlayPlugin/cactbot), Copyright cactbot contributors, Apache
License 2.0.
