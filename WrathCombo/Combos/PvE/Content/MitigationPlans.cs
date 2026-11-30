#region

using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Colors;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using ECommons.ImGuiMethods;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WrathCombo.Extensions;
using WrathCombo.Services;
using static WrathCombo.CustomComboNS.Functions.CustomComboFunctions;
using static WrathCombo.Data.ActionWatching;

#endregion

namespace WrathCombo.Combos.PvE.Content;

#region Plan model (mirrors the JSON files)

/// <summary>
///     A fight-specific mitigation plan transcribed from a community sheet: which
///     cooldowns go on which mechanic, per job. Shipped as embedded
///     <c>Resources/MitPlans/*.json</c> files; users can add their own next to the
///     plugin configuration.
/// </summary>
internal sealed class MitPlan
{
    public int Schema = 1;
    public string Name = "";
    public string Source = "";
    public string Fight = "";
    public uint[] Territory = [];
    public string[] Jobs = [];
    public List<MitPlanEntry> Entries = [];

    [JsonIgnore] public string FileName = "";
    [JsonIgnore] public bool UserPlan;
}

/// <summary>One row of a plan: a hit and the actions to use for it.</summary>
internal sealed class MitPlanEntry
{
    /// <summary>Stable id within the plan; the per-hit toggle is keyed on it.</summary>
    public string Id = "";

    public string Phase = "";
    public string Name = "";
    public string Time = "";
    public MitTrigger Trigger = new();

    /// <summary>MT (the hit is aimed at me), OT (it is not), or ANY.</summary>
    public string Role = "ANY";

    /// <summary>Seconds before the hit to start handing out; null = the global plan lead.</summary>
    public float? Lead;

    /// <summary>noWAR / hasWAR / noPLD / hasPLD / noDRK / hasDRK / noGNB / hasGNB.</summary>
    public string[] Conditions = [];

    /// <summary>
    ///     self; cotank (the other tank, for a tank's Intervention / The Blackest
    ///     Night / Heart of Stone / Nascent Flash); mt (the tank the boss is
    ///     attacking) or ot (the other tank), for healers' single-target cooldowns.
    ///     Ground-targeted actions (Sacred Soil, Asylum, Earthly Star, ...) are
    ///     placed on this target, or on me for self.
    /// </summary>
    public string Target = "self";

    /// <summary>Per job (PLD, WAR, ...), the action names in the order to use them.</summary>
    public Dictionary<string, string[]> Actions = new(StringComparer.OrdinalIgnoreCase);

    public string Note = "";
}

internal sealed class MitTrigger
{
    /// <summary>Action ids whose castbar announces the hit (any of).</summary>
    public uint[] Cast = [];

    /// <summary>Castbar action names, resolved to ids against the game data when no ids are given.</summary>
    public string[] CastName = [];

    /// <summary>For hits without a castbar: a preceding cast of the same script plus the delay to the hit.</summary>
    public MitAfter? After;

    /// <summary>Number of hits (1 = single).</summary>
    public int Hits = 1;

    /// <summary>Seconds between hits.</summary>
    public float Interval;

    /// <summary>Hand out for this hit number only (1-based); 0 = the first hit.</summary>
    public int Hit;
}

internal sealed class MitAfter
{
    public uint[] Cast = [];

    /// <summary>Seconds from the anchor cast's END to the first hit.</summary>
    public float Delay;

    public int Hits;
    public float Interval;
}

#endregion

/// <summary>
///     Loads mitigation plans and, every <see cref="AutoMitigation.Refresh" />,
///     turns the castbars it is shown into "this plan row is due in N seconds".
///     <see cref="AutoMitigation" /> hands out the row's actions.
/// </summary>
internal static class MitigationPlans
{
    #region Constants

    private const string ResourceMarker = ".MitPlans.";

    /// <summary>Seconds an anchor cast is remembered for "after" rows.</summary>
    private const float AnchorMemory = 150f;

    /// <summary>A hit expected within this many seconds of a known one is the same hit.</summary>
    private const float SameHitTolerance = 2.5f;

    /// <summary>Seconds after a hit until its hand-out record is dropped.</summary>
    private const float HitExpiry = 8f;

    /// <summary>"After" rows are only scheduled this far ahead (sheets are per mechanic, not per pull).</summary>
    private const float MaxLookahead = 90f;

    #endregion

    #region Loading

    private static List<MitPlan> _plans = [];
    private static bool _loaded;

    /// <summary>Problems from the last load, for the UI / Debug tab.</summary>
    internal static string LoadError { get; private set; } = "";

    internal static IReadOnlyList<MitPlan> Plans
    {
        get
        {
            EnsureLoaded();
            return _plans;
        }
    }

    internal static string UserPlanDirectory =>
        Path.Combine(Svc.PluginInterface.GetPluginConfigDirectory(), "MitPlans");

    /// <summary>Re-reads the embedded and user plan files.</summary>
    internal static void Reload()
    {
        _loaded = false;
        EnsureLoaded();
        _planTerritory = 0;
        ActivePlan = null;
        ResetState();
    }

