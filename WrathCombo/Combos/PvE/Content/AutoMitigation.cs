#region

using Dalamud.Game.ClientState.JobGauge.Types;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.GameFunctions;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using System;
using System.Collections.Generic;
using WrathCombo.Data.BattleData;
using WrathCombo.Extensions;
using WrathCombo.Services.IPC_Subscriber;
using static WrathCombo.CustomComboNS.Functions.CustomComboFunctions;
using static WrathCombo.Data.ActionWatching;

#endregion

namespace WrathCombo.Combos.PvE.Content;

/// <summary>
///     Castbar / timeline driven automatic mitigation.<br />
///     Watches hostile castbars (raidwide shaped casts, single-target boss casts
///     aimed at the player, the shipped tankbuster/raidwide id lists), the
///     stack-marker and tankbuster-marker VFX, and (optionally) BossModReborn's
///     fight timeline, and turns the next weave slot of the rotation into the
///     appropriate role / job mitigation while the hit is within the configured
///     lead time.<br />
///     Hooked into every job's Simple / Advanced combo through
///     <see cref="ContentSpecificActions.TryGet" />, toggled by
///     <see cref="Preset.ALL_AutoMitigation" /> (All Jobs → Job Roles).
/// </summary>
internal static class AutoMitigation
{
    /// <summary>Actions allowed per tankbuster (short mit + one big mit).</summary>
    private const int TankbusterBudget = 2;

    /// <summary>Divine Veil's barrier status (PLD has no constant for it).</summary>
    private const ushort DivineVeilBarrier = 1362;

    #region Detection

    /// <summary>
    ///     One kind of incoming damage. Remembers which actions were already
    ///     handed out for the current event so a single raidwide does not burn
    ///     every cooldown; the event is considered over when the ETA jumps up
    ///     (a new cast / timeline entry) or nothing was seen for a second.
    /// </summary>
    private sealed class Channel
    {
        public float Eta = float.PositiveInfinity;
        public string Source = "none";
        public readonly HashSet<uint> Fired = [];
        private float _lastFinite = float.PositiveInfinity;
        private long _lastSeen = -1;
        private bool _ended;

        public void Update(float eta, string source, long now)
        {
            Eta = eta;
            Source = source;
            if (float.IsPositiveInfinity(eta))
            {
                // Cast finished / marker gone: whatever comes next is a new hit.
                if (_lastSeen >= 0)
                    _ended = true;
                return;
            }

            var newEvent = _ended ||
                           eta > _lastFinite + 1.5f ||
                           _lastSeen < 0 || now - _lastSeen > 1000;
            if (newEvent)
                Fired.Clear();

            _ended = false;
            _lastFinite = eta;
            _lastSeen = now;
        }
    }

    private static readonly Channel Raidwide = new();
    private static readonly Channel Tankbuster = new();

    /// <summary>Seconds until the next detected raidwide (∞ if none).</summary>
    internal static float RaidwideEta => Raidwide.Eta;

    /// <summary>Seconds until the next detected tankbuster on the player (∞ if none).</summary>
    internal static float TankbusterEta => Tankbuster.Eta;

