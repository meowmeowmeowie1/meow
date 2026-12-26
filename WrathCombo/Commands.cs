#region

using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.GameFunctions;
using ECommons.GameHelpers;
using ECommons.Logging;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using WrathCombo.API.Enum;
using WrathCombo.Attributes;
using WrathCombo.AutoRotation;
using WrathCombo.Combos.PvE.Content;
using WrathCombo.Core;
using WrathCombo.CustomComboNS;
using WrathCombo.Data;
using WrathCombo.Data.Conflicts;
using WrathCombo.Extensions;
using WrathCombo.Services;
using WrathCombo.Window;
using WrathCombo.Window.Tabs;
using static ECommons.ExcelServices.ExcelJobHelper;
using static WrathCombo.Core.Configuration;

#endregion

namespace WrathCombo;

public partial class WrathCombo
{
#if MYTWEAK_TEST
    // The test build has its own commands, so it never takes MyTweak's.
    private const string Command = "/mytweaktest";
    private const string OldCommand = "/qoltweakstest";
    private const string LegacyCommand = "/ccombotest";
    private const string LegacyCommand2 = "/customcombotest";
    private const string TweakToggleCommand = "/tweaktest";
#else
    private const string Command = "/mytweak";
    private const string OldCommand = "/qoltweaks";
    private const string LegacyCommand = "/ccombo";
    private const string LegacyCommand2 = "/customcombo";
    private const string TweakToggleCommand = "/tweak";
#endif

    // Per-job burst presets held by "/mytweak burst" (and the Stream Deck key).
    // Hand-curated by numeric id so the list survives upstream renames; every id
    // resolves in CustomComboPreset.cs.
    internal static readonly Dictionary<Job, Preset[]> BurstPresetMap = new()
    {
        { Job.PLD, [(Preset)11003, (Preset)11016, (Preset)11010, (Preset)11019] },
        { Job.WAR, [(Preset)18003, (Preset)18019, (Preset)18007, (Preset)18018] },
        { Job.DRK, [(Preset)5015, (Preset)5054, (Preset)5016, (Preset)5055, (Preset)5018, (Preset)5057] },
        { Job.GNB, [(Preset)7008, (Preset)7201, (Preset)7011, (Preset)7204] },
        { Job.WHM, [(Preset)19008, (Preset)19195] },
        { Job.SCH, [(Preset)16003, (Preset)16054] },
        { Job.AST, [(Preset)1043, (Preset)1016] },
        { Job.SGE, [(Preset)14051, (Preset)14010, (Preset)14008, (Preset)14005] },
        { Job.DRG, [(Preset)6103, (Preset)6104, (Preset)6203, (Preset)6204, (Preset)6107, (Preset)6207, (Preset)6106, (Preset)6206] },
        { Job.MNK, [(Preset)9009, (Preset)9030, (Preset)9032, (Preset)9011] },
        { Job.NIN, [(Preset)10006, (Preset)10007, (Preset)10022, (Preset)10023] },
        { Job.SAM, [(Preset)15012, (Preset)15108, (Preset)15018, (Preset)15114] },
        { Job.RPR, [(Preset)12009, (Preset)12108, (Preset)12006, (Preset)12105] },
        { Job.VPR, [(Preset)30005, (Preset)30011, (Preset)30104, (Preset)30110, (Preset)30112] },
        { Job.BRD, [(Preset)3017, (Preset)3032] },
        // MCH burst hold = the 2-minute package only (Wildfire + Barrel Stabilizer
        // + Full Metal Field, ST/AoE). The ~1-minute pieces (Hypercharge, Queen,
        // Reassemble) are held separately via burst1, so "/mytweak burst" no longer
        // sits on your 1-minute cooldowns while you're only trying to delay Wildfire.
        { Job.MCH, [(Preset)8110, (Preset)8108, (Preset)8111, (Preset)8307, (Preset)8308] },
        { Job.DNC, [(Preset)4018, (Preset)4045, (Preset)4019, (Preset)4046] },
        { Job.BLM, [(Preset)2103, (Preset)2202, (Preset)2102, (Preset)2201] },
        { Job.SMN, [(Preset)17053, (Preset)17017, (Preset)17020, (Preset)17061] },
        { Job.RDM, [(Preset)13010, (Preset)13207, (Preset)13011, (Preset)13208] },
        { Job.PCT, [(Preset)20021, (Preset)20054, (Preset)20027, (Preset)20060, (Preset)20022, (Preset)20055, (Preset)20023, (Preset)20056] },
    };

    // The ~60s-cooldown ("odd minute") subset of BurstPresetMap, so the 1-minute
    // burst can be held on its own while the 2-minute pieces keep flowing.
    // Jobs whose burst package is entirely 2-minute cooldowns are absent.
    internal static readonly Dictionary<Job, Preset[]> Burst1PresetMap = new()
    {
        { Job.PLD, [(Preset)11003, (Preset)11016, (Preset)11010, (Preset)11019] }, // FoF + Requiescat (all 60s)
        { Job.WAR, [(Preset)18003, (Preset)18019, (Preset)18007, (Preset)18018] }, // Inner Release + Infuriate (all 60s)
        { Job.DRK, [(Preset)5015, (Preset)5054, (Preset)5018, (Preset)5057] },     // Delirium + Shadowbringer
        { Job.GNB, [(Preset)7008, (Preset)7201] },                                 // No Mercy
        { Job.SGE, [(Preset)14008, (Preset)14051] },                               // Psyche
        { Job.DRG, [(Preset)6104, (Preset)6204, (Preset)6106, (Preset)6206] },     // Lance Charge + Life Surge
        { Job.MNK, [(Preset)9011, (Preset)9032] },                                 // Riddle of Fire
        { Job.NIN, [(Preset)10006, (Preset)10022] },                               // Trick Attack / Kunai's Bane
        { Job.SAM, [(Preset)15018, (Preset)15114] },                               // Meikyo Shisui
        { Job.RPR, [(Preset)12009, (Preset)12108] },                               // Gluttony
        { Job.VPR, [(Preset)30011, (Preset)30110, (Preset)30112] },                // Reawaken
        { Job.MCH, [(Preset)8103, (Preset)8301, (Preset)8107, (Preset)8304, (Preset)8105, (Preset)8303] }, // Reassemble + Queen + Hypercharge (ST/AoE)
        { Job.PCT, [(Preset)20027, (Preset)20060, (Preset)20023, (Preset)20056] }, // Hammer combo + Steel Muse
    };