    private static void EnsureLoaded()
    {
        if (_loaded)
            return;
        _loaded = true;

        var list = new List<MitPlan>();
        var errors = new StringBuilder();

        var assembly = typeof(MitigationPlans).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            var marker = resource.IndexOf(ResourceMarker, StringComparison.Ordinal);
            if (marker < 0 || !resource.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                using var stream = assembly.GetManifestResourceStream(resource);
                if (stream is null)
                    continue;
                using var reader = new StreamReader(stream);
                TryAdd(list, reader.ReadToEnd(), resource[(marker + ResourceMarker.Length)..], false, errors);
            }
            catch (Exception ex)
            {
                errors.AppendLine($"{resource}: {ex.Message}");
            }
        }

        try
        {
            var dir = UserPlanDirectory;
            if (Directory.Exists(dir))
                foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
                    TryAdd(list, File.ReadAllText(file), Path.GetFileName(file), true, errors);
        }
        catch (Exception ex)
        {
            errors.AppendLine($"user plans: {ex.Message}");
        }

        _plans = list.OrderBy(p => p.Fight, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        LoadError = errors.ToString().TrimEnd();
        if (LoadError.Length > 0)
            Svc.Log.Warning($"[MitPlans] {LoadError}");
        Svc.Log.Information($"[MitPlans] Loaded {_plans.Count} mitigation plan(s)");
    }

    private static void TryAdd(List<MitPlan> list, string json, string fileName, bool user, StringBuilder errors)
    {
        try
        {
            var plan = JsonConvert.DeserializeObject<MitPlan>(json);
            if (plan is null || plan.Entries.Count == 0 || plan.Territory.Length == 0)
            {
                errors.AppendLine($"{fileName}: no entries or no territory");
                return;
            }

            if (string.IsNullOrWhiteSpace(plan.Name))
                plan.Name = Path.GetFileNameWithoutExtension(fileName);
            plan.FileName = fileName;
            plan.UserPlan = user;
            Normalise(plan);

            // A user plan with the same name replaces the shipped one.
            list.RemoveAll(p => p.Name.Equals(plan.Name, StringComparison.OrdinalIgnoreCase));
            list.Add(plan);
        }
        catch (Exception ex)
        {
            errors.AppendLine($"{fileName}: {ex.Message}");
        }
    }

