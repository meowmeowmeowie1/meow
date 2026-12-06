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
using System.Linq;
using System.Numerics;
using WrathCombo.Core;
using WrathCombo.Data;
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

    /// <summary>Self-heals allowed per raidwide (Second Wind + Bloodbath).</summary>
    private const int HealBudget = 2;

    /// <summary>
    ///     How long after a tankbuster marker appears the hit is assumed to land
    ///     when no castbar gives a better answer (lock-on markers resolve ~5-8s in).
    /// </summary>
    private const float MarkerAssumedLead = 5f;

    /// <summary>Stack markers further away than this are somebody else's stack.</summary>
    private const float StackMarkerRange = 6f;

    /// <summary>
    ///     Collective Unconscious' ring (and its 10% mitigation) lasts 5s, so it
    ///     is only handed out once the hit is this close.
    /// </summary>
    private const float CollectiveUnconsciousWindow = 4f;

    /// <summary>Divine Veil's barrier status (PLD has no constant for it).</summary>
    internal const ushort DivineVeilBarrier = 1362;

    /// <summary>The game's "no object" id (ground-targeted casts).</summary>
    internal const ulong InvalidObjectId = 0xE0000000;

    /// <summary>
    ///     Extra reach granted to a self-centred circle before it is ruled out as
    ///     unable to hit me (hit tests are not exact on our side).
    /// </summary>
    private const float CircleReachSlack = 2f;

    /// <summary>
    ///     A castbar / timeline time that shows up within this many seconds of a
    ///     marker-only ETA, for a hit at most <see cref="MaxRefineEta" /> away,
    ///     is the same hit getting a real time, not a new one.
    /// </summary>
    private const float RefineWindow = 8f;

    private const float MaxRefineEta = 10f;

    /// <summary>
    ///     How far past zero a castbar countdown may project before it counts as
    ///     having landed (so any positive time seen after it is the next hit).
    ///     Absorbs the jitter between the bar filling and the cast being gone.
    /// </summary>
    private const float ExpiredSlack = 0.5f;

    #region Detection

    /// <summary>One action handed out for an event.</summary>
    private sealed class HandOut
    {
        /// <summary>Charges the action had when it was handed out.</summary>
        public uint Charges;

        /// <summary>When it was handed out.</summary>
        public long Tick;

        /// <summary>
        ///     Latched once the press was seen (a charge gone, or the game
        ///     reporting the action used after the hand-out), so a short recast
        ///     (Holy Sheltron) or a regenerating charge (Radiant Aegis) cannot
        ///     make it look unpressed again within the same event.
        /// </summary>
        public bool Spent;
    }

    /// <summary>
    ///     One kind of incoming damage. Remembers which actions were already
    ///     handed out for the current event so a single raidwide does not burn
    ///     every cooldown; the event is considered over when the ETA jumps up
    ///     (a new cast / timeline entry), its countdown ran out, or the ETA
    ///     disappeared in between.
    /// </summary>
    private sealed class Channel
    {
        public float Eta = float.PositiveInfinity;
        public string Source = "none";

        /// <summary>Actions handed out this event.</summary>
        public readonly Dictionary<uint, HandOut> Fired = [];

        /// <summary>Bumped every time a new event starts.</summary>
        public int Generation;

        private float _lastFinite = float.PositiveInfinity;
        private long _lastSeen = -1;
        private long _eventStart = -1;
        private bool _lastWeak;
        private bool _lastCastbar;
        private bool _ended;

        /// <param name="eta">Seconds until the hit, +∞ for none.</param>
        /// <param name="source">Where the ETA came from (debug display).</param>
        /// <param name="weakTiming">
        ///     The ETA is a guess from a marker rather than a castbar / timeline
        ///     time. A precise time that then shows up for the same hit refines
        ///     the running event instead of starting (and funding) a new one.
        /// </param>
        /// <param name="markerUp">
        ///     The channel's marker (stack / tankbuster VFX) is currently shown.
        ///     A precise time may only refine a marker event while the marker is
        ///     still up: a marker stays for the whole cast of its own hit, so a
        ///     castbar seen after it went away is the next hit, however sparsely
        ///     the evaluation ran in between.
        /// </param>
        /// <param name="castbarUp">
        ///     A castbar backed this reading. Only a castbar is authoritative
        ///     about when the hit lands, so only a castbar countdown that ran out
        ///     closes its event; a timeline prediction can simply be early.
        /// </param>
        /// <param name="now">Current tick.</param>
        public void Update(float eta, string source, bool weakTiming, bool markerUp, bool castbarUp, long now)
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

            // Compare against where the previous countdown would be by now, so a
            // gap in evaluation (Performance Mode, button not on a hotbar) does
            // not look like a new event while a genuinely later cast still does.
            var elapsed = _lastSeen < 0 ? 0f : (now - _lastSeen) / 1000f;
            var projected = _lastFinite - elapsed;

            // A castbar that ran out during the gap has landed: any positive
            // time seen after it is the next hit, even one that is almost over
            // when first seen. A timeline prediction that ran out may just have
            // been early, and a marker's "now" is no countdown at all, so neither
            // expires; nor does a reading of exactly 0 start a new hit (a
            // finished castbar can still read 0 for a moment).
            var expired = _lastCastbar && eta > 0f && projected < -ExpiredSlack;

            // Otherwise a time well past the projection is a new hit. The
            // projection is clamped at 0 here: a marker that keeps saying "now"
            // must not count as a new hit on every sparse evaluation.
            var later = eta > MathF.Max(0f, projected) + 1.5f;

            // A marker usually shows before (or as) the castbar of the same hit;
            // the castbar then merely puts a real time on it - while the marker
            // is still up. Once it is gone, the castbar is the next hit.
            var refined = later && _lastWeak && !weakTiming && markerUp &&
                          eta <= MaxRefineEta &&
                          (now - _eventStart) / 1000f <= RefineWindow;

            if (_ended || _lastSeen < 0 || expired || (later && !refined))
            {
                Fired.Clear();
                Generation++;
                _eventStart = now;
            }

            _ended = false;
            _lastFinite = eta;
            _lastSeen = now;
            _lastWeak = weakTiming;
            _lastCastbar = castbarUp;
        }
    }

    private static readonly Channel Raidwide = new();
    private static readonly Channel Tankbuster = new();

    /// <summary>Self-heal hand-outs; follows the raidwide channel's events.</summary>
    private static readonly Channel Heals = new();
    private static int _healGeneration = -1;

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
            Raidwide.Update(float.PositiveInfinity, "none", false, false, false, now);
            Tankbuster.Update(float.PositiveInfinity, "none", false, false, false, now);
            MitigationPlans.Due.Clear();
            return;
        }

        var playerId = player.GameObjectId;
        var rw = float.PositiveInfinity;
        var tb = float.PositiveInfinity;
        var rwSource = "none";
        var tbSource = "none";
        var tbHeuristic = false;

        // 1. Castbars. Known ids count from any hostile (raidwides are often cast
        //    by invisible helper actors that never hold enmity). The shape-based
        //    heuristics are limited to enemies fighting me / my party, or to any
        //    enemy inside an instanced duty. Field operations (Bozja, Eureka,
        //    Occult Crescent) are duties full of other groups' fights, so they
        //    keep the engagement requirement, and a self-centred circle only
        //    counts if it can actually reach me; so another group's mob, a FATE
        //    or a far-away pack never spends cooldowns.
        var inDuty = InDuty() && !ContentCheck.IsInFieldOperations;
        var bossTargetingMe = false;
        var job = Player.Job.GetUpgradedJob();
        MitigationPlans.BeginScan(now, (uint)Svc.ClientState.TerritoryType, job, playerId);
        foreach (var obj in Svc.Objects)
        {
            if (obj is not IBattleChara caster || !caster.IsHostile())
                continue;

            var targetingMe = caster.TargetObjectId == playerId;
            if (caster.TargetObjectId is not (0 or InvalidObjectId) && TargetIsBoss(caster))
            {
                bossTargetingMe |= targetingMe;
                MitigationPlans.ObserveBossTarget(caster.TargetObjectId);
            }

            if (!caster.IsCasting)
                continue;

            var castId = caster.CastActionId;
            if (castId == 0)
                continue;

            var relevant = inDuty || targetingMe || IsEngagedWithParty(caster);
            var remaining = MathF.Max(0f, caster.TotalCastTime - caster.CurrentCastTime);
            var hasSheet = ActionSheet.TryGetValue(castId, out var sheet);

            // Fight plans key on specific casts, whoever casts them.
            MitigationPlans.ObserveCast(caster, castId, remaining);

            // Where the cast is aimed: 0 / the "no object" id / the caster itself
            // mean a self or ground cast; anything else is a specific object.
            var castTarget = caster.CastTargetObjectId;
            var castAtSomeone = castTarget != 0 && castTarget != InvalidObjectId &&
                                castTarget != caster.GameObjectId;

            // Raidwide: known id, or a 30y+ circle / ground circle. A CastType 2
            // circle is centred on the cast target (the caster for self casts, a
            // helper at the arena centre or a player otherwise), so that is where
            // the reach test is centred; an unresolvable target is let through.
            if (!BattleData.IgnoreRaidwide(castId))
            {
                var centre = castAtSomeone ? castTarget.GetObject() : caster;
                var isRaidwide = BattleData.IsRaidwide(castId) ||
                                 (relevant && hasSheet && sheet.CastType is 2 or 5 && sheet.EffectRange >= 30 &&
                                  (sheet.CastType != 2 || centre is null ||
                                   CircleReachesMe(centre, sheet.EffectRange, player)));
                if (isRaidwide && remaining < rw)
                {
                    rw = remaining;
                    rwSource = "castbar";
                }
            }

            // Tankbuster: a known id aimed at me, or a boss casting a single-target
            // action at me. A cast aimed at a specific player lands on that player
            // whatever the caster's current target is (enmity can move mid-cast);
            // self / untargeted casts (cones, lines, point-blanks) land on the
            // caster's current target.
            var aimedAtMe = castAtSomeone ? castTarget == playerId : targetingMe;
            var knownBuster = aimedAtMe && BattleData.IsTankbuster(castId);
            var isBuster = knownBuster ||
                           (castTarget == playerId &&
                            hasSheet && sheet.CastType == 1 && TargetIsBoss(caster));
            if (isBuster && remaining < tb)
            {
                tb = remaining;
                tbSource = knownBuster ? "castbar" : "castbar (heuristic)";
                tbHeuristic = !knownBuster;
            }
        }

        BossTargetingMe = bossTargetingMe;
        MitigationPlans.EndScan(now, playerId, job);

        // Whether a castbar backed each reading: the only countdown that is
        // authoritative about when the hit lands.
        var rwCastbar = !float.IsPositiveInfinity(rw);
        var tbCastbar = !float.IsPositiveInfinity(tb);

        // 2. VFX markers. A marker is up for the whole cast, so it only sets the
        //    ETA when no castbar already gave a precise one (it must not pull the
        //    ETA to 0 and bypass the lead time). Whether it is up at all is
        //    always passed on, so the channel can tell a castbar that refines
        //    the marker's hit from one that belongs to the next hit.
        var rwWeak = false;
        var tbWeak = false;
        var stackUp = CheckForSharedDamageEffect(out var multiHit, out _, out var stackTarget, StackMarkerRange) &&
                      IsMyStack(stackTarget, playerId, multiHit);
        if (stackUp && float.IsPositiveInfinity(rw))
        {
            rw = 0f;
            rwSource = "stack marker";
            rwWeak = true;
        }

        var busterMarkerUp = HasIncomingTankBusterEffect(out var markerAge);
        if (busterMarkerUp && float.IsPositiveInfinity(tb))
        {
            // No castbar to go by: estimate the hit from how long the marker has
            // been up, so the (short) mitigation is not popped the moment it shows.
            tb = float.IsNaN(markerAge) ? 0f : MathF.Max(0f, MarkerAssumedLead - markerAge);
            tbSource = "marker";
            tbHeuristic = false;
            tbWeak = true;
        }

        // 3. BossModReborn fight timeline
        if (All.Config.AllAutoMitTimeline && BossModTimelineIPC.IsAvailable)
        {
            var timelineRaidwide = BossModTimelineIPC.RaidwideEta();
            if (timelineRaidwide < rw)
            {
                rw = timelineRaidwide;
                rwSource = "timeline";
                rwWeak = false;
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
                tbWeak = false;
            }
        }

        Raidwide.Update(rw, rwSource, rwWeak, stackUp, rwCastbar, now);
        Tankbuster.Update(tb, tbSource, tbWeak, busterMarkerUp, tbCastbar, now);
        TankbusterIsHeuristic = tbHeuristic;
    }

    /// <summary>
    ///     Whether the current tankbuster was found by the single-target-boss-cast
    ///     heuristic rather than a known id / marker / timeline entry.
    /// </summary>
    private static bool TankbusterIsHeuristic;

    /// <summary>Whether a boss currently has me as its target (I am its main tank).</summary>
    internal static bool BossTargetingMe { get; private set; }

    /// <summary>Whether this enemy is fighting me or my party (engaged nameplate).</summary>
    private static bool IsEngagedWithParty(IBattleChara enemy) =>
        enemy.GetNameplateKind() is NameplateKind.HostileEngagedSelfDamaged
            or NameplateKind.HostileEngagedSelfUndamaged;

    /// <summary>
    ///     Whether a stack marker is one I am part of: on me, or within
    ///     <see cref="StackMarkerRange" /> on a party member, on a helper NPC /
    ///     marker object, or on anyone for a multi-hit (raid-wide) stack. The
    ///     shared helper applies no distance filter when only one marker exists,
    ///     hence the range check here.
    /// </summary>
    private static bool IsMyStack(IGameObject? target, ulong playerId, bool multiHit) =>
        target is not null &&
        (target.GameObjectId == playerId ||
         (target.IsWithinRange(StackMarkerRange) &&
          (multiHit || target.IsInParty() || target is IBattleNpc)));

    /// <summary>
    ///     Whether a circle of this radius centred on <paramref name="centre" />
    ///     reaches me (a far-away pack's point-blank AoE is not my raidwide).
    /// </summary>
    private static bool CircleReachesMe(IGameObject centre, float radius, IGameObject player)
    {
        var dx = centre.Position.X - player.Position.X;
        var dz = centre.Position.Z - player.Position.Z;
        return MathF.Sqrt(dx * dx + dz * dz) <= radius + player.HitboxRadius + CircleReachSlack;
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

        // Never let a mitigation problem cost the rotation: an exception here
        // would make Wrath fall back to the plain button (and log every frame).
        var original = action;
        try
        {
            return TryGetCore(ref action);
        }
        catch (Exception ex)
        {
            action = original;
            if (EzThrottler.Throttle("AutoMitigation.Error", 10000))
                Svc.Log.Error(ex, "[AutoMit] Mitigation skipped after an error; the rotation continues");
            return false;
        }
    }

    private static bool TryGetCore(ref uint action)
    {
        if (!Player.Available || InPvP())
            return false;
        if (!InCombat())
            return TryGetPrepull(ref action);

        Refresh();

        // Base classes (GLA, PGL, ...) use their job's kit
        var job = Player.Job.GetUpgradedJob();

        // Passage of Arms is a channel: any other action ends it. While a
        // planned one is up and its hit is still coming, hold every button.
        if (job == Job.PLD && Environment.TickCount64 < _wingsHoldUntil &&
            (LocalPlayer!.HasStatus(PLD.Buffs.PassageOfArms) || JustUsed(PLD.PassageOfArms, 0.5f)))
        {
            action = All.Cease;
            return true;
        }

        // Improvisation also channels: hold the buttons while dancing and
        // finish (the party barrier) just before the hit it was planned for.
        if (job == Job.DNC && Environment.TickCount64 < _improvHoldUntil &&
            OriginalHook(DNC.Improvisation) == ImprovisedFinish)
        {
            action = Environment.TickCount64 >= _improvFinishAt && ActionReady(ImprovisedFinish)
                ? ImprovisedFinish
                : All.Cease;
            return true;
        }

        // 0. A fight plan for this duty (ultimates): the sheet decides which
        //    cooldown goes on which hit; the generic reaction fills in the rest,
        //    without the cooldowns the plan assigns ("plan only").
        _reserved = null;
        if (All.Config.AllAutoMitPlans && MitigationPlans.ActivePlan is { } plan && MitigationPlans.CoversJob(plan, job))
        {
            if (TryGetPlanned(job, action, ref action))
                return true;
            if (All.Config.AllAutoMitPlanOnly)
                _reserved = MitigationPlans.ReservedFor(job);
        }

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

        // Personal mitigation for a buster aimed at me comes first (tanks only).
        if (busterDue && job.IsTank())
        {
            Candidates.Clear();
            AddTankbusterCandidates(job, Candidates);
            RemoveReserved(Candidates);
            if (TrySelect(Tankbuster, TankbusterBudget, Candidates, out action))
                return true;
        }

        if (raidwideDue)
        {
            Candidates.Clear();
            AddRaidwideCandidates(job, Candidates);
            RemoveReserved(Candidates);
            if (TrySelect(Raidwide, All.Config.AllAutoMitRaidwideBudget, Candidates, out action))
                return true;

            // Self-heals have their own slot, so they are not crowded out by the
            // role mitigation at the default budget of one.
            if (All.Config.AllAutoMitHeals && (job.IsMeleeDps() || job.IsPhysicalRangedDps()))
            {
                if (_healGeneration != Raidwide.Generation)
                {
                    Heals.Fired.Clear();
                    _healGeneration = Raidwide.Generation;
                }

                Candidates.Clear();
                AddSelfHeals(Candidates, melee: job.IsMeleeDps());
                RemoveReserved(Candidates);
                if (TrySelect(Heals, HealBudget, Candidates, out action))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     With "plan only": the actions the active plan assigns to this job.
    ///     The generic reaction does not spend them, so they are there for the
    ///     hits the plan put them on; everything else (other cooldowns, the
    ///     self-heals) still reacts as usual.
    /// </summary>
    private static HashSet<uint>? _reserved;

    private static void RemoveReserved(List<uint> candidates)
    {
        if (_reserved is not { Count: > 0 } reserved)
            return;
        for (var i = candidates.Count - 1; i >= 0; i--)
        {
            var candidate = candidates[i];
            var isReserved = reserved.Contains(candidate);
            if (!isReserved)
                foreach (var baseId in reserved)
                    if (OriginalHook(baseId) == candidate)
                    {
                        isReserved = true;
                        break;
                    }

            if (isReserved)
                candidates.RemoveAt(i);
        }
    }

    /// <summary>Hand-outs per plan row occurrence (see <see cref="MitigationPlans.PlanDue.Key" />).</summary>
    private static readonly Dictionary<string, Channel> PlanChannels = [];

    private static readonly List<string> StaleKeys = [];
    private static int _planCleanupScan = -1;

    /// <summary>Until when a planned Passage of Arms is held (its hit, plus a moment).</summary>
    private static long _wingsHoldUntil;

    /// <summary>A planned Improvisation: hold until, and finish from (just before its hit).</summary>
    private static long _improvHoldUntil, _improvFinishAt;

    /// <summary>Since when the GCD has been ready and unused (0 = it is rolling).</summary>
    private static long _gcdIdleSince;

    private const uint ImprovisedFinish = 25789;

    /// <summary>
    ///     The GCD is ready but this button has no GCD to press now (no enemy
    ///     targeted, the boss is untargetable, or it is out of reach): an oGCD
    ///     delays nothing.
    /// </summary>
    private static bool GcdUnusable(uint pressed)
    {
        if (RemainingGCD > 0f)
            return false;
        // The GCD has been ready and unused for a while: an oGCD delays nothing.
        var idle = _gcdIdleSince != 0 && Environment.TickCount64 - _gcdIdleSince > 1500;
        // Wrath's one-button custom actions (Single Target / AoE DPS) and any
        // button the game data does not know: their GCD is unknown here.
        if (pressed >= All.SingleTargetDPS)
            return idle;
        var gcd = OriginalHook(pressed);
        if (!ActionSheet.TryGetValue(gcd, out var sheet))
            return idle;
        if (GetAttackType(gcd) is not (ActionAttackType.Weaponskill or ActionAttackType.Spell))
            return true; // this button has no GCD
        // An attack needs an enemy: none targeted (boss untargetable) means no
        // GCD to delay; out of reach only counts once it has gone unused (combos
        // may still have a ranged GCD).
        if (sheet.CanTargetHostile && !sheet.CanTargetSelf)
            return !HasBattleTarget() || (!InActionRange(gcd) && idle);
        // Self-centred / heal GCDs can always be pressed.
        return idle;
    }

    /// <summary>
    ///     Live plan retargets: the action, who it goes on and until when. A
    ///     retarget registered for a hand-out that is no longer shown (pressed
    ///     on another button, the hit passed, the co-tank left range) must not
    ///     redirect a later use of the same action, so the resolver only answers
    ///     while the hand-out is still being shown.
    /// </summary>
    private static readonly Dictionary<uint, (ulong Target, long Until)> PlanRetargets = [];

    private static readonly Dictionary<uint, Func<IGameObject?>> PlanResolvers = [];

    /// <summary>How long a shown retarget stays valid without being shown again.</summary>
    private const long RetargetLiveMs = 500;

    private static Func<IGameObject?> PlanResolver(uint action)
    {
        if (!PlanResolvers.TryGetValue(action, out var resolver))
            PlanResolvers[action] = resolver = [ActionRetargeting.TargetResolver] () =>
            {
                if (!PlanRetargets.TryGetValue(action, out var live) || Environment.TickCount64 > live.Until)
                    return null; // stale: the press keeps its normal target
                return Svc.Objects.SearchById(live.Target);
            };
        return resolver;
    }

    /// <summary>
    ///     Hands out the active plan's rows that are due, soonest first, each
    ///     row's actions in the order the sheet lists them.
    /// </summary>
    /// <param name="pressed">The combo action that was pressed (for retargeting).</param>
    private static bool TryGetPlanned(Job job, uint pressed, ref uint action)
    {
        var now = Environment.TickCount64;

        // Drop the records of hits that are over (once per scan, not per press).
        if (_planCleanupScan != MitigationPlans.ScanSerial)
        {
            _planCleanupScan = MitigationPlans.ScanSerial;
            if (PlanChannels.Count > 0)
            {
                StaleKeys.Clear();
                foreach (var key in PlanChannels.Keys)
                    if (!MitigationPlans.LiveKeys.Contains(key))
                        StaleKeys.Add(key);
                foreach (var key in StaleKeys)
                    PlanChannels.Remove(key);
            }

        }

        if (RemainingGCD > 0f)
            _gcdIdleSince = 0;
        else if (_gcdIdleSince == 0)
            _gcdIdleSince = now;

        if (MitigationPlans.Due.Count == 0)
            return false;

        var lead = All.Config.AllAutoMitPlanLead;
        bool? weaveWindow = null;
        var allowGcd = false;
        var allowOgcd = false;
        foreach (var due in MitigationPlans.Due)
        {
            if (due.Eta > (due.Entry.Lead ?? lead))
                continue;

            // oGCDs only in weave windows, GCD heals / shields only in the GCD
            // slot: GCDs are never delayed and never clipped. When the GCD is
            // not in use (boss untargetable, nothing in reach), there is no GCD
            // to delay, so oGCDs go out too.
            if (weaveWindow is null)
            {
                weaveWindow = CanWeave();
                allowOgcd = weaveWindow.Value || GcdUnusable(pressed);
                allowGcd = !weaveWindow.Value;
            }

            PlanChannels.TryGetValue(due.Key, out var channel);
            Candidates.Clear();
            MitigationPlans.AddReadyActions(due.Entry, job, due.Target, due.Eta, Candidates, allowOgcd, allowGcd,
                channel?.Fired.Keys);
            if (Candidates.Count == 0 && channel is null)
                continue;

            if (channel is null)
                PlanChannels[due.Key] = channel = new Channel();
            if (!TrySelect(channel, MitigationPlans.Budget(due.Entry, job), Candidates, out var planned))
                continue;

            // Co-tank / MT / OT rows go on that tank (actions that can only be
            // used on oneself stay on me); ground-targeted actions (Sacred
            // Soil, Asylum, Earthly Star, ...) are placed on the row's target,
            // else on me or on the boss as configured (Wrath clamps the spot to
            // the action's range).
            var target = due.Target;
            if (ActionSheet.TryGetValue(planned, out var sheet))
            {
                if (target is not null && !MitigationPlans.UsesRowTarget(sheet))
                    target = null;
                if (target is null && sheet.TargetArea)
                    target = (All.Config.AllAutoMitGroundTarget == GroundOnBoss ? GroundBoss() : null) ?? LocalPlayer;
                // Usable on myself or on an enemy (Holmgang): the plan means me;
                // the game would put it on the targeted enemy (and fail out of range).
                else if (target is null && sheet.CanTargetSelf && sheet.CanTargetHostile)
                    target = LocalPlayer;
            }

            if (target is not null)
            {
                PlanRetargets[planned] = (target.GameObjectId, now + RetargetLiveMs);
                // Keyed by the button that shows it only: pressing the action from
                // its own slot keeps the player's own target.
                action = P.ActionRetargeting.Register(planned, [pressed], PlanResolver(planned), keyAction: false);
            }
            else
            {
                // Used on me: a leftover retarget of the same action must not redirect it.
                PlanRetargets.Remove(planned);
                action = planned;
            }

            // Hold the buttons while a planned Passage of Arms channels (until just after its hit).
            if (planned == PLD.PassageOfArms)
            {
                // Through the mechanic's last hit (Hits / Interval describe the whole mechanic).
                var trig = due.Entry.Trigger;
                var tail = trig.Hits > 1 ? Math.Max(0, trig.Hits - Math.Max(1, trig.Hit)) * trig.Interval : 0f;
                _wingsHoldUntil = now + (long)((MathF.Max(0f, due.Eta) + MathF.Min(tail, 20f) + 1f) * 1000);
            }
            if (planned == DNC.Improvisation)
            {
                _improvFinishAt = now + (long)((due.Eta - 1.5f) * 1000);
                _improvHoldUntil = now + (long)((MathF.Max(0f, due.Eta) + 1f) * 1000);
            }
            return true;
        }

        return false;
    }

    private static readonly Channel PrepullChannel = new();
    private static float _prepullRemaining;
    private static long _prepullPlanCheck;
    private static MitPlanEntry? _prepullEntry;

    /// <summary>The countdown's last seconds belong to the opener's pre-cast: pre-pull actions stop here.</summary>
    private const float PrepullStopSeconds = 2f;

    /// <summary>
    ///     The plan's pre-pull actions (the Sage sheet's pre-pull shield) during
    ///     the pull countdown: from the plan lead until 2 s before the pull, each
    ///     once per countdown. An opener that runs before mitigation keeps the
    ///     button (nothing here changes it).
    /// </summary>
    private static bool TryGetPrepull(ref uint action)
    {
        if (!All.Config.AllAutoMitPlans || !CountdownActive)
        {
            if (_prepullRemaining != 0)
            {
                PrepullChannel.Fired.Clear();
                _prepullRemaining = 0;
            }

            return false;
        }

        // A new countdown: forget what the last one handed out.
        var remaining = CountdownRemaining;
        if (remaining > _prepullRemaining + 0.5f)
            PrepullChannel.Fired.Clear();
        _prepullRemaining = remaining;

        var now = Environment.TickCount64;
        if (now - _prepullPlanCheck > 1000)
        {
            _prepullPlanCheck = now;
            _prepullEntry = MitigationPlans.CurrentDutyPlan()?.PrepullEntry;
        }

        var job = Player.Job.GetUpgradedJob();
        if (_prepullEntry is not { } entry || !entry.ByJob.ContainsKey(job))
            return false;
        if (remaining > (entry.Lead ?? All.Config.AllAutoMitPlanLead) || remaining < PrepullStopSeconds)
            return false;

        // Out of combat no GCD is rolling: oGCDs and GCD shields both go.
        Candidates.Clear();
        MitigationPlans.AddReadyActions(entry, job, null, remaining, Candidates, true, true, PrepullChannel.Fired.Keys);
        if (Candidates.Count == 0 && PrepullChannel.Fired.Count == 0)
            return false;
        if (!TrySelect(PrepullChannel, MitigationPlans.Budget(entry, job), Candidates, out var planned))
            return false;
        PlanRetargets.Remove(planned);
        action = planned;
        return true;
    }

    /// <summary><see cref="All.Config.AllAutoMitGroundTarget" /> value: place ground-targeted actions on the boss.</summary>
    internal const int GroundOnBoss = 1;

    /// <summary>
    ///     The boss to place ground-targeted actions on: my target if it is a
    ///     boss, else the nearest targetable boss, else my hostile target.
    /// </summary>
    private static IGameObject? GroundBoss()
    {
        var current = CurrentTarget;
        if (current is { IsDead: false } && current.IsHostile() && TargetIsBoss(current))
            return current;

        var me = LocalPlayer;
        IGameObject? nearest = null;
        var best = float.MaxValue;
        if (me is not null)
            foreach (var obj in Svc.Objects)
            {
                if (obj is not IBattleChara { IsDead: false, IsTargetable: true } enemy || !enemy.IsHostile() ||
                    !TargetIsBoss(enemy))
                    continue;
                var distance = Vector3.Distance(me.Position, enemy.Position);
                if (distance < best)
                {
                    best = distance;
                    nearest = enemy;
                }
            }

        return nearest ?? (current is { IsDead: false } && current.IsHostile() ? current : null);
    }

    /// <summary>
    ///     Picks the action to press for an event: keep returning an action that
    ///     was handed out but not pressed yet while it still qualifies, give its
    ///     budget back if it stopped qualifying before being pressed, otherwise
    ///     hand out the highest-priority candidate not yet handed out this event
    ///     while the event budget allows.
    /// </summary>
    private static bool TrySelect(Channel channel, int budget, List<uint> candidates, out uint action)
    {
        uint refund = 0;
        foreach (var (handedOut, handOut) in channel.Fired)
        {
            if (!handOut.Spent && WasPressed(handedOut, handOut))
                handOut.Spent = true;
            if (handOut.Spent)
                continue;

            if (candidates.Contains(handedOut))
            {
                action = handedOut;
                return true;
            }

            // Still ready but no longer a candidate (target lost, gauge dropped,
            // somebody else applied it): it was never used, so do not count it.
            refund = handedOut;
        }

        if (refund != 0)
            channel.Fired.Remove(refund);

        if (channel.Fired.Count < Math.Max(1, budget))
        {
            foreach (var candidate in candidates)
            {
                // Already pressed this event: a multi-charge action (Radiant
                // Aegis) is still "ready", but its shield would only refresh.
                // Eukrasia is the exception: each Eukrasian shield of a plan row
                // needs its own press (the plan only offers it again while one
                // of the row's shields is still not out).
                if (channel.Fired.TryGetValue(candidate, out var prior) &&
                    !(candidate == SGE.Eukrasia && prior.Spent))
                    continue;

                action = candidate;
                channel.Fired[candidate] = new HandOut
                {
                    Charges = GetRemainingCharges(candidate),
                    Tick = Environment.TickCount64,
                };
                return true;
            }
        }

        action = 0;
        return false;
    }

    /// <summary>
    ///     Whether a handed-out action was pressed: a charge (or the single use)
    ///     is gone, or the game reported the action used after the hand-out.
    /// </summary>
    private static bool WasPressed(uint actionId, HandOut handOut) =>
        GetRemainingCharges(actionId) < handOut.Charges ||
        (ActionTimestamps.TryGetValue(actionId, out var used) && used >= handOut.Tick);

    private static void AddReady(List<uint> list, uint actionId)
    {
        if (actionId != 0 && actionId.LevelChecked() && ActionReady(actionId))
            list.Add(actionId);
    }

    /// <summary>Tank reaction to a tankbuster: short mit, then one big mit.</summary>
    private static void AddTankbusterCandidates(Job job, List<uint> list)
    {
        // Nothing is worth spending on a hit an invulnerability already covers.
        if (InvulnActive(job))
            return;

        var player = LocalPlayer!;
        // A single-target boss cast aimed at me is usually a buster, but can be a
        // debuff / tether; optionally keep the big cooldowns for confirmed ones.
        var shortOnly = TankbusterIsHeuristic && All.Config.AllAutoMitTankbusterShortOnly;

        // The short mitigations are one-per-hit as well: never hand one out
        // while its own status is still running.
        switch (job)
        {
            case Job.PLD when GetJobGauge<PLDGauge>().OathGauge >= 50 &&
                              !player.HasStatusEffects([PLD.Buffs.Sheltron, PLD.Buffs.HolySheltron]):
                AddReady(list, OriginalHook(PLD.Sheltron)); // Holy Sheltron
                break;
            case Job.WAR when !player.HasStatusEffects([WAR.Buffs.RawIntuition, WAR.Buffs.BloodwhettingDefenseLong]):
                AddReady(list, OriginalHook(WAR.RawIntuition)); // Bloodwhetting
                break;
            case Job.DRK when player.CurrentMp >= 3000 && !player.HasStatus(DRK.Buffs.BlackestNightShield):
                AddReady(list, DRK.BlackestNight);
                break;
            case Job.GNB when !player.HasStatusEffects([GNB.Buffs.HeartOfStone, GNB.Buffs.HeartOfCorundum]):
                AddReady(list, OriginalHook(GNB.HeartOfStone)); // Heart of Corundum
                break;
        }

        if (shortOnly)
            return;

        var bigMit = job switch
        {
            Job.PLD => OriginalHook(PLD.Sentinel), // Guardian
            Job.WAR => OriginalHook(WAR.Vengeance), // Damnation
            Job.DRK => OriginalHook(DRK.ShadowWall), // Shadowed Vigil
            Job.GNB => OriginalHook(GNB.Nebula), // Great Nebula
            _ => 0u,
        };

        // One big mitigation per hit: the status check covers its duration, the
        // JustUsed check covers the gap between the press and the status packet
        // (ActionReady is already false, but the buff is not on me yet).
        if (BigMitigationActive(job) || JustUsed(bigMit) || JustUsed(RoleActions.Tank.Rampart))
            return;

        AddReady(list, bigMit);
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

    /// <summary>Whether the tank's invulnerability is running.</summary>
    private static bool InvulnActive(Job job) => job switch
    {
        Job.PLD => LocalPlayer!.HasStatus(PLD.Buffs.HallowedGround),
        Job.WAR => LocalPlayer!.HasStatus(WAR.Buffs.Holmgang),
        Job.DRK => LocalPlayer!.HasStatusEffects([DRK.Buffs.LivingDead, DRK.Buffs.WalkingDead, DRK.Buffs.UndeadRebirth]),
        Job.GNB => LocalPlayer!.HasStatus(GNB.Buffs.Superbolide),
        _ => false,
    };

    /// <summary>Whether any tank's party-wide mitigation is already on me.</summary>
    private static bool PartyMitigationActive() =>
        LocalPlayer!.HasStatusEffects([DivineVeilBarrier, WAR.Buffs.ShakeItOff, DRK.Buffs.DarkMissionary, GNB.Buffs.HeartOfLight],
            anyOwner: true);

    /// <summary>
    ///     Shake It Off removes Thrill of Battle, Vengeance / Damnation and
    ///     Bloodwhetting for a 2% barrier each; never trade those away.
    /// </summary>
    private static bool SafeToShakeItOff() =>
        !LocalPlayer!.HasStatusEffects([WAR.Buffs.ThrillOfBattle, WAR.Buffs.Vengeance, WAR.Buffs.Damnation, WAR.Buffs.BloodwhettingDefenseLong]);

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
                        Job.WAR when SafeToShakeItOff() => WAR.ShakeItOff,
                        Job.DRK => DRK.DarkMissionary,
                        Job.GNB => GNB.HeartOfLight,
                        _ => 0u,
                    });
                break;

            case Job.MNK or Job.DRG or Job.NIN or Job.SAM or Job.RPR or Job.VPR:
                if (HasBattleTarget() && RoleActions.Melee.CanFeint())
                    list.Add(RoleActions.Melee.Feint);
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
            case Job.AST when Raidwide.Eta <= CollectiveUnconsciousWindow:
                AddReady(list, AST.CollectiveUnconscious);
                break;
        }
    }

    /// <summary>Second Wind / Bloodbath when low and damage is on the way.</summary>
    private static void AddSelfHeals(List<uint> list, bool melee)
    {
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

    /// <summary>Debug: the active fight plan and its next due row.</summary>
    internal static string DebugPlan => MitigationPlans.Describe();

    #endregion
}