    // Per-job gap-closer USAGE presets (the ones that make the rotation dash to
    // the target). Only jobs whose rotation actually fires a gap closer are
    // listed; the rest never auto-gap-close, so there's nothing to hold.
    // Holding these keeps you from being yanked into the boss (uptime shifting).
    internal static readonly Dictionary<Job, Preset[]> GapCloserPresetMap = new()
    {
        { Job.PLD, [(Preset)11011, (Preset)11037] },                             // Intervene (ST/AoE)
        { Job.WAR, [(Preset)18008, (Preset)18071] },                             // Onslaught (ST/AoE)
        { Job.SAM, [(Preset)15211] },                                            // Gyoten / Yaten
        { Job.RDM, [(Preset)13017, (Preset)13214, (Preset)13008, (Preset)13206] }, // Corps-a-corps + melee-combo gap closer
    };

    /// <summary>
    ///     Registers the base commands for the plugin.<br />
    ///     Also displays the biggest commands in Dalamud.
    /// </summary>
    private void RegisterCommands()
    {
        EzCmd.Add(Command, OnCommand,
            "Open the MyTweak settings window.\n" +
            $"{Command} disable | enable → Master kill-switch: stops combos, Auto-Rotation, the press-mirror and the tracker.\n" +
            $"{Command} burst hold | resume → Hold/resume burst presets for current job.\n" +
            $"{Command} burst1 hold | resume → Same, but only the ~60s (odd-minute) subset.\n" +
            $"{Command} gapcloser hold | resume → Hold/resume auto gap-closers for current job.\n" +
            $"{Command} gapexclude on | off → Exclude ALL gap closers from the rotation (every job).\n" +
            $"{Command} potion on | off → Toggle automatic potions in openers (default off).\n" +
            $"{Command} mit on | off → Toggle castbar / timeline auto-mitigation (every job).\n" +
            $"{Command} mit plan list | use <name|auto> | skip <id> | unskip <id> | reset | reload → Fight mitigation plans (ultimates).\n" +
            $"{Command} mit ground me | boss → Place plan ground-targeted actions (Soil, Asylum, Star) on you or on the boss.\n" +
            $"{Command} mit page → Open the Mitigation page: plans, role, hits and your own actions.\n" +
            $"{Command} mit role auto | mt | ot → Which tank you are for plan rows marked MT / OT (auto: whoever the boss attacks).\n" +
            $"{Command} tracker show | hide → Toggle the next-action tracker window.\n" +
            $"{Command} tracker reset → Un-hide and re-center it if you lost it.\n" +
            $"{Command} auto → Toggle Auto-rotation on/off.\n" +
            $"{Command} debug → Dumps a debug log onto your desktop.\n" +
            $"{OldCommand} → Short alias, still works!");
        EzCmd.Add(OldCommand, OnCommand);
        EzCmd.Add(LegacyCommand, OnCommand);
        EzCmd.Add(LegacyCommand2, OnCommand);
        EzCmd.Add(TweakToggleCommand, OnTweakToggleCommand,
            "Toggle MyTweak's master kill-switch (combos, Auto-Rotation, mirror, tracker; silent).");
    }


    /// <summary>
    ///     Handles the command input, and calls the appropriate method.
    /// </summary>
    /// <param name="command">
    ///     Irrelevant, as we handle all commands the same.<br />
    ///     Required for the command handler.
    /// </param>
    /// <param name="arguments">
    ///     The arguments provided with the command.<br />
    ///     Generally treated as:<br />
    ///     The first argument is the command to execute, and the second is the
    ///     argument for the command.<br />
    ///     If the command is not recognized, the
    ///     <see cref="HandleOpenCommand">Open Command</see> is assumed, to handle
    ///     opening to a specific job.
    /// </param>
    private void OnCommand(string command, string arguments)
    {
        var argumentParts = arguments.ToLowerInvariant().Split();
        switch (argumentParts[0])
        {
            case "burst":
                HandleBurstControl(argumentParts, BurstPresetMap, "burst"); break;

            case "burst1":
                HandleBurstControl(argumentParts, Burst1PresetMap, "1-minute burst"); break;

            case "gapcloser":
            case "gapclose":
            case "gap":
                HandleBurstControl(argumentParts, GapCloserPresetMap, "gap closer"); break;

            case "potion":
            case "potions":
                HandlePotionControl(argumentParts); break;

            case "gapexclude":
            case "excludegap":
                HandleGapExcludeControl(argumentParts); break;

            case "mit":
            case "mitigation":
            case "automit":
                HandleAutoMitigationControl(argumentParts); break;

            case "disable":
            case "enable":
            case "off":
            case "on":
                HandleMasterToggle(argumentParts); break;

            case "tracker":
                HandleNextTrackerToggle(argumentParts); break;

            case "unsetall":
            case "set":
            case "toggle":
            case "unset":
                HandleSetCommands(argumentParts); break;

            case "list":
            case "enabled":
            case "disabled": // unlisted
                HandleListCommands(argumentParts); break;

            case "combo":
                HandleComboCommands(argumentParts); break;

            case "auto":
                HandleAutoCommands(argumentParts); break;

            case "ignore":
                HandleIgnoreCommand(); break;

            case "debug":
                HandleDebugCommands(argumentParts); break;

            case "settings":
            case "config": // unlisted
                HandleOpenCommand(tab: OpenWindow.Settings, forceOpen: true); break;

            case "autosettings":
            case "autorotationsettings": // unlisted
            case "autoconfig": // unlisted
            case "autorotationconfig": // unlisted
                HandleOpenCommand(tab: OpenWindow.AutoRotation, forceOpen: true);
                break;

            case "pve":
                HandleOpenCommand(tab: OpenWindow.PvE, forceOpen: true); break;

            case "pvp":
                HandleOpenCommand(tab: OpenWindow.PvP, forceOpen: true); break;

            case "customactions":
            case "custom": // unlisted
                HandleOpenCommand(tab: OpenWindow.CustomActions, forceOpen: true); break;

            case "mitpage": // unlisted
                HandleOpenCommand(tab: OpenWindow.Mitigation, forceOpen: true); break;

            case "dbg": // unlisted
            case "debugtab": // unlisted
                HandleOpenCommand(tab: OpenWindow.Debug, forceOpen: true); break;

            // "IPromiseIWillDoMyJobQuestsLater" will be accepted
            // ReSharper disable once StringLiteralTypo
            case "ipromiseiwilldomyjobquestslater": // unlisted
                HandleJobStoneCheckCommand(); break;

            case "opener":
                OutputOpenerStatus(); break;
            default:
                HandleOpenCommand(argumentParts); break;
        }
    }