    /// <summary>
    ///     Re-scans castbars, VFX and the timeline. Throttled to 100ms, so it is
    ///     cheap to call from every combo evaluation.
    /// </summary>
    internal static void Refresh()
    {
        if (!EzThrottler.Throttle("AutoMitigation.Refresh", 100))
            return;

        var now = Environment.TickCount64;
        var player = LocalPlayer;
        if (player is null)
        {
            Raidwide.Update(float.PositiveInfinity, "none", now);
            Tankbuster.Update(float.PositiveInfinity, "none", now);
            return;
        }

        var playerId = player.GameObjectId;
        var rw = float.PositiveInfinity;
        var tb = float.PositiveInfinity;
        var rwSource = "none";
        var tbSource = "none";
        var tbHeuristic = false;

        // 1. Castbars (only from enemies engaged with me / my party, so another
        //    group's mob in Bozja, a FATE or a far-away pack never spends cooldowns)
        var bossTargetingMe = false;
        foreach (var obj in Svc.Objects)
        {
            if (obj is not IBattleChara caster || !caster.IsHostile())
                continue;

            if (!IsEngagedWithParty(caster, playerId))
                continue;

            if (!bossTargetingMe && caster.TargetObjectId == playerId && TargetIsBoss(caster))
                bossTargetingMe = true;

            if (!caster.IsCasting)
                continue;

            var castId = caster.CastActionId;
            if (castId == 0)
                continue;

            var remaining = MathF.Max(0f, caster.TotalCastTime - caster.CurrentCastTime);
            var hasSheet = ActionSheet.TryGetValue(castId, out var sheet);

            // Raidwide: known id, or a 30y+ self-centred / ground circle
            if (!BattleData.IgnoreRaidwide(castId))
            {
                var isRaidwide = BattleData.IsRaidwide(castId) ||
                                 (hasSheet && sheet.CastType is 2 or 5 && sheet.EffectRange >= 30);
                if (isRaidwide && remaining < rw)
                {
                    rw = remaining;
                    rwSource = "castbar";
                }
            }

            // Tankbuster: known id, or a boss casting a single-target action at me
            if (caster.CastTargetObjectId == playerId)
            {
                var knownBuster = BattleData.IsTankbuster(castId);
                var isBuster = knownBuster ||
                               (hasSheet && sheet.CastType == 1 && TargetIsBoss(caster));
                if (isBuster && remaining < tb)
                {
                    tb = remaining;
                    tbSource = knownBuster ? "castbar" : "castbar (heuristic)";
                    tbHeuristic = !knownBuster;
                }
            }
        }

        // 2. VFX markers (stack markers on the party, tankbuster markers on me)
        if (rw > 0f && CheckForSharedDamageEffect(out _, out _, 6f))
        {
            rw = 0f;
            rwSource = "stack marker";
        }

        if (tb > 0f && HasIncomingTankBusterEffect())
        {
            tb = 0f;
            tbSource = "marker";
            tbHeuristic = false;
        }

        // 3. BossModReborn fight timeline
        if (All.Config.AllAutoMitTimeline && BossModTimelineIPC.IsAvailable)
        {
            var timelineRaidwide = BossModTimelineIPC.RaidwideEta();
            if (timelineRaidwide < rw)
            {
                rw = timelineRaidwide;
                rwSource = "timeline";
            }

            // The timeline does not know who the buster is aimed at; only react
            // while a boss actually has me as its target (the off-tank holding
            // an add must not pop its cooldowns for the main tank's buster).
            var timelineBuster = BossModTimelineIPC.TankbusterEta();
            if (timelineBuster < tb && bossTargetingMe)
            {
                tb = timelineBuster;
                tbSource = "timeline";
                tbHeuristic = false;
            }
        }

        Raidwide.Update(rw, rwSource, now);
        Tankbuster.Update(tb, tbSource, now);
        TankbusterIsHeuristic = tbHeuristic;
    }

    /// <summary>
    ///     Whether the current tankbuster was found by the single-target-boss-cast
    ///     heuristic rather than a known id / marker / timeline entry.
    /// </summary>
    private static bool TankbusterIsHeuristic;

    /// <summary>
    ///     Whether this enemy is fighting me or my party (engaged nameplate), or is
    ///     at least targeting me.
    /// </summary>
    private static bool IsEngagedWithParty(IBattleChara enemy, ulong playerId)
    {
        if (enemy.TargetObjectId == playerId)
            return true;

        return enemy.GetNameplateKind() is NameplateKind.HostileEngagedSelfDamaged
            or NameplateKind.HostileEngagedSelfUndamaged;
    }

    #endregion

    #region Actuation

    private static readonly List<uint> Candidates = new(8);