    private static void Normalise(MitPlan plan)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < plan.Entries.Count; i++)
        {
            var entry = plan.Entries[i];
            if (string.IsNullOrWhiteSpace(entry.Id))
                entry.Id = $"entry-{i + 1}";
            while (!seen.Add(entry.Id))
                entry.Id += "-dup";

            entry.Role = (entry.Role ?? "ANY").Trim().ToUpperInvariant();
            if (entry.Role is not ("MT" or "OT" or "ANY"))
                entry.Role = "ANY";
            entry.Target = (entry.Target ?? "self").Trim().ToLowerInvariant();
            if (entry.Target is not ("self" or "cotank" or "mt" or "ot"))
                entry.Target = "self";
            entry.Trigger ??= new MitTrigger();
            entry.Conditions ??= [];
            entry.Actions ??= new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            if (!ReferenceEquals(entry.Actions.Comparer, StringComparer.OrdinalIgnoreCase))
                entry.Actions = new Dictionary<string, string[]>(entry.Actions, StringComparer.OrdinalIgnoreCase);

            var trigger = entry.Trigger;
            trigger.Cast ??= [];
            trigger.CastName ??= [];
            if (trigger.After is { } after)
            {
                after.Cast ??= [];
                if (trigger.Hits <= 1 && after.Hits > 1)
                    trigger.Hits = after.Hits;
                if (trigger.Interval <= 0 && after.Interval > 0)
                    trigger.Interval = after.Interval;
                if (after.Cast.Length == 0)
                    trigger.After = null;
            }

            if (trigger.Hits < 1)
                trigger.Hits = 1;
            if (trigger.Hit < 0)
                trigger.Hit = 0;
        }

        if (plan.Jobs.Length == 0)
            plan.Jobs = plan.Entries.SelectMany(e => e.Actions.Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    #endregion

    #region Plan selection

    /// <summary>The plan in use for the current duty, or null.</summary>
    internal static MitPlan? ActivePlan { get; private set; }

    private static uint _planTerritory;
    private static string _planChoice = "";
    private static Job _planJob;

    /// <summary>Plans that apply to a territory.</summary>
    internal static IEnumerable<MitPlan> PlansFor(uint territory) =>
        Plans.Where(p => p.Territory.Contains(territory));

    /// <summary>Whether the plan has rows for this job.</summary>
    internal static bool CoversJob(MitPlan plan, Job job)
    {
        var name = job.ToString();
        return plan.Entries.Any(e => e.Actions.TryGetValue(name, out var actions) && actions.Length > 0);
    }

    private static void ResolveActivePlan(uint territory, Job job)
    {
        var choice = Service.Configuration.AutoMitPlanSelection.GetValueOrDefault(territory, "");
        if (_planTerritory == territory && _planChoice == choice && _planJob == job)
            return;

        _planTerritory = territory;
        _planChoice = choice;
        _planJob = job;

        var candidates = PlansFor(territory).ToList();
        ActivePlan = candidates.FirstOrDefault(p => p.Name.Equals(choice, StringComparison.OrdinalIgnoreCase))
                     ?? candidates.FirstOrDefault(p => CoversJob(p, job))
                     ?? candidates.FirstOrDefault();
        ResetState();
        IndexPlan();
    }

    /// <summary>Castbar ids (direct or anchor) the active plan cares about.</summary>
    private static readonly HashSet<uint> RelevantCasts = [];

    /// <summary>Castbar ids per entry after name resolution.</summary>
    private static readonly Dictionary<MitPlanEntry, uint[]> EntryCasts = [];

    private static void IndexPlan()
    {
        RelevantCasts.Clear();
        EntryCasts.Clear();
        if (ActivePlan is null)
            return;

        // Resolve castbar names once per plan (the sheet lookup is ~40k rows).
        var wanted = new HashSet<string>(
            ActivePlan.Entries.SelectMany(e => e.Trigger.CastName).Where(n => !string.IsNullOrWhiteSpace(n)),
            StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, List<uint>>(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count > 0)
            foreach (var (id, sheet) in ActionSheet)
            {
                var name = sheet.Name.ToString();
                if (name.Length == 0 || !wanted.Contains(name))
                    continue;
                if (!byName.TryGetValue(name, out var ids))
                    byName[name] = ids = [];
                ids.Add(id);
            }

        foreach (var entry in ActivePlan.Entries)
        {
            var ids = new HashSet<uint>(entry.Trigger.Cast);
            foreach (var name in entry.Trigger.CastName)
                if (byName.TryGetValue(name, out var resolved))
                    ids.UnionWith(resolved);
            EntryCasts[entry] = ids.ToArray();
            RelevantCasts.UnionWith(ids);
            if (entry.Trigger.After is { } after)
                RelevantCasts.UnionWith(after.Cast);
        }
    }

    #endregion

    #region Observation

    private sealed class SeenCast
    {
        public ulong Caster;
        public ulong Target;
        public float Remaining;
    }

    /// <summary>Relevant casts seen in the current scan.</summary>
    private static readonly Dictionary<uint, SeenCast> Casting = [];

    /// <summary>Tick at which a relevant cast ended (or will end), by cast id.</summary>
    private static readonly Dictionary<uint, long> AnchorEnds = [];

    private static long _scanTick;

    /// <summary>Called at the start of every castbar scan.</summary>
    internal static void BeginScan(long now, uint territory, Job job)
    {
        _scanTick = now;
        Casting.Clear();
        ResolveActivePlan(territory, job);
    }

    /// <summary>Called for every casting hostile during the scan.</summary>
    internal static void ObserveCast(IBattleChara caster, uint castId, float remaining)
    {
        if (ActivePlan is null || !RelevantCasts.Contains(castId))
            return;

        Casting[castId] = new SeenCast
        {
            Caster = caster.GameObjectId,
            Target = caster.CastTargetObjectId,
            Remaining = remaining,
        };
        AnchorEnds[castId] = _scanTick + (long)(remaining * 1000);
    }

    #endregion

    #region Due rows

    /// <summary>A plan row whose hit is coming up.</summary>
    internal sealed record PlanDue(MitPlanEntry Entry, float Eta, string Key, IGameObject? Target);

    private sealed class LiveHit
    {
        public required MitPlanEntry Entry;
        public int Serial;
        public long HitTick;
    }

    private static readonly Dictionary<string, LiveHit> Live = [];
    private static int _serial;

    /// <summary>Rows due now, soonest first. Rebuilt every scan.</summary>
    internal static readonly List<PlanDue> Due = [];

    /// <summary>Hand-out keys still worth keeping.</summary>
    internal static readonly HashSet<string> LiveKeys = [];

    private static readonly HashSet<Job> PartyJobs = [];
    private static IGameObject? _coTank;
    private static IGameObject? _mainTank;
    private static IGameObject? _offTank;

    private static void ResetState()
    {
        Casting.Clear();
        AnchorEnds.Clear();
        Live.Clear();
        Due.Clear();
        LiveKeys.Clear();
    }

    /// <summary>Called at the end of every scan: turns the casts seen into due rows.</summary>
    /// <param name="bossTargetId">Who a boss is attacking (0 if no boss was seen).</param>
    internal static void EndScan(long now, ulong playerId, Job job, bool bossTargetingMe, ulong bossTargetId)
    {
        Due.Clear();
        LiveKeys.Clear();
        if (ActivePlan is null)
            return;

        // Forget anchors nobody can still use.
        if (AnchorEnds.Count > 0)
            foreach (var (castId, end) in AnchorEnds.ToArray())
                if (now - end > AnchorMemory * 1000)
                    AnchorEnds.Remove(castId);

        RefreshParty(playerId, bossTargetId);
        var jobName = job.ToString();
        var isTank = job.IsTank();
        var disabled = Service.Configuration.AutoMitPlanDisabledEntries.GetValueOrDefault(ActivePlan.Name);

        foreach (var entry in ActivePlan.Entries)
        {
            if (!entry.Actions.TryGetValue(jobName, out var actions) || actions.Length == 0)
                continue;
            if (disabled is not null && disabled.Contains(entry.Id))
                continue;
            if (!ConditionsMet(entry))
                continue;

            var trigger = entry.Trigger;
            var hitOffset = trigger.Hit > 1 ? (trigger.Hit - 1) * trigger.Interval : 0f;
            long hitTick;
            bool aimedAtMe;

            // 1. A castbar announcing the hit
            if (EntryCasts.TryGetValue(entry, out var castIds) && TryFindCasting(castIds, out var seen))
            {
                hitTick = now + (long)((seen.Remaining + hitOffset) * 1000);
                var castAtSomeone = seen.Target != 0 && seen.Target != AutoMitigation.InvalidObjectId &&
                                    seen.Target != seen.Caster;
                aimedAtMe = castAtSomeone ? seen.Target == playerId : bossTargetingMe;
            }
            // 2. A fixed delay after an anchor cast of the same script
            else if (trigger.After is { } after && TryFindAnchor(after.Cast, out var anchorEnd))
            {
                hitTick = anchorEnd + (long)((after.Delay + hitOffset) * 1000);
                var eta = (hitTick - now) / 1000f;
                if (eta < -1f || eta > MaxLookahead)
                    continue;
                aimedAtMe = bossTargetingMe;
            }
            else
                continue;

            if (entry.Role == "MT" && !aimedAtMe)
                continue;
            if (entry.Role == "OT" && (aimedAtMe || !isTank))
                continue;

            IGameObject? target = entry.Target switch
            {
                "cotank" => _coTank,
                "mt" => _mainTank,
                "ot" => _offTank,
                _ => null,
            };
            if (entry.Target != "self" && target is null)
                continue;

            // Same hit as before, or a new occurrence of this row?
            if (!Live.TryGetValue(entry.Id, out var live) ||
                Math.Abs(live.HitTick - hitTick) > SameHitTolerance * 1000)
            {
                live = new LiveHit { Entry = entry, Serial = ++_serial, HitTick = hitTick };
                Live[entry.Id] = live;
            }
            else
                live.HitTick = hitTick;

            var key = $"{entry.Id}#{live.Serial}";
            LiveKeys.Add(key);
            Due.Add(new PlanDue(entry, (hitTick - now) / 1000f, key, target));
        }

        // Rows whose hit is over
        foreach (var (id, live) in Live.ToArray())
        {
            var key = $"{live.Entry.Id}#{live.Serial}";
            if (now - live.HitTick > HitExpiry * 1000)
                Live.Remove(id);
            else
                LiveKeys.Add(key);
        }

        Due.Sort((a, b) => a.Eta.CompareTo(b.Eta));
    }

    private static bool TryFindCasting(uint[] castIds, out SeenCast seen)
    {
        foreach (var id in castIds)
            if (Casting.TryGetValue(id, out seen!))
                return true;
        seen = null!;
        return false;
    }

    private static bool TryFindAnchor(uint[] castIds, out long anchorEnd)
    {
        anchorEnd = long.MinValue;
        foreach (var id in castIds)
            if (AnchorEnds.TryGetValue(id, out var end) && end > anchorEnd)
                anchorEnd = end;
        return anchorEnd != long.MinValue;
    }

    private static readonly List<IGameObject> Tanks = new(2);

    private static void RefreshParty(ulong playerId, ulong bossTargetId)
    {
        PartyJobs.Clear();
        Tanks.Clear();
        _coTank = _mainTank = _offTank = null;
        foreach (var member in GetPartyMembers())
        {
            var row = member.RealJob?.RowId ?? 0;
            if (row == 0)
                continue;
            var job = ((Job)row).GetUpgradedJob();
            PartyJobs.Add(job);
            if (!job.IsTank() || member.GameObject is not { } tank)
                continue;
            Tanks.Add(tank);
            if (member.GameObjectId != playerId)
                _coTank ??= tank;
        }

        // Main tank = the tank a boss is attacking; without one in view, the
        // first tank in the party list.
        _mainTank = Tanks.FirstOrDefault(t => t.GameObjectId == bossTargetId) ?? Tanks.FirstOrDefault();
        _offTank = Tanks.FirstOrDefault(t => !ReferenceEquals(t, _mainTank));
    }

    private static bool ConditionsMet(MitPlanEntry entry)
    {
        foreach (var raw in entry.Conditions)
        {
            var condition = raw.Trim();
            if (condition.Length == 0)
                continue;

            bool want;
            string jobText;
            if (condition.StartsWith("no", StringComparison.OrdinalIgnoreCase))
            {
                want = false;
                jobText = condition[2..];
            }
            else if (condition.StartsWith("has", StringComparison.OrdinalIgnoreCase))
            {
                want = true;
                jobText = condition[3..];
            }
            else
                continue; // unknown condition: ignore rather than block the row

            if (!Enum.TryParse<Job>(jobText, true, out var job))
                continue;
            if (PartyJobs.Contains(job) != want)
                return false;
        }

        return true;
    }

    #endregion

    #region Action vocabulary

    /// <summary>Maps the names used in plan files to action ids (base action; upgrades resolve at runtime).</summary>
    private static readonly Dictionary<string, uint> Vocabulary = new(StringComparer.OrdinalIgnoreCase)
    {
        // Role
        ["Rampart"] = RoleActions.Tank.Rampart,
        ["Reprisal"] = RoleActions.Tank.Reprisal,
        ["Provoke"] = RoleActions.Tank.Provoke,
        ["Shirk"] = RoleActions.Tank.Shirk,
        ["ArmsLength"] = RoleActions.Physical.ArmsLength,
        ["Feint"] = RoleActions.Melee.Feint,
        ["Addle"] = RoleActions.Caster.Addle,
        ["SecondWind"] = RoleActions.Physical.SecondWind,
        ["Bloodbath"] = RoleActions.Melee.Bloodbath,
        // PLD
        ["FightOrFlight"] = PLD.FightOrFlight,
        ["Sheltron"] = PLD.Sheltron,
        ["HolySheltron"] = PLD.Sheltron,
        ["Intervention"] = PLD.Intervention,
        ["Bulwark"] = PLD.Bulwark,
        ["Sentinel"] = PLD.Sentinel,
        ["Guardian"] = PLD.Sentinel,
        ["DivineVeil"] = PLD.DivineVeil,
        ["PassageOfArms"] = PLD.PassageOfArms,
        ["HallowedGround"] = PLD.HallowedGround,
        ["Clemency"] = PLD.Clemency,
        ["Cover"] = PLD.Cover,
        // WAR
        ["RawIntuition"] = WAR.RawIntuition,
        ["Bloodwhetting"] = WAR.RawIntuition,
        ["NascentFlash"] = WAR.NascentFlash,
        ["Vengeance"] = WAR.Vengeance,
        ["Damnation"] = WAR.Vengeance,
        ["ThrillOfBattle"] = WAR.ThrillOfBattle,
        ["ShakeItOff"] = WAR.ShakeItOff,
        ["Holmgang"] = WAR.Holmgang,
        ["Equilibrium"] = WAR.Equilibrium,
        // DRK
        ["TheBlackestNight"] = DRK.BlackestNight,
        ["BlackestNight"] = DRK.BlackestNight,
        ["Oblation"] = DRK.Oblation,
        ["ShadowWall"] = DRK.ShadowWall,
        ["ShadowedVigil"] = DRK.ShadowWall,
        ["DarkMind"] = DRK.DarkMind,
        ["DarkMissionary"] = DRK.DarkMissionary,
        ["LivingDead"] = DRK.LivingDead,
        // GNB
        ["HeartOfStone"] = GNB.HeartOfStone,
        ["HeartOfCorundum"] = GNB.HeartOfStone,
        ["Camouflage"] = GNB.Camouflage,
        ["Nebula"] = GNB.Nebula,
        ["GreatNebula"] = GNB.Nebula,
        ["HeartOfLight"] = GNB.HeartOfLight,
        ["Superbolide"] = GNB.Superbolide,
        ["Aurora"] = GNB.Aurora,
        // Healers
        ["Temperance"] = WHM.Temperance,
        ["DivineBenison"] = WHM.DivineBenison,
        ["Aquaveil"] = WHM.Aquaveil,
        ["LiturgyOfTheBell"] = WHM.LiturgyOfTheBell,
        ["Asylum"] = WHM.Asylum,
        ["PlenaryIndulgence"] = WHM.PlenaryIndulgence,
        ["SacredSoil"] = SCH.SacredSoil,
        ["Expedient"] = SCH.Expedient,
        ["Seraphism"] = SCH.Seraphism,
        ["Consolation"] = SCH.Consolation,
        ["FeyIllumination"] = SCH.FeyIllumination,
        ["Protraction"] = SCH.Protraction,
        ["Kerachole"] = SGE.Kerachole,
        ["Holos"] = SGE.Holos,
        ["Taurochole"] = SGE.Taurochole,
        ["Panhaima"] = SGE.Panhaima,
        ["Haima"] = SGE.Haima,
        ["Zoe"] = SGE.Zoe,
        ["Krasis"] = SGE.Krasis,
        ["CollectiveUnconscious"] = AST.CollectiveUnconscious,
        ["NeutralSect"] = AST.NeutralSect,
        ["Exaltation"] = AST.Exaltation,
        ["Macrocosmos"] = AST.Macrocosmos,
        ["CelestialOpposition"] = AST.CelestialOpposition,
        ["CelestialIntersection"] = AST.CelestialIntersection,
        // Ranged / casters / melee
        ["Troubadour"] = BRD.Troubadour,
        ["Tactician"] = MCH.Tactician,
        ["Dismantle"] = MCH.Dismantle,
        ["ShieldSamba"] = DNC.ShieldSamba,
        ["Improvisation"] = DNC.Improvisation,
        ["MagickBarrier"] = RDM.MagickBarrier,
        ["Manaward"] = BLM.Manaward,
        ["TemperaCoat"] = PCT.TemperaCoat,
        ["TemperaGrassa"] = PCT.TemperaGrassa,
        ["RadiantAegis"] = SMN.RadiantAegis,
        ["Mantra"] = MNK.Mantra,
        ["RiddleOfEarth"] = MNK.RiddleOfEarth,
        ["ThirdEye"] = SAM.ThirdEye,
        ["Tengentsu"] = SAM.ThirdEye,
        ["ArcaneCrest"] = RPR.ArcaneCrest,
        ["NaturesMinne"] = BRD.NaturesMinne,
        ["CuringWaltz"] = DNC.CuringWaltz,
        ["ShadeShift"] = NIN.ShadeShift,
        ["LuxSolaris"] = SMN.LuxSolaris,
        ["Vercure"] = RDM.Vercure,
        // WHM (GCD heals included: they are handed out in the GCD slot)
        ["Tetragrammaton"] = WHM.Tetragrammaton,
        ["Benediction"] = WHM.Benediction,
        ["Assize"] = WHM.Assize,
        ["DivineCaress"] = WHM.DivineCaress,
        ["Medica"] = WHM.Medica1,
        ["MedicaII"] = WHM.Medica2,
        ["MedicaIII"] = WHM.Medica3,
        ["Cure"] = WHM.Cure,
        ["CureII"] = WHM.Cure2,
        ["CureIII"] = WHM.Cure3,
        ["Regen"] = WHM.Regen,
        ["AfflatusSolace"] = WHM.AfflatusSolace,
        ["AfflatusRapture"] = WHM.AfflatusRapture,
        // SCH
        ["Physick"] = SCH.Physick,
        ["Adloquium"] = SCH.Adloquium,
        ["Succor"] = SCH.Succor,
        ["Concitation"] = SCH.Succor,
        ["Lustrate"] = SCH.Lustrate,
        ["Indomitability"] = SCH.Indomitability,
        ["Excogitation"] = SCH.Excogitation,
        ["Manifestation"] = SCH.Manifestation,
        ["Accession"] = SCH.Accession,
        ["SummonSeraph"] = SCH.SummonSeraph,
        ["WhisperingDawn"] = SCH.WhisperingDawn,
        ["FeyBlessing"] = SCH.FeyBlessing,
        ["Dissipation"] = SCH.Dissipation,
        ["Aetherpact"] = SCH.Aetherpact,
        ["Recitation"] = SCH.Recitation,
        ["DeploymentTactics"] = SCH.DeploymentTactics,
        ["EmergencyTactics"] = SCH.EmergencyTactics,
        // SGE (Eukrasian shields resolve to Eukrasia first, see Resolve)
        ["Diagnosis"] = SGE.Diagnosis,
        ["Prognosis"] = SGE.Prognosis,
        ["EukrasianDiagnosis"] = SGE.Diagnosis,
        ["EukrasianPrognosis"] = SGE.Prognosis,
        ["EukrasianPrognosisII"] = SGE.Prognosis,
        ["Eukrasia"] = SGE.Eukrasia,
        ["Physis"] = SGE.Physis,
        ["PhysisII"] = SGE.Physis,
        ["Druochole"] = SGE.Druochole,
        ["Ixochole"] = SGE.Ixochole,
        ["Pepsis"] = SGE.Pepsis,
        ["Pneuma"] = SGE.Pneuma,
        ["Soteria"] = SGE.Soteria,
        ["Philosophia"] = SGE.Philosophia,
        ["Rhizomata"] = SGE.Rhizomata,
        // AST
        ["Benefic"] = AST.Benefic,
        ["AspectedBenefic"] = AST.AspectedBenefic,
        ["Helios"] = AST.Helios,
        ["AspectedHelios"] = AST.AspectedHelios,
        ["HeliosConjunction"] = AST.AspectedHelios,
        ["EssentialDignity"] = AST.EssentialDignity,
        ["EarthlyStar"] = AST.EarthlyStar,
        ["StellarDetonation"] = AST.StellarDetonation,
        ["Horoscope"] = AST.Horoscope,
        ["Synastry"] = AST.Synastry,
        ["SunSign"] = AST.SunSign,
        ["LadyOfCrowns"] = AST.LadyOfCrown,
        ["MinorArcana"] = AST.MinorArcana,
    };

    /// <summary>Eukrasian shields: Eukrasia first, then the shield (two presses).</summary>
    private static readonly HashSet<string> EukrasianNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "EukrasianDiagnosis", "EukrasianPrognosis", "EukrasianPrognosisII",
    };

    private static string Key(string name) => name.Replace(" ", "").Replace("'", "").Replace("-", "");

    /// <summary>Self-buffs an action applies: it is not handed out while one is already running.</summary>
    private static readonly Dictionary<uint, uint[]> ActiveStatuses = new()
    {
        [RoleActions.Tank.Rampart] = [RoleActions.Tank.Buffs.Rampart],
        [PLD.Sheltron] = [PLD.Buffs.Sheltron, PLD.Buffs.HolySheltron],
        [PLD.Bulwark] = [PLD.Buffs.Bulwark],
        [PLD.Sentinel] = [PLD.Buffs.Sentinel, PLD.Buffs.Guardian],
        [PLD.DivineVeil] = [AutoMitigation.DivineVeilBarrier],
        [PLD.PassageOfArms] = [PLD.Buffs.PassageOfArms],
        [PLD.HallowedGround] = [PLD.Buffs.HallowedGround],
        [PLD.Intervention] = [PLD.Buffs.Intervention],
        [WAR.RawIntuition] = [WAR.Buffs.RawIntuition, WAR.Buffs.BloodwhettingDefenseLong],
        [WAR.Vengeance] = [WAR.Buffs.Vengeance, WAR.Buffs.Damnation],
        [WAR.ThrillOfBattle] = [WAR.Buffs.ThrillOfBattle],
        [WAR.ShakeItOff] = [WAR.Buffs.ShakeItOff],
        [WAR.Holmgang] = [WAR.Buffs.Holmgang],
        [DRK.BlackestNight] = [DRK.Buffs.BlackestNightShield],
        [DRK.Oblation] = [DRK.Buffs.Oblation],
        [DRK.ShadowWall] = [DRK.Buffs.ShadowWall, DRK.Buffs.ShadowedVigil],
        [DRK.DarkMind] = [DRK.Buffs.DarkMind],
        [DRK.DarkMissionary] = [DRK.Buffs.DarkMissionary],
        [DRK.LivingDead] = [DRK.Buffs.LivingDead],
        [GNB.HeartOfStone] = [GNB.Buffs.HeartOfStone, GNB.Buffs.HeartOfCorundum],
        [GNB.Camouflage] = [GNB.Buffs.Camouflage],
        [GNB.Nebula] = [GNB.Buffs.Nebula, GNB.Buffs.GreatNebula],
        [GNB.HeartOfLight] = [GNB.Buffs.HeartOfLight],
        [GNB.Superbolide] = [GNB.Buffs.Superbolide],
        [GNB.Aurora] = [GNB.Buffs.Aurora],
    };

    /// <summary>Resolves a plan action name to the action to press now (upgraded form), 0 if unknown.</summary>
    internal static uint Resolve(string name)
    {
        var key = Key(name);
        if (!Vocabulary.TryGetValue(key, out var baseId))
            return 0;

        // E. Prognosis / E. Diagnosis: press Eukrasia, then the (upgraded) spell.
        if (EukrasianNames.Contains(key) && LocalPlayer is { } me && !me.HasStatus(SGE.Buffs.Eukrasia))
            return SGE.Eukrasia;

        return OriginalHook(baseId);
    }

    /// <summary>
    ///     The row's actions for this job that can be pressed right now, in plan
    ///     order: known, learned, off cooldown, and not already running (on me,
    ///     or on the co-tank for co-tank rows).
    /// </summary>
    /// <param name="weaveWindow">
    ///     True in a weave window (only oGCDs are offered), false when the GCD is
    ///     coming up (only GCD heals / shields are offered), so GCDs are never
    ///     delayed and a GCD is never clipped.
    /// </param>
    internal static void AddReadyActions(MitPlanEntry entry, Job job, IGameObject? target, List<uint> list, bool weaveWindow)
    {
        if (!entry.Actions.TryGetValue(job.ToString(), out var names))
            return;

        var me = LocalPlayer;
        var statusHolder = (target as IBattleChara) ?? me;
        foreach (var name in names)
        {
            var action = Resolve(name);
            if (action == 0 || !action.LevelChecked() || !ActionReady(action))
                continue;

            var isGcd = GetAttackType(action) is ActionAttackType.Spell or ActionAttackType.Weaponskill &&
                        action != SGE.Eukrasia;
            if (isGcd == weaveWindow)
                continue;

            if (statusHolder is not null &&
                Vocabulary.TryGetValue(Key(name), out var baseId) &&
                ActiveStatuses.TryGetValue(baseId, out var statuses) &&
                statusHolder.HasStatusEffects(statuses, anyOwner: true))
                continue;

            if (!list.Contains(action))
                list.Add(action);
        }
    }

    /// <summary>Number of actions the row lists for this job (the hand-out budget).</summary>
    internal static int Budget(MitPlanEntry entry, Job job) =>
        entry.Actions.TryGetValue(job.ToString(), out var names)
            ? names.Length + names.Count(n => EukrasianNames.Contains(Key(n))) // Eukrasia is its own press
            : 0;

    /// <summary>Names that no vocabulary entry matches, for the UI.</summary>
    internal static IEnumerable<string> UnknownActionNames(MitPlan plan) =>
        plan.Entries.SelectMany(e => e.Actions.Values).SelectMany(a => a)
            .Where(n => !Vocabulary.ContainsKey(Key(n)))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    #endregion

    #region Toggles

    internal static bool IsEntryEnabled(MitPlan plan, MitPlanEntry entry) =>
        !(Service.Configuration.AutoMitPlanDisabledEntries.TryGetValue(plan.Name, out var set) && set.Contains(entry.Id));

    internal static void SetEntryEnabled(MitPlan plan, MitPlanEntry entry, bool enabled)
    {
        var all = Service.Configuration.AutoMitPlanDisabledEntries;
        if (!all.TryGetValue(plan.Name, out var set))
            all[plan.Name] = set = [];
        if (enabled)
            set.Remove(entry.Id);
        else
            set.Add(entry.Id);
        if (set.Count == 0)
            all.Remove(plan.Name);
        Service.Configuration.Save();
    }

    internal static void SetAllEntries(MitPlan plan, bool enabled)
    {
        var all = Service.Configuration.AutoMitPlanDisabledEntries;
        if (enabled)
            all.Remove(plan.Name);
        else
            all[plan.Name] = plan.Entries.Select(e => e.Id).ToHashSet();
        Service.Configuration.Save();
    }

    internal static void SelectPlan(uint territory, string? planName)
    {
        if (string.IsNullOrEmpty(planName))
            Service.Configuration.AutoMitPlanSelection.Remove(territory);
        else
            Service.Configuration.AutoMitPlanSelection[territory] = planName;
        Service.Configuration.Save();
        _planTerritory = 0; // re-resolve on the next scan
    }

    #endregion

    #region Debug / UI

    internal static string Describe()
    {
        if (ActivePlan is null)
            return Plans.Count == 0 ? "no plans loaded" : "no plan for this duty";
        if (Due.Count == 0)
            return $"{ActivePlan.Name}: nothing due";
        var next = Due[0];
        return $"{ActivePlan.Name}: {next.Entry.Phase} {next.Entry.Name} in {next.Eta:0.0}s" +
               (Due.Count > 1 ? $" (+{Due.Count - 1} more)" : "");
    }

    private static int _previewIndex = -1;

    /// <summary>Plan picker and per-row toggles, drawn under the Auto-Mitigation options.</summary>
    internal static void DrawConfig()
    {
        var territory = (uint)Svc.ClientState.TerritoryType;
        var job = Player.Available ? Player.Job.GetUpgradedJob() : Job.ADV;
        var here = PlansFor(territory).ToList();

        ImGui.Spacing();
        ImGui.TextUnformatted($"Plans loaded: {Plans.Count}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Reload"))
            Reload();
        ImGuiEx.Tooltip($"Re-reads the shipped plans and your own from:\n{UserPlanDirectory}");
        if (LoadError.Length > 0)
            ImGuiEx.TextWrapped(ImGuiColors.DalamudRed, LoadError);

        MitPlan? shown;
        if (here.Count > 0)
        {
            var choice = Service.Configuration.AutoMitPlanSelection.GetValueOrDefault(territory, "");
            var current = here.FirstOrDefault(p => p.Name.Equals(choice, StringComparison.OrdinalIgnoreCase))
                          ?? here.FirstOrDefault(p => CoversJob(p, job)) ?? here[0];
            ImGui.SetNextItemWidth(320f);
            if (ImGui.BeginCombo("Plan for this duty", current.Name))
            {
                foreach (var plan in here)
                {
                    if (ImGui.Selectable(plan.Name, ReferenceEquals(plan, current)))
                        SelectPlan(territory, plan.Name);
                    if (ImGui.IsItemHovered() && plan.Source.Length > 0)
                        ImGui.SetTooltip(plan.Source);
                }

                ImGui.EndCombo();
            }

            shown = current;
        }
        else
        {
            ImGui.TextUnformatted("No plan for the current duty. Preview a plan:");
            var all = Plans;
            if (_previewIndex < 0 || _previewIndex >= all.Count)
                _previewIndex = all.Count > 0 ? 0 : -1;
            ImGui.SetNextItemWidth(320f);
            if (all.Count > 0 && ImGui.BeginCombo("Preview", all[_previewIndex].Name))
            {
                for (var i = 0; i < all.Count; i++)
                    if (ImGui.Selectable($"{all[i].Fight}: {all[i].Name}", i == _previewIndex))
                        _previewIndex = i;
                ImGui.EndCombo();
            }

            shown = _previewIndex >= 0 ? all[_previewIndex] : null;
        }

        if (shown is null)
            return;

        DrawPlan(shown, job);
    }

    private static void DrawPlan(MitPlan plan, Job job)
    {
        ImGui.Spacing();
        if (plan.Source.Length > 0)
            ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, $"Source: {plan.Source}");
        ImGui.TextUnformatted($"Jobs: {string.Join(", ", plan.Jobs)}" + (CoversJob(plan, job) ? "" : $"  (no rows for {job})"));
        var unknown = UnknownActionNames(plan).ToList();
        if (unknown.Count > 0)
            ImGuiEx.TextWrapped(ImGuiColors.DalamudOrange, $"Unknown action names (skipped): {string.Join(", ", unknown)}");

        if (ImGui.SmallButton("Enable all"))
            SetAllEntries(plan, true);
        ImGui.SameLine();
        if (ImGui.SmallButton("Disable all"))
            SetAllEntries(plan, false);
        ImGui.SameLine();
        ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, "Untick a hit to skip it (e.g. the co-tank invulns it).");

        var jobName = job.ToString();
        foreach (var phase in plan.Entries.GroupBy(e => e.Phase))
        {
            var label = string.IsNullOrEmpty(phase.Key) ? "Rows" : phase.Key;
            ImGui.SetNextItemOpen(true, ImGuiCond.FirstUseEver);
            if (!ImGui.CollapsingHeader($"{label}##{plan.Name}"))
                continue;

            ImGui.Indent();
            foreach (var entry in phase)
            {
                var enabled = IsEntryEnabled(plan, entry);
                var mine = entry.Actions.TryGetValue(jobName, out var actions) && actions.Length > 0;
                var text = (entry.Time.Length > 0 ? $"{entry.Time}  " : "") + entry.Name +
                           (entry.Role != "ANY" ? $" ({entry.Role})" : "") +
                           (mine ? $"  →  {string.Join(" + ", actions!)}" : "") +
                           (entry.Target switch { "cotank" => "  [on co-tank]", "mt" => "  [on MT]", "ot" => "  [on OT]", _ => "" });
                if (!mine)
                    ImGui.BeginDisabled();
                if (ImGui.Checkbox($"{text}##{plan.Name}/{entry.Id}", ref enabled))
                    SetEntryEnabled(plan, entry, enabled);
                if (!mine)
                    ImGui.EndDisabled();

                if (ImGui.IsItemHovered())
                {
                    var tip = new StringBuilder();
                    tip.AppendLine($"Row id: {entry.Id}");
                    foreach (var (j, a) in entry.Actions)
                        tip.AppendLine($"{j}: {string.Join(" + ", a)}");
                    if (entry.Conditions.Length > 0)
                        tip.AppendLine($"Conditions: {string.Join(", ", entry.Conditions)}");
                    if (entry.Note.Length > 0)
                        tip.AppendLine(entry.Note);
                    ImGui.SetTooltip(tip.ToString().TrimEnd());
                }
            }

            ImGui.Unindent();
        }
    }

    #endregion
}