    private void OutputOpenerStatus()
    {
        Svc.Log.Debug($"{WrathOpener.CurrentOpener.Enabled}");
        if (WrathOpener.CurrentOpener is not null && WrathOpener.CurrentOpener != WrathOpener.Dummy && WrathOpener.CurrentOpener.Enabled)
        {
            var status = WrathOpener.OpenerStatus();
            DuoLog.Information($"Opener status: {status}");
        }
        else
            DuoLog.Warning("No valid opener active.");
    }

    /// <summary>
    ///     Handles the set command, which toggles, sets, or unsets presets.
    /// </summary>
    /// <value>
    ///     <c>&lt;blank&gt;</c> - list valid arguments<br />
    ///     <c>toggle</c> - toggle preset, requires another argument<br />
    ///     <c>set</c> - enable preset, requires another argument<br />
    ///     <c>unset</c> - disable preset, requires another argument<br />
    ///     <c>unsetall</c> - disable all presets
    /// </value>
    /// <param name="argument">
    ///     The action to take on the preset, then (if not "unset"), the preset to
    ///     act on. The preset can be provided as the internal name or the ID.
    /// </param>
    /// <remarks>
    ///     Will not allow the command to be used in combat.
    /// </remarks>
    private void HandleSetCommands(string[] argument)
    {
        #region Variable Setup

        const string toggle = "toggle";
        const string set = "set";
        const string unset = "unset";

        const string all = "all";

        string? action;
        string? target = null;

        Preset? preset = null;

        #endregion

        /*
        #if !DEBUG
        if (Player.Available && CustomComboFunctions.InCombat())
        {
            DuoLog.Error("Cannot use this command in combat");
            return;
        }
        #endif
        */

        // Parse the action
        switch (argument[0])
        {
            case "unsetall":
                action = unset;
                target = all;
                break;

            case "set":
                action = set;
                break;

            case "toggle":
                action = toggle;
                break;

            case "unset":
                action = unset;
                break;

            default:
                DuoLog.Error("Available set actions: toggle, set, unset, unsetall");
                return;
        }

        if (target is null && argument.Length < 2)
        {
            DuoLog.Error($"Please specify a feature to {action}");
            return;
        }

        // Parse the target feature
        target ??= argument[1];
        if (target != all)
        {
            var presetCanNumber = int.TryParse(target, out var targetNumber);
            try
            {
                preset = presetCanNumber
                    ? (Preset)targetNumber
                    : Enum.Parse<Preset>(target, true);
            }
            catch
            {
                DuoLog.Error($"Could not find preset '{target}'");
                return;
            }
        }

        // Give the correct method for the action
        Func<Preset, ConfigChangeSource?, bool> method = action switch
        {
            toggle => PresetStorage.TogglePreset,
            set => PresetStorage.EnablePreset,
            unset => PresetStorage.DisablePreset,
            _ => throw new ArgumentOutOfRangeException(nameof(argument), action,
                null),
        };

        // Execute the method
        if (target == all)
        {
            Service.Configuration.EnabledActions.Clear();
            DuoLog.Information("All unset");
        }
        else
        {
            var usablePreset = (Preset)preset!;
            method(usablePreset, ConfigChangeSource.Command);

            if (action == toggle)
                action =
                    Service.Configuration.EnabledActions
                        .TryGetValue(usablePreset, out _)
                        ? set
                        : unset;

            var ctrlText = P.UIHelper.PresetControlled(usablePreset) is not null
                ? " " + OptionControlledByIPC
                : "";

            if (!Service.Configuration.SuppressSetCommands && ctrlText == "")
                DuoLog.Information(
                    $"{usablePreset.Attributes().Name} {action} {ctrlText}");
        }
    }

