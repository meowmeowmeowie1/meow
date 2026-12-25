# SimCallouts

Lets cactbot call out fights simulated by AsuMech, AnoMech, SevMech or XIVMechSim.

Simulators hand their fake packets straight to the game, so ACT and IINACT, which read real server
packets, never see them. This plugin watches the game while a simulation runs and passes the matching
log lines to OverlayPlugin's log listener. The combat parser and the log files get nothing, so
simulated pulls don't end up in uploads. Outside a simulation it does nothing.

## Install

Add this repository in Dalamud (`/xlsettings`, Experimental, Custom Plugin Repositories), then install
**SimCallouts**:

```
https://raw.githubusercontent.com/meowmeowmeowie1/meow/claude/kind-bohr-pgrbbx/SimCallouts/pluginmaster.json
```

- **IINACT:** nothing more to do.
- **ACT:** also download `SimCallouts.Act.dll` from the
  [release](https://github.com/meowmeowmeowie1/meow/releases/tag/simcallouts-v0.1.0.0), unblock it (right click,
  Properties, Unblock), and add it in ACT under Plugins, Plugin Listing, Browse, Add/Enable Plugin.
  OverlayPlugin has to be enabled too.

`/simcallouts` shows whether a simulation is detected and IINACT is connected; in ACT, the SimCallouts
tab counts the lines.

## Extra cactbot callouts

`cactbot/darklit_healer.js` says in Darklit Dragonsong whether you are chained to a healer, in the real fight
as well as in a simulation. Put it in the `raidboss` folder of your cactbot user directory and reload the
raidboss overlay, or let PowerShell do it:

```
irm https://raw.githubusercontent.com/meowmeowmeowie1/meow/claude/kind-bohr-pgrbbx/SimCallouts/cactbot/install.ps1 | iex
```

`/echo healer test` in the game chat shows a callout if it is loaded.

## Limits

- Not yet tried in the game.
- Cactbot learns its phase from one early cast. `PhaseHints.cs` supplies it for the Futures Rewritten
  mechanics that start after it; other fights may need entries of their own.
- Cactbot's timeline bars may not line up, since a simulation starts in the middle of the fight.
- Callouts that need the party's roles depend on ACT or IINACT reading the simulated party from memory.

## Tests

- `tests/cactbot/run.sh <cactbot checkout>`: our lines against cactbot's real Futures Rewritten triggers.
- `tests/DeliveryCheck`: delivery to a stand-in for IINACT (net10.0) and for ACT (net48).