    /// <summary>
    ///     Replaces the pressed combo action with a mitigation action when one
    ///     is due. Only fires in weave windows, so GCDs are never delayed.
    /// </summary>
    /// <param name="action">
    ///     Set to the mitigation action when the return is <see langword="true" />.
    /// </param>
    internal static bool TryGet(ref uint action)
    {
        if (!IsEnabled(Preset.ALL_AutoMitigation))
            return false;

        if (!Player.Available || InPvP() || !InCombat())
            return false;

        Refresh();

        var raidwideDue = All.Config.AllAutoMitRaidwide &&
                          Raidwide.Eta <= All.Config.AllAutoMitRaidwideLead;
        var busterDue = All.Config.AllAutoMitTankbuster &&
                        Tankbuster.Eta <= All.Config.AllAutoMitTankbusterLead;
        if (!raidwideDue && !busterDue)
            return false;

        if (All.Config.AllAutoMitBossOnly && !InBossEncounter())
            return false;

        if (!CanWeave())
            return false;

        var job = Player.Job;

        // Personal mitigation for a buster aimed at me comes first (tanks only).
        if (busterDue && job.IsTank())
        {
            Candidates.Clear();
            AddTankbusterCandidates(job, Candidates);
            if (TrySelect(Tankbuster, TankbusterBudget, Candidates, out action))
                return true;
        }

        if (raidwideDue)
        {
            Candidates.Clear();
            AddRaidwideCandidates(job, Candidates);
            if (TrySelect(Raidwide, All.Config.AllAutoMitRaidwideBudget, Candidates, out action))
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Picks the action to press for an event: keep returning an action that
    ///     was already handed out but is still usable (not pressed yet), otherwise
    ///     hand out the highest-priority candidate while the event budget allows.
    /// </summary>
    private static bool TrySelect(Channel channel, int budget, List<uint> candidates, out uint action)
    {
        foreach (var candidate in candidates)
        {
            if (!channel.Fired.Contains(candidate))
                continue;

            action = candidate;
            return true;
        }

        if (candidates.Count > 0 && channel.Fired.Count < Math.Max(1, budget))
        {
            action = candidates[0];
            channel.Fired.Add(action);
            return true;
        }

        action = 0;
        return false;
    }

    private static void AddReady(List<uint> list, uint actionId)
    {
        if (actionId != 0 && actionId.LevelChecked() && ActionReady(actionId))
            list.Add(actionId);
    }

    /// <summary>Tank reaction to a tankbuster: short mit, then one big mit.</summary>
    private static void AddTankbusterCandidates(Job job, List<uint> list)
    {
        var player = LocalPlayer!;
        // A single-target boss cast aimed at me is usually a buster, but can be a
        // debuff / tether; optionally keep the big cooldowns for confirmed ones.
        var shortOnly = TankbusterIsHeuristic && All.Config.AllAutoMitTankbusterShortOnly;

        switch (job)
        {
            case Job.PLD when GetJobGauge<PLDGauge>().OathGauge >= 50:
                AddReady(list, OriginalHook(PLD.Sheltron)); // Holy Sheltron
                break;
            case Job.WAR:
                AddReady(list, OriginalHook(WAR.RawIntuition)); // Bloodwhetting
                break;
            case Job.DRK when player.CurrentMp >= 3000:
                AddReady(list, DRK.BlackestNight);
                break;
            case Job.GNB:
                AddReady(list, OriginalHook(GNB.HeartOfStone)); // Heart of Corundum
                break;
        }

        if (shortOnly || BigMitigationActive(job))
            return;

        AddReady(list, job switch
        {
            Job.PLD => OriginalHook(PLD.Sentinel), // Guardian
            Job.WAR => OriginalHook(WAR.Vengeance), // Damnation
            Job.DRK => OriginalHook(DRK.ShadowWall), // Shadowed Vigil
            Job.GNB => OriginalHook(GNB.Nebula), // Great Nebula
            _ => 0u,
        });
        AddReady(list, RoleActions.Tank.Rampart);
    }

    /// <summary>Whether a 30-40% mitigation (or Rampart) is already running.</summary>
    private static bool BigMitigationActive(Job job) => job switch
    {
        Job.PLD => LocalPlayer!.HasStatusEffects([PLD.Buffs.Sentinel, PLD.Buffs.Guardian, RoleActions.Tank.Buffs.Rampart]),
        Job.WAR => LocalPlayer!.HasStatusEffects([WAR.Buffs.Vengeance, WAR.Buffs.Damnation, RoleActions.Tank.Buffs.Rampart]),
        Job.DRK => LocalPlayer!.HasStatusEffects([DRK.Buffs.ShadowWall, DRK.Buffs.ShadowedVigil, RoleActions.Tank.Buffs.Rampart]),
        Job.GNB => LocalPlayer!.HasStatusEffects([GNB.Buffs.Nebula, GNB.Buffs.GreatNebula, RoleActions.Tank.Buffs.Rampart]),
        _ => false,
    };

    /// <summary>Whether any tank's party-wide mitigation is already on me.</summary>
    private static bool PartyMitigationActive() =>
        LocalPlayer!.HasStatusEffects([DivineVeilBarrier, WAR.Buffs.ShakeItOff, DRK.Buffs.DarkMissionary, GNB.Buffs.HeartOfLight],
            anyOwner: true);

    /// <summary>Role reaction to a raidwide, highest priority first.</summary>
    private static void AddRaidwideCandidates(Job job, List<uint> list)
    {
        switch (job)
        {
            case Job.PLD or Job.WAR or Job.DRK or Job.GNB:
                if (HasBattleTarget() && RoleActions.Tank.CanReprisal(enemyCount: 1))
                    list.Add(RoleActions.Tank.Reprisal);
                if (!PartyMitigationActive())
                    AddReady(list, job switch
                    {
                        Job.PLD => PLD.DivineVeil,
                        Job.WAR => WAR.ShakeItOff,
                        Job.DRK => DRK.DarkMissionary,
                        Job.GNB => GNB.HeartOfLight,
                        _ => 0u,
                    });
                break;

            case Job.MNK or Job.DRG or Job.NIN or Job.SAM or Job.RPR or Job.VPR:
                if (HasBattleTarget() && RoleActions.Melee.CanFeint())
                    list.Add(RoleActions.Melee.Feint);
                AddSelfHeals(list, melee: true);
                break;

            case Job.BRD or Job.MCH or Job.DNC:
                var rangedMit = job switch
                {
                    Job.BRD => BRD.Troubadour,
                    Job.MCH => MCH.Tactician,
                    Job.DNC => DNC.ShieldSamba,
                    _ => 0u,
                };
                if (!LocalPlayer!.HasStatusEffects([BRD.Buffs.Troubadour, MCH.Buffs.Tactician, DNC.Buffs.ShieldSamba], anyOwner: true))
                    AddReady(list, rangedMit);
                AddSelfHeals(list, melee: false);
                break;

            case Job.BLM or Job.SMN or Job.RDM or Job.PCT:
                if (HasBattleTarget() && RoleActions.Caster.CanAddle())
                    list.Add(RoleActions.Caster.Addle);
                switch (job)
                {
                    case Job.RDM when !LocalPlayer!.HasStatus(RDM.Buffs.MagickBarrier, true):
                        AddReady(list, RDM.MagickBarrier);
                        break;
                    case Job.BLM:
                        AddReady(list, BLM.Manaward);
                        break;
                    case Job.PCT:
                        AddReady(list, PCT.TemperaCoat);
                        break;
                    case Job.SMN:
                        AddReady(list, SMN.RadiantAegis);
                        break;
                }
                break;

            case Job.WHM:
                AddReady(list, WHM.Temperance);
                break;
            case Job.SCH:
                AddReady(list, SCH.Expedient);
                break;
            case Job.SGE:
                AddReady(list, SGE.Kerachole);
                AddReady(list, SGE.Holos);
                break;
            case Job.AST:
                AddReady(list, AST.CollectiveUnconscious);
                break;
        }
    }

    /// <summary>Second Wind / Bloodbath when low and damage is on the way.</summary>
    private static void AddSelfHeals(List<uint> list, bool melee)
    {
        if (!All.Config.AllAutoMitHeals)
            return;

        int threshold = All.Config.AllAutoMitHealHP;
        if (RoleActions.Physical.CanSecondWind(threshold))
            list.Add(RoleActions.Physical.SecondWind);
        if (melee && RoleActions.Melee.CanBloodBath(threshold))
            list.Add(RoleActions.Melee.Bloodbath);
    }

    #endregion

    #region Debug

    private static string Describe(Channel channel) =>
        float.IsPositiveInfinity(channel.Eta)
            ? "none"
            : $"{channel.Eta:0.0}s ({channel.Source}, handed out {channel.Fired.Count})";

    internal static string DebugRaidwide => Describe(Raidwide);
    internal static string DebugTankbuster => Describe(Tankbuster);

    internal static string DebugTimeline =>
        !BossModTimelineIPC.IsAvailable
            ? "BossModReborn not loaded"
            : $"module: {BossModTimelineIPC.ModuleActive()}, " +
              $"raidwide {BossModTimelineIPC.RaidwideEta():0.0}s, " +
              $"tankbuster {BossModTimelineIPC.TankbusterEta():0.0}s" +
              (BossModTimelineIPC.LastError is { } err ? $" (IPC error: {err})" : "");

    #endregion
}