    /// <summary>
    ///     Handles the list command, which lists all available presets.
    /// </summary>
    /// <value>
    ///     <c>&lt;blank&gt;</c> - list valid arguments<br />
    ///     <c>set</c> - enabled presets<br />
    ///     <c>enabled</c> - enabled presets<br />
    ///     <c>unset</c> - disabled presets<br />
    ///     <c>disabled</c> - disabled presets (unlisted command)<br />
    ///     <c>all</c> - all presets
    /// </value>
    /// <param name="argument">
    ///     The filter to apply to the list.<br />
    ///     If no argument is provided, all presets are listed.
    /// </param>
    private void HandleListCommands(string[] argument)
    {
        IEnumerable<Preset> presets = PresetStorage.AllPresets
            .Where(kvp => !kvp.Value.IsHidden)
            .Select(kvp => kvp.Key);
        const StringComparison lower = StringComparison.InvariantCultureIgnoreCase;
        var filter =
            argument.Length > 1 && argument[0].Trim().Equals("list", lower)
                ? argument[1]
                : argument[0];
        var job = argument.Length > 2
            ? argument[2]
            : argument.Length > 1 && !argument[0].Trim().Equals("list", lower)
                ? argument[1]
                : null;
        PluginLog.Debug($"Filter: {filter}, " +
                        $"Job: {job}");

        switch (filter)
        {
            case "enabled":
            case "set":
                presets = presets.Where(preset =>
                    IPC.GetComboState(preset.ToString())?.First().Value ?? false
                );

                presets = FilterPresetsToJob(presets, job);
                if (!presets.Any())
                    return;

                foreach (var preset in presets)
                {
                    var controlled =
                        P.UIHelper.PresetControlled(preset) is not null;
                    var ctrlText = controlled ? " " + OptionControlledByIPC : "";
                    DuoLog.Information($"{(int)preset} - {preset}{ctrlText}");
                }

                break;

            case "disabled":
            case "unset":
                presets = presets.Where(preset =>
                    !IPC.GetComboState(preset.ToString())!.First().Value);

                presets = FilterPresetsToJob(presets, job);
                if (!presets.Any())
                    return;

                foreach (var preset in presets)
                {
                    var controlled =
                        P.UIHelper.PresetControlled(preset) is not null;
                    var ctrlText = controlled ? " " + OptionControlledByIPC : "";
                    DuoLog.Information($"{(int)preset} - {preset}{ctrlText}");
                }

                break;

            case "all":
                presets = FilterPresetsToJob(presets, job);
                if (!presets.Any())
                    return;

                foreach (var preset in presets)
                {
                    var controlled =
                        P.UIHelper.PresetControlled(preset) is not null;
                    var ctrlText = controlled ? " " + OptionControlledByIPC : "";
                    DuoLog.Information($"{(int)preset} - {preset}{ctrlText}");
                }

                break;

            default:
                DuoLog.Error("Available list filters: set, unset, all");
                break;
        }

        return;

        Preset[] FilterPresetsToJob
            (IEnumerable<Preset> presetsList, string? jobShort)
        {
            if (jobShort is not null)
            {
                presetsList = presetsList.Where(preset =>
                    preset.Attributes().JobInfo.JobShorthand
                        .Equals(jobShort, lower));
            }

            presetsList = presetsList.ToArray();
            if (presetsList.Any()) return presetsList.ToArray();

            if (jobShort is not null)
                DuoLog.Error($"{jobShort} is not a correct job abbreviation," +
                             $" or has nothing to list.");
            else
                DuoLog.Error($"Nothing is disabled.");
            return [];

        }
    }

    /// <summary>
    ///     Handles the combo command, the replacing of actions.
    /// </summary>
    /// <value>
    ///     <c>&lt;blank&gt;</c> - toggle<br />
    ///     <c>on</c> - enable<br />
    ///     <c>off</c> - disable<br />
    ///     <c>toggle</c> - toggle
    /// </value>
    /// <param name="argument">
    ///     The way to change the combo setting.<br />
    ///     If no argument is provided, the setting is toggled.
    /// </param>
    private void HandleComboCommands(string[] argument)
    {
        if (argument.Length < 2)
        {
            Service.Configuration.SetActionChanging(
                !Service.Configuration.ActionChanging);
            DuoLog.Information(
                "Action Replacing set to "
                + (Service.Configuration.ActionChanging ? "ON" : "OFF"));
            return;
        }

        switch (argument[1])
        {
            case "on":
                Service.Configuration.SetActionChanging(true);
                break;

            case "off":
                Service.Configuration.SetActionChanging(false);
                break;

            case "toggle":
                Service.Configuration.SetActionChanging(
                    !Service.Configuration.ActionChanging);
                break;

            default:
                DuoLog.Error("Available combo options: on, off, toggle");
                return;
        }

        DuoLog.Information(
            "Action Replacing set to "
            + (Service.Configuration.ActionChanging ? "ON" : "OFF"));
    }

    /// <summary>
    ///     Handles the auto command, which calls <see cref="ToggleAutoRotation" />.
    /// </summary>
    /// <value>
    ///     <c>target</c> - modify targeting mode<br />
    ///     <c>&lt;blank&gt;</c> - toggle<br />
    ///     <c>on</c> - enable<br />
    ///     <c>off</c> - disable<br />
    ///     <c>toggle</c> - toggle
    /// </value>
    /// <param name="argument">
    ///     The way to change the auto-rotation setting.<br />
    ///     If no argument is provided, the setting is toggled.
    /// </param>
    private void HandleAutoCommands(string[] argument)
    {
        // ADD: Handle targeting mode changes
        if (argument.Length >= 4 && argument[1] == "target")
        {
            var role = argument[2].ToLowerInvariant();
            var mode = argument[3];

            switch (role)
            {
                case "damage" when Enum.TryParse<DPSRotationMode>(mode, true, out var dpsMode):
                    {
                        Service.Configuration.RotationConfig.DPSRotationMode = dpsMode;
                        Service.Configuration.Save();

                        var dpsControlled = P.UIHelper.AutoRotationConfigControlled("DPSRotationMode") is not null;
                        var ctrlText = dpsControlled ? " " + OptionControlledByIPC : "";

                        DuoLog.Information($"Damage targeting mode set to: {dpsMode.ToString().Replace('_', ' ')}{ctrlText}");
                        return;
                    }
                case "healer" when Enum.TryParse<HealerRotationMode>(mode, true, out var healerMode):
                    {
                        Service.Configuration.RotationConfig.HealerRotationMode = healerMode;
                        Service.Configuration.Save();

                        var healerControlled = P.UIHelper.AutoRotationConfigControlled("HealerRotationMode") is not null;
                        var ctrlText = healerControlled ? " " + OptionControlledByIPC : "";

                        DuoLog.Information($"Healer targeting mode set to: {healerMode.ToString().Replace('_', ' ')}{ctrlText}");
                        return;
                    }
                default:
                    DuoLog.Error($"Usage: {Command} auto target <damage|healer> <mode>");
                    return;
            }
        }

        // Handle Normal Toggling of Auto-Rotation
        var toggledVal = !Service.Configuration.RotationConfig.Enabled;
        var newVal = argument.Length > 1
            ? argument[1] == "toggle"
                ? toggledVal
                : argument[1] == "on"
            : toggledVal;

        if (newVal != Service.Configuration.RotationConfig.Enabled)
            AutoRotationController.ToggleAutoRotation(newVal);
    }

