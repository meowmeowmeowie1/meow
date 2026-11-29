using ECommons.ExcelServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using WrathCombo.API.Enum;
using WrathCombo.CustomComboNS.Functions;
using WrathCombo.Data;
using WrathCombo.Extensions;
using WrathCombo.Services;

namespace WrathCombo.Core;

/// <summary>
///     Helpers for the <see cref="Window.NextActionTracker" /> window and the
///     <see cref="Services.StreamDeckBridge" />.<br />
///     Resolves the "next" action the current job's Single-Target and AoE
///     combos would produce right now (the same resolution the icon hook does,
///     but queried on demand), reports the melee positional zone, and exposes
///     read/toggle helpers for the burst, 1-minute burst, gap-closer,
///     automatic-potion and exclude-gap-closers switches.
/// </summary>
internal static class ActionResolution
{
    // Cached resolved ids, refreshed on a throttle so the per-frame Draw()
    // doesn't run TryInvoke every single frame.
    private static uint _stCached;
    private static uint _aoeCached;
    private static bool _stHas;
    private static bool _aoeHas;

    /// <summary>
    ///     Recomputes the cached ST/AoE next actions, throttled to ~100ms.
    ///     Call once per frame from the window; a no-op on throttled frames.
    ///     Returns true only on the frames it actually recomputed, so callers
    ///     (e.g. the Stream Deck snapshot) can skip their own per-frame rebuild
    ///     when nothing changed.
    /// </summary>
    internal static bool Refresh()
    {
        if (!EzThrottler.Throttle("NextActionTracker", 100))
            return false;

        _stHas = Resolve(ComboTargetTypeKeys.SingleTargetDPS, out _stCached);
        _aoeHas = Resolve(ComboTargetTypeKeys.AoEDPS, out _aoeCached);
        return true;
    }

    internal static bool TryGetSingleTarget(out uint action)
    {
        action = _stCached;
        return _stHas;
    }

    internal static bool TryGetAoE(out uint action)
    {
        action = _aoeCached;
        return _aoeHas;
    }

    /// <summary>
    ///     Finds the base action for the current job's combo of the given
    ///     <see cref="ComboTargetTypeKeys" /> (e.g. Cascade for ST, Windmill for
    ///     AoE), then resolves it through the full combo chain the same way a
    ///     button press does, and returns the action it would produce right now.
    /// </summary>
    private static bool Resolve(ComboTargetTypeKeys target, out uint resolved)
    {
        resolved = 0;
        if (Player.Object is null) return false;

        // Keep the filtered set in sync with the current job / PvP state. The icon
        // hook normally rebuilds it, but that hook is disabled in Performance Mode,
        // so without this the tracker would keep resolving the PREVIOUS job's
        // combos after a job change (showing another job's actions).
        ActionReplacer.EnsureFilteredCombosCurrent();

        // FilteredCombos (ActionReplacer.UpdateFilteredCombos) is exact-job for job
        // presets, but it also carries role/content presets whose JobInfo.Job is
        // Job.ADV (Variant, Bozja, Occult Crescent, Deep Dungeon, role actions),
        // matched by the root parent's role. Restrict to the player's own job below
        // so one of those is never chosen as the base action or allowed to rewrite
        // it in the TryInvoke pass.
        var combos = ActionReplacer.FilteredCombos;
        if (combos is null) return false;

        var job = Player.Job.GetUpgradedJob();

        // The base action this target type starts from (the first enabled combo
        // for THIS job that declares one, e.g. Cascade for ST).
        uint baseAction = 0;
        foreach (var combo in combos)
        {
            var data = combo.Preset.Attributes();
            if (data is null) continue;
            if (data.JobInfo?.Job != job) continue;
            if (data.TargetType != target) continue;
            if (data.ReplaceSkill is not { ActionIDs.Count: > 0 }) continue;
            if (!PresetStorage.IsEnabled(combo.Preset)) continue;

            baseAction = data.ReplaceSkill.ActionIDs[0];
            break;
        }
        if (baseAction == 0) return false;

        // Resolve it through the WHOLE combo chain exactly like a real press
        // (see ActionWatching.UseActionDetour's Performance-Mode block): the
        // first combo that actually changes the action wins. Invoking only the
        // single target-typed combo (as before) missed procs/combo-steps handled
        // by other presets, leaving the tracker stuck on the base action.
        resolved = baseAction;
        foreach (var combo in combos)
        {
            if (combo.Preset.Attributes()?.JobInfo?.Job != job) continue;
            try
            {
                if (combo.TryInvoke(baseAction, out var r) && r != 0)
                {
                    resolved = r;
                    break;
                }
            }
            catch
            {
                // Ignore a misbehaving combo and keep checking the rest.
            }
        }

        return true;
    }