    /// <summary>
    ///     Handles the ignore command.
    /// </summary>
    /// <value>
    ///     <c>&lt;blank&gt;</c> - add target<br />
    /// </value>
    /// <remarks>
    ///     Requires a target to be selected, and the target to be hostile.
    /// </remarks>
    private void HandleIgnoreCommand()
    {
        var target = Svc.Targets.Target;

        if (target == null)
        {
            DuoLog.Error("No target selected");
            return;
        }

        if (!target.IsHostile())
        {
            DuoLog.Error("No valid target selected");
            return;
        }

        if (Service.Configuration.IgnoredNPCs.Any(x => x.Key == target.BaseId))
        {
            DuoLog.Error(
                $"{target.Name} (ID: {target.BaseId}) is already on the ignored list");
            return;
        }

        if (Service.Configuration.IgnoredNPCs.All(x => x.Key != target.BaseId))
        {
            Service.Configuration.IgnoredNPCs.Add(target.BaseId, target.GetNameId());
            Service.Configuration.Save();

            DuoLog.Information(
                $"Successfully added {target.Name} (ID: {target.BaseId}) to ignored list");
        }
    }

    /// <summary>
    ///     Handles the debug command, which calls
    ///     <see cref="DebugFile.MakeDebugFile" />.
    /// </summary>
    /// <value>
    ///     <c>&lt;blank&gt;</c> - current job<br />
    ///     <c>&lt;job abbr&gt;</c> - that job<br />
    ///     <c>all</c> - all jobs<br />
    ///     <c>path</c> - prints the path to the debug file<br />
    ///     <c>string</c> - puts the debug string on the clipboard<br />
    /// </value>
    /// <param name="argument">
    ///     The job abbreviation to provide the debug file for (or "all").<br />
    ///     If no argument is provided, the current job is used.
    /// </param>
    private void HandleDebugCommands(string[] argument)
    {
        try
        {
            ClassJob? job = null;

            // Handle an entered job abbreviation
            if (argument.Length > 1)
            {
                if (argument[1] == "path")
                {
                    DuoLog.Information(
                        $"MyTweakDebug.txt should have been created at:\n" +
                        $"{DebugFile.GetDebugFilePath()}");
                    return;
                }

                if (argument[1] == "string")
                {
                    GenericHelpers.Copy(
                        "```\n" + DebugFile.GetDebugCode() + "\n```");
                    DuoLog.Information(
                        "Debug string copied to clipboard. Paste this where requested.");
                    return;
                }

                if (argument[1].Length != 3)
                {
                    DuoLog.Error("Invalid job abbreviation");
                    throw new ArgumentException("Invalid job abbreviation");
                }

                if (argument[1] == "all")
                {
                    DebugFile.MakeDebugFile(allJobs: true);
                    return;
                }

                var jobAbbr = argument[1].ToUpperInvariant();
                try
                {
                    // Look up the entered job
                    if (TryGetJobByAbbreviation(jobAbbr, out ClassJob jobSearch))
                    {
                        //ClassJob -> enum,
                        //Check if Class and change to Job
                        //Retrieve final ClassJob
                        job = jobSearch.GetJob().GetUpgradedJob().GetData();

                        if (job.Value.RowId != Player.ClassJob.RowId)
                            DuoLog.Warning($"You are not on {job.Value.Name()}");
                    }
                }
                // the .first() failed
                catch (InvalidOperationException)
                {
                    DuoLog.Error($"Invalid job abbreviation, '{jobAbbr}'");
                    throw;
                }
                // unknown
                catch (Exception ex)
                {
                    DuoLog.Error($"Error looking up job abbreviation, '{jobAbbr}'");
                    Svc.Log.Error(ex, "Debug Log");
                    throw;
                }
            }

            // Request a debug file, with null, or the entered Job
            // (if converted successfully)
            Svc.Framework.RunOnTick(ConflictingPluginsChecks.ForceRunChecks)
                .ContinueWith(_ =>
                    Svc.Framework.RunOnTick(() =>
                        DebugFile.MakeDebugFile(job)));
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, "Debug Log");
            DuoLog.Error("Unable to write Debug log");
        }
    }

    /// <summary>
    ///     Handles the opening of the window, as well as the opening command.
    /// </summary>
    /// <value>
    ///     <c>&lt;blank&gt;</c> - toggle window<br />
    ///     <c>&lt;job abbr&gt;</c> - open window, to that job
    /// </value>
    /// <param name="argument">
    ///     Only should be provided if coming from
    ///     <see cref="OnCommand">OnCommand</see>.<br />
    ///     Job Abbreviation to open to (the PvE tab for).
    /// </param>
    /// <param name="tab">
    ///     Only should be provided if coming from <see cref="OnOpenMainUi" /> or
    ///     <see cref="OnOpenConfigUi" />, or the tab commands in
    ///     <see cref="OnCommand">OnCommand</see>.<br />
    ///     The tab of the UI window to open to.
    /// </param>
    /// <param name="forceOpen">
    ///     Only should be provided if coming from <see cref="OnOpenMainUi" /> or
    ///     <see cref="OnOpenConfigUi" />, or the tab commands in
    ///     <see cref="OnCommand">OnCommand</see>.<br />
    ///     If provided: the state the window should be forced to.
    /// </param>
    /// <remarks>
    ///     The order of operations is as follows:
    ///     <list type="number">
    ///         <item>Toggle the window state</item>
    ///         <item>
    ///             Force window state (UI buttons)
    ///             (if <paramref name="forceOpen" />)
    ///         </item>
    ///         <item>
    ///             Open to specific tab
    ///             (if <paramref name="tab" />)
    ///             (returns early)
    ///         </item>
    ///         <item>
    ///             Open to current job setting
    ///             (if <see cref="Configuration.OpenToCurrentJob" />)
    ///         </item>
    ///         <item>
    ///             Open to specified job
    ///             (if specified in <paramref name="argument" />, from
    ///             <see cref="OnCommand">OnCommand</see>)
    ///         </item>
    ///     </list>
    /// </remarks>
    internal void HandleOpenCommand
        (string[]? argument = null, OpenWindow? tab = null, bool? forceOpen = null)
    {
        argument ??= [""];

        ConfigWindow.ClearAnySearches();

        // Toggle the window state
        ConfigWindow.IsOpen = !ConfigWindow.IsOpen;

        // Force open (UI buttons)
        if (forceOpen is not null)
            ConfigWindow.IsOpen = forceOpen.Value;

        // Handle option to always open to the PvE tab
        var openingToPvP =
            ContentCheck.IsInPVPContent && Service.Configuration.OpenToPvP;
        if (ConfigWindow.IsOpen)
            if (openingToPvP)
                ConfigWindow.OpenWindow = OpenWindow.PvP;
            else if (Service.Configuration.OpenToPvE)
                ConfigWindow.OpenWindow = OpenWindow.PvE;

        // Open to specific tab
        if (tab is not null)
        {
            ConfigWindow.OpenWindow = tab.Value;
            return;
        }

        // If no arguments provided
        if (argument[0].Length <= 0)
        {
            // Handle the "Open to current job" setting
            if (ConfigWindow.IsOpen && !openingToPvP)
                PvEFeatures.OpenToCurrentJob(false);

            // Skip trying to process arguments
            return;
        }

        // Open to specified job
        var jobAbbrev = argument[0];

        if (TryGetJobByAbbreviation(jobAbbrev, out var job))
        {
            ConfigWindow.IsOpen = true;
            ConfigWindow.OpenWindow = OpenWindow.PvE;
            FeaturesWindow.OpenJob = job.GetJob();
        }
        else
        {
            DuoLog.Error($"{argument[0]} is not a correct job abbreviation.");
            return;
        }


    }

    /// <summary>
    ///     Disables job stone checking for the session.<br />
    ///     This is used to allow the user to play classes without being
    ///     prompted to use a job stone.<br />
    ///     Disables <see cref="ActionReplacer.ClassLocked" />.
    /// </summary>
    private void HandleJobStoneCheckCommand()
    {
        if (ActionReplacer.DisableJobCheck)
        {
            DuoLog.Information("Job Stone Checking is already disabled.");
            return;
        }

        ActionReplacer.DisableJobCheck = true;
        DuoLog.Information("Job Stone Checking has been disabled for this session.");
        DuoLog.Warning("Please do not play Classes with other people, " +
                       "it is objectively worse in every way, and you will lack " +
                       "a significant amount of functionality anyway.");
    }

    /// <summary>
    ///     Handles the burst / burst1 / gap-closer hold commands: toggling,
    ///     holding, or resuming every preset in <paramref name="map" /> for the
    ///     current job. Feedback goes to the plugin log only (chat stays silent).
    /// </summary>
    /// <param name="argument">
    ///     The subcommand: <c>hold</c>/<c>disable</c>, <c>resume</c>/<c>enable</c>,
    ///     or blank to toggle based on the current state. For the main burst map
    ///     only, <c>custom</c> operates on the user's own burst list instead.
    /// </param>
    /// <param name="map"> The per-job preset map to operate on. </param>
    /// <param name="label"> Human-readable name of the group, for log lines. </param>
    private void HandleBurstControl(string[] argument,
        Dictionary<Job, Preset[]> map, string label)
    {
        if (!PresetStorage.AllPresets.Any(p => p.Value.JobInfo?.Job == Player.Job && p.Value.ComboType is ComboType.AdvancedDPS or ComboType.AdvancedHealing && PresetStorage.IsEnabled(p.Key)))
        {
            Svc.Log.Information("[Burst] Ignored: no Advanced Mode combo enabled.");
            return;
        }

        // Upstream's user-defined burst list, kept for the main burst group.
        if (ReferenceEquals(map, BurstPresetMap) && argument.Length > 1 && argument[1] == "custom")
        {
            var presetsToToggle = Service.Configuration.BurstPresets.Where(x => x.Key.Attributes()?.JobInfo.Job == Player.Job && x.Value);
            if (presetsToToggle.Count() == 0)
            {
                Svc.Log.Information("[Burst] Ignored: no custom burst presets defined for your current job. Open the job in the UI to populate this list.");
                return;
            }

            bool hold = argument.Length > 2 && argument[2] is "hold" or "disable";
            bool resume = argument.Length > 2 && argument[2] is "resume" or "enable";
            bool toggle = !hold && !resume;

            foreach (var preset in presetsToToggle.Select(x => x.Key))
            {
                if (hold)
                    PresetStorage.DisablePreset(preset, ConfigChangeSource.Command);
                if (resume)
                    PresetStorage.EnablePreset(preset, ConfigChangeSource.Command);
                if (toggle)
                    PresetStorage.TogglePreset(preset, ConfigChangeSource.Command);
            }
            Svc.Log.Information($"[Burst] {Player.Job} Burst Custom {(toggle ? "TOGGLED" : resume ? "RESUMED" : "HELD")}");
            return;
        }

        if (!map.TryGetValue(Player.Job, out var presets))
        {
            Svc.Log.Information($"[Burst] Ignored: no {label} presets defined for {Player.Job}.");
            return;
        }

        var sub = argument.Length > 1 ? argument[1] : "";
        var enable = sub switch
        {
            "hold"   or "disable" => false,
            "resume" or "enable"  => true,
            _ => !PresetStorage.IsEnabled(presets[0]),
        };

        // burst (2-minute) and burst1 (1-minute) are independent holds: there is
        // no cross-group guard, each group is pushed to hold/resume on its own.
        foreach (var preset in presets)
        {
            if (enable)
                PresetStorage.EnablePreset(preset, ConfigChangeSource.Command);
            else
                PresetStorage.DisablePreset(preset, ConfigChangeSource.Command);
        }

        Svc.Log.Information($"[Burst] {Player.Job} {label} {(enable ? "RESUMED" : "HELD")}");
    }

    /// <summary>
    ///     Toggles the next-action tracker window (ST + AoE next action + burst
    ///     state). Subcommand: <c>show</c>/<c>on</c>, <c>hide</c>/<c>off</c>,
    ///     <c>reset</c> (also <c>center</c>/<c>centre</c>/<c>find</c>) to un-hide
    ///     and re-centre it, or blank to flip.
    /// </summary>
    private void HandleNextTrackerToggle(string[] argument)
    {
        var sub = argument.Length > 1 ? argument[1] : "";

        // Recovery: un-hide AND snap to the centre of the screen, in case it was
        // hidden or dragged off-screen and can't be found.
        if (sub is "reset" or "center" or "centre" or "find")
        {
            Service.Configuration.NextActionTrackerHidden = false;
            Service.Configuration.Save();
            NextActionTracker?.Recenter();
            Svc.Log.Information(
                "Next-action tracker reset to the centre of your screen.");
            return;
        }

        var hide = sub switch
        {
            "hide" or "off" => true,
            "show" or "on" => false,
            _ => !Service.Configuration.NextActionTrackerHidden,
        };

        Service.Configuration.NextActionTrackerHidden = hide;
        Service.Configuration.Save();
    }

    /// <summary>
    ///     Master kill-switch: <c>disable</c>/<c>off</c> turns the plugin's
    ///     visible behaviour off, <c>enable</c>/<c>on</c> turns it back on, and a
    ///     second word <c>toggle</c> flips it. Silent: nothing is printed.
    /// </summary>
    private void HandleMasterToggle(string[] argument)
    {
        var verb = argument[0];
        var sub = argument.Length > 1 ? argument[1] : "";

        var disable = verb switch
        {
            "disable" or "off" => true,
            "enable" or "on" => false,
            _ => !Service.Configuration.MasterDisabled,
        };

        if (sub is "toggle")
            disable = !Service.Configuration.MasterDisabled;

        Service.Configuration.MasterDisabled = disable;
        Service.Configuration.Save();
        Service.ActionReplacer.UpdateFilteredCombos();
    }

    /// <summary> <c>/tweak</c>: silently flips the master kill-switch (for macros). </summary>
    private void OnTweakToggleCommand(string command, string arguments)
    {
        Service.Configuration.MasterDisabled = !Service.Configuration.MasterDisabled;
        Service.Configuration.Save();
        Service.ActionReplacer.UpdateFilteredCombos();
    }

    /// <summary>
    ///     Toggles (or explicitly sets) the global automatic-potions switch,
    ///     the same setting behind the Stream Deck potion key.
    /// </summary>
    private void HandlePotionControl(string[] argument)
    {
        var sub = argument.Length > 1 ? argument[1] : "";
        var enable = sub switch
        {
            "off" or "disable" => false,
            "on" or "enable" => true,
            _ => !Service.Configuration.EnableAutomaticPotions,
        };

        Service.Configuration.EnableAutomaticPotions = enable;
        Service.Configuration.Save();
        Svc.Log.Information($"[Potion] Automatic potions: {(enable ? "ON" : "OFF")}");
    }

    /// <summary>
    ///     Toggles (or explicitly sets) the universal "Exclude Gap Closers"
    ///     rotation filter, the same setting behind the Stream Deck key.
    /// </summary>
    private void HandleGapExcludeControl(string[] argument)
    {
        var sub = argument.Length > 1 ? argument[1] : "";
        var enable = sub switch
        {
            "off" or "disable" => false,
            "on" or "enable" => true,
            _ => !Service.Configuration.ExcludeGapClosers,
        };

        Service.Configuration.ExcludeGapClosers = enable;
        Service.Configuration.Save();
        Svc.Log.Information($"[GapExclude] Exclude gap closers from rotation: {(enable ? "ON" : "OFF")}");
    }

    /// <summary>
    ///     Toggles (or explicitly sets) castbar / timeline auto-mitigation,
    ///     the <see cref="Preset.ALL_AutoMitigation" /> preset behind the
    ///     Stream Deck mitigation key.
    /// </summary>
    private void HandleAutoMitigationControl(string[] argument)
    {
        if (argument.Length > 1 && argument[1].Equals("page", StringComparison.OrdinalIgnoreCase))
        {
            HandleOpenCommand(tab: OpenWindow.Mitigation, forceOpen: true);
            return;
        }

        if (argument.Length > 1 && argument[1].Equals("plan", StringComparison.OrdinalIgnoreCase))
        {
            HandleMitPlanControl(argument);
            return;
        }

        if (argument.Length > 1 && argument[1].Equals("role", StringComparison.OrdinalIgnoreCase))
        {
            var role = argument.Length > 2 ? argument[2].ToLowerInvariant() : "";
            var value = role switch
            {
                "mt" or "main" => MitigationPlans.TankRoleMain,
                "ot" or "off" => MitigationPlans.TankRoleOff,
                "auto" => MitigationPlans.TankRoleAuto,
                _ => -1,
            };
            if (value < 0)
            {
                DuoLog.Error("[AutoMit] Usage: /mytweak mit role auto | mt | ot");
                return;
            }

            Combos.PvE.All.Config.AllAutoMitPlanTankRole.Value = value;
            Service.Configuration.Save();
            DuoLog.Information($"[AutoMit] Plan tank role: {(value == MitigationPlans.TankRoleMain ? "main tank" : value == MitigationPlans.TankRoleOff ? "off-tank" : "automatic")}");
            return;
        }

        if (argument.Length > 1 && argument[1].Equals("ground", StringComparison.OrdinalIgnoreCase))
        {
            var onBoss = argument.Length > 2
                ? argument[2].Equals("boss", StringComparison.OrdinalIgnoreCase)
                : Combos.PvE.All.Config.AllAutoMitGroundTarget.Value != AutoMitigation.GroundOnBoss; // no argument: toggle
            Combos.PvE.All.Config.AllAutoMitGroundTarget.Value = onBoss ? AutoMitigation.GroundOnBoss : 0;
            Service.Configuration.Save();
            DuoLog.Information($"[AutoMit] Ground-targeted actions: on {(onBoss ? "the boss" : "me")}");
            return;
        }

        var sub = argument.Length > 1 ? argument[1] : "";
        var enable = sub switch
        {
            "off" or "disable" => false,
            "on" or "enable" => true,
            _ => !ActionResolution.IsAutoMitigationEnabled(),
        };

        ActionResolution.SetAutoMitigation(enable, out var state);
        Svc.Log.Information($"[AutoMit] Auto-mitigation: {state}");
    }

    /// <summary>
    ///     <c>/mytweak mit plan list | use &lt;name&gt; | skip &lt;id&gt; | unskip &lt;id&gt; | reset | reload</c>:
    ///     fight mitigation plans and their per-hit toggles.
    /// </summary>
    private void HandleMitPlanControl(string[] argument)
    {
        var territory = (uint)Svc.ClientState.TerritoryType;
        var sub = argument.Length > 2 ? argument[2].ToLowerInvariant() : "list";
        var rest = argument.Length > 3 ? string.Join(' ', argument.Skip(3)).Trim() : "";
        var plan = MitigationPlans.CurrentDutyPlan();

        switch (sub)
        {
            case "list":
                var here = MitigationPlans.PlansFor(territory).ToList();
                DuoLog.Information(here.Count == 0
                    ? $"[MitPlans] No plan for this duty ({MitigationPlans.Plans.Count} plan(s) loaded)."
                    : $"[MitPlans] Plans for this duty: {string.Join(" | ", here.Select(p => p.Name))}");
                if (plan is not null)
                    foreach (var entry in plan.Entries)
                        DuoLog.Information($"  {(MitigationPlans.IsEntryEnabled(plan, entry) ? "[x]" : "[ ]")} {entry.Id}: {entry.Phase} {entry.Name}");
                break;

            case "use":
            {
                var job = Player.Job.GetUpgradedJob();
                if (rest.Length > 0 && !rest.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    var match = MitigationPlans.PlansFor(territory)
                        .FirstOrDefault(p => p.Name.Equals(rest, StringComparison.OrdinalIgnoreCase));
                    if (match is null || !MitigationPlans.CanPick(match, job))
                    {
                        DuoLog.Error(match is null
                            ? $"[MitPlans] No plan named '{rest}' for this duty. Use '/mytweak mit plan list'."
                            : $"[MitPlans] {match.Name} has no rows for {job}.");
                        break;
                    }

                    rest = match.Name;
                }
                else
                    rest = "";

                MitigationPlans.SelectPlan(territory, job, rest);
                DuoLog.Information($"[MitPlans] Plan for this duty on {job}: {(rest.Length == 0 ? "automatic" : rest)}" +
                                   (CustomComboNS.Functions.CustomComboFunctions.InCombat() ? " (from the next pull)" : ""));
                break;
            }

            case "skip":
            case "unskip":
                if (plan is null)
                {
                    DuoLog.Error("[MitPlans] No plan for this duty.");
                    break;
                }

                var row = plan.Entries.FirstOrDefault(e => e.Id.Equals(rest, StringComparison.OrdinalIgnoreCase));
                if (row is null)
                {
                    DuoLog.Error($"[MitPlans] No row '{rest}' in {plan.Name}. Use '/mytweak mit plan list'.");
                    break;
                }

                MitigationPlans.SetEntryEnabled(plan, row, sub == "unskip");
                DuoLog.Information($"[MitPlans] {row.Phase} {row.Name}: {(sub == "unskip" ? "on" : "skipped")}");
                break;

            case "reset":
                if (plan is not null)
                    MitigationPlans.ResetEntries(plan);
                DuoLog.Information("[MitPlans] Rows back to the plan's defaults.");
                break;

            case "reload":
                MitigationPlans.Reload();
                DuoLog.Information("[MitPlans] Reloading plans in the background; the result shows in the Auto-Mitigation options (and the log).");
                break;

            default:
                DuoLog.Error("[MitPlans] Usage: /mytweak mit plan list | use <name|auto> | skip <id> | unskip <id> | reset | reload");
                break;
        }
    }
}