    internal static string ActionName(uint id)
    {
        if (TryGetCustomAction(id, out var ca))
            return ca.Name;
        return ActionWatching.ActionSheet.TryGetValue(id, out var a)
            ? a.Name.ToString()
            : id.ToString();
    }

    internal static ushort ActionIcon(uint id)
    {
        if (TryGetCustomAction(id, out var ca))
            return ca.IconId <= ushort.MaxValue ? (ushort)ca.IconId : (ushort)0;
        return ActionWatching.ActionSheet.TryGetValue(id, out var a)
            ? a.Icon
            : (ushort)0;
    }

    /// <summary>
    ///     Custom actions (item/potion proxies) live above the native id space;
    ///     resolve their display name/icon from the manager so the tracker and
    ///     Stream Deck show the real item instead of a raw id.
    /// </summary>
    private static bool TryGetCustomAction(
        uint id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Native.CustomAction? action)
    {
        action = null;
        if (id < Combos.PvE.All.SingleTargetDPS || WrathCombo.P?.CustomActions?.Manager?.Actions is not { } actions)
            return false;
        foreach (var a in actions)
            if (a.Id == id)
            {
                action = a;
                return true;
            }
        return false;
    }

    /// <summary>
    ///     Whether burst presets for the current job are currently HELD
    ///     (i.e. the first burst preset is disabled).<br />
    ///     <c>null</c> = no player, or no burst presets defined for the job.
    /// </summary>
    /// <remarks>
    ///     Read by <see cref="Window.NextActionTracker" /> to show burst state.
    /// </remarks>
    internal static bool? IsBurstHeld() => IsBurstHeld(WrathCombo.BurstPresetMap);

    /// <summary>1-minute (odd-minute) subset — see Commands.Burst1PresetMap.</summary>
    internal static bool? IsBurst1Held() => IsBurstHeld(WrathCombo.Burst1PresetMap);

    /// <summary>Gap-closer usage held — see Commands.GapCloserPresetMap.</summary>
    internal static bool? IsGapCloserHeld() => IsBurstHeld(WrathCombo.GapCloserPresetMap);

    /// <inheritdoc cref="IsBurstHeld()" />
    internal static bool? IsBurstHeld(
        System.Collections.Generic.Dictionary<ECommons.ExcelServices.Job, Preset[]> map)
    {
        if (Player.Object == null) return null;
        if (!map.TryGetValue(Player.Job, out var presets)
            || presets.Length == 0)
            return null;

        return !PresetStorage.IsEnabled(presets[0]);
    }

    /// <summary>
    ///     Toggle burst (hold ↔ resume) for the current job. Callable off the
    ///     command path (e.g. the Stream Deck bridge); MUST run on the framework
    ///     thread. <paramref name="state" /> is the resulting state ("ARMED" /
    ///     "HELD"). Returns false if no burst presets exist for the current job.
    /// </summary>
    internal static bool ToggleBurst(out string state) =>
        ToggleBurst(WrathCombo.BurstPresetMap, out state);

    /// <summary>1-minute (odd-minute) subset — see Commands.Burst1PresetMap.</summary>
    internal static bool ToggleBurst1(out string state) =>
        ToggleBurst(WrathCombo.Burst1PresetMap, out state);

    /// <summary>Gap-closer usage hold — see Commands.GapCloserPresetMap.</summary>
    internal static bool ToggleGapCloser(out string state) =>
        ToggleBurst(WrathCombo.GapCloserPresetMap, out state);

    /// <summary>
    ///     Current melee positional zone relative to the target, plus whether
    ///     True North is active. Zone is "—" for non-melee jobs or no target.
    ///     Read by the tracker window and the Stream Deck bridge.
    /// </summary>
    internal static (string Zone, bool TrueNorth) GetPositional()
    {
        if (Player.Object == null || !Player.Job.IsMeleeDps())
            return ("—", false);

        var tn = CustomComboFunctions.HasStatusEffect(
            Combos.PvE.RoleActions.Melee.Buffs.TrueNorth);
        var zone = CustomComboFunctions.AngleToTarget() switch
        {
            CustomComboFunctions.AttackAngle.Front => "FRONT",
            CustomComboFunctions.AttackAngle.Flank => "FLANK",
            CustomComboFunctions.AttackAngle.Rear => "REAR",
            _ => "—",
        };
        return (zone, tn);
    }

    /// <inheritdoc cref="ToggleBurst(out string)" />
    internal static bool ToggleBurst(
        System.Collections.Generic.Dictionary<ECommons.ExcelServices.Job, Preset[]> map,
        out string state)
    {
        state = "—";
        if (Player.Object == null)
            return false;
        if (!map.TryGetValue(Player.Job, out var presets)
            || presets.Length == 0)
            return false;

        var enable = !PresetStorage.IsEnabled(presets[0]);

        // burst (2-minute) and burst1 (1-minute) are independent holds, exactly
        // like the slash-command path: no cross-group guard.
        foreach (var preset in presets)
        {
            if (enable)
                PresetStorage.EnablePreset(preset, Configuration.ConfigChangeSource.Command);
            else
                PresetStorage.DisablePreset(preset, Configuration.ConfigChangeSource.Command);
        }

        state = enable ? "ARMED" : "HELD";
        return true;
    }

    /// <summary>
    ///     Whether automatic potions are globally enabled
    ///     (<see cref="Configuration.EnableAutomaticPotions" />). This is a
    ///     plugin-wide switch, not per-job, so it is valid with no player logged in.
    /// </summary>
    internal static bool ArePotionsEnabled() =>
        Service.Configuration.EnableAutomaticPotions;

    /// <summary>
    ///     Toggle the global automatic-potions switch. Callable off the command
    ///     path (e.g. the Stream Deck bridge); persists the change.
    ///     <paramref name="state" /> is the resulting state ("ON" / "OFF").
    /// </summary>
    internal static bool TogglePotions(out string state)
    {
        var enable = !Service.Configuration.EnableAutomaticPotions;
        Service.Configuration.EnableAutomaticPotions = enable;
        Service.Configuration.Save();
        state = enable ? "ON" : "OFF";
        return true;
    }

    /// <summary>
    ///     Whether the universal "Exclude Gap Closers" rotation filter is on.
    ///     Plugin-wide switch, valid with no player logged in.
    /// </summary>
    internal static bool AreGapClosersExcluded() =>
        Service.Configuration.ExcludeGapClosers;

    /// <summary>
    ///     Toggle the global exclude-gap-closers switch (command path or Stream
    ///     Deck bridge); persists. <paramref name="state" /> is "ON" / "OFF".
    /// </summary>
    internal static bool ToggleGapExclude(out string state)
    {
        var enable = !Service.Configuration.ExcludeGapClosers;
        Service.Configuration.ExcludeGapClosers = enable;
        Service.Configuration.Save();
        state = enable ? "ON" : "OFF";
        return true;
    }

    /// <summary>
    ///     Whether castbar / timeline auto-mitigation
    ///     (<see cref="Preset.ALL_AutoMitigation" />) is enabled. Plugin-wide,
    ///     valid with no player logged in.
    /// </summary>
    internal static bool IsAutoMitigationEnabled() =>
        CustomComboFunctions.IsEnabled(Preset.ALL_AutoMitigation); // lease-aware, same as the runtime

    /// <summary>
    ///     Enable or disable auto-mitigation (command path or Stream Deck
    ///     bridge); persists. <paramref name="state" /> is "ON" / "OFF".
    /// </summary>
    internal static bool SetAutoMitigation(bool enable, out string state)
    {
        if (enable)
            PresetStorage.EnablePreset(Preset.ALL_AutoMitigation, Configuration.ConfigChangeSource.Command);
        else
            PresetStorage.DisablePreset(Preset.ALL_AutoMitigation, Configuration.ConfigChangeSource.Command);
        state = enable ? "ON" : "OFF";
        return true;
    }

    /// <summary>Toggle auto-mitigation; see <see cref="SetAutoMitigation" />.</summary>
    internal static bool ToggleAutoMitigation(out string state) =>
        SetAutoMitigation(!IsAutoMitigationEnabled(), out state);
}
