#region

using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Colors;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using ECommons.ImGuiMethods;
using FFXIVClientStructs.FFXIV.Client.Game;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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

    // Built once at load (never on the game thread's hot path)
    internal HashSet<Job> JobSet = [];
    internal string[] UnknownNames = [];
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
    ///     placed on this target, or on me / the boss for self.
    /// </summary>
    public string Target = "self";

    /// <summary>Per job (PLD, WAR, ...), the action names in the order to use them.</summary>
    public Dictionary<string, string[]> Actions = new(StringComparer.OrdinalIgnoreCase);

    public string Note = "";

    // Built once at load
    internal Dictionary<Job, MitigationPlans.PlannedAction[]> ByJob = [];
    internal Dictionary<Job, int> BudgetByJob = [];
    internal (Job Job, bool Want)[] ParsedConditions = [];
    internal uint[] CastIds = [];
    internal string CastKey = "";
    internal uint[] AnchorIds = [];
    internal string AnchorKey = "";

    // Bound to the active plan's trigger groups
    internal MitigationPlans.TriggerGroup? CastGroup;
    internal MitigationPlans.TriggerGroup? AnchorGroup;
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

    /// <summary>Hand out for this hit number only (1-based); 0 or 1 = the first hit.</summary>
    public int Hit;

    /// <summary>
    ///     Which occurrence in the pull this row is for (1-based): the Nth time the
    ///     castbar (or, for <see cref="After" /> rows, the anchor cast) resolves.
    ///     0 = every occurrence.
    /// </summary>
    public int Occurrence;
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
/// <remarks>
///     Cost: nothing at all outside a duty that has a plan. Inside one, one
///     dictionary lookup per casting enemy and per resolved action, plus a pass
///     over the plan's rows every 100ms scan; no strings are built and no LINQ
///     runs on that path. Plans are parsed on a background thread.
/// </remarks>
internal static class MitigationPlans
{
    #region Constants

    private const string ResourceMarker = ".MitPlans.";

    /// <summary>A hit expected within this many seconds of a known one is the same hit.</summary>
    private const float SameHitTolerance = 2.5f;

    /// <summary>Seconds after a hit until its hand-out record is dropped.</summary>
    private const float HitExpiry = 8f;

    /// <summary>"After" rows are only scheduled this far ahead (sheets are per mechanic, not per pull).</summary>
    private const float MaxLookahead = 90f;

    /// <summary>The game's "no object" id (ground-targeted casts).</summary>
    private const ulong NoObject = 0xE0000000;

    #endregion

    #region Loading

    private static volatile List<MitPlan> _plans = [];
    private static int _loading;
    private static bool _loadRequested;

    /// <summary>Bumped after every completed load, so the active plan is re-resolved.</summary>
    private static volatile int _loadVersion;

    /// <summary>Problems from the last load, for the UI / Debug tab.</summary>
    internal static string LoadError { get; private set; } = "";

    /// <summary>All loaded plans (empty until the first background load finishes).</summary>
    internal static IReadOnlyList<MitPlan> Plans
    {
        get
        {
            if (!_loadRequested)
                Reload();
            return _plans;
        }
    }

    internal static string UserPlanDirectory =>
        Path.Combine(Svc.PluginInterface.GetPluginConfigDirectory(), "MitPlans");

    /// <summary>Re-reads the embedded and user plan files on a background thread.</summary>
    internal static void Reload()
    {
        _loadRequested = true;
        if (Interlocked.Exchange(ref _loading, 1) != 0)
            return;

        Task.Run(() =>
        {
            try
            {
                LoadAll();
            }
            catch (Exception ex)
            {
                LoadError = ex.Message;
                Svc.Log.Error(ex, "[MitPlans] Load failed");
            }
            finally
            {
                Interlocked.Exchange(ref _loading, 0);
            }
        });
    }

    private static void LoadAll()
    {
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

        // Castbar names -> ids, only for the names plans actually use (one pass).
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var plan in list)
        foreach (var entry in plan.Entries)
        foreach (var name in entry.Trigger.CastName)
            if (!string.IsNullOrWhiteSpace(name))
                wanted.Add(name.Trim());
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

        foreach (var plan in list)
            Precompute(plan, byName);

        _plans = list.OrderBy(p => p.Fight, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        LoadError = errors.ToString().TrimEnd();
        Interlocked.Increment(ref _loadVersion);
        if (LoadError.Length > 0)
            Svc.Log.Warning($"[MitPlans] {LoadError}");
        Svc.Log.Information($"[MitPlans] Loaded {_plans.Count} mitigation plan(s)");
    }

    private static void TryAdd(List<MitPlan> list, string json, string fileName, bool user, StringBuilder errors)
    {
        try
        {
            var plan = JsonConvert.DeserializeObject<MitPlan>(json);
            if (plan?.Entries is null || plan.Entries.Count == 0 || plan.Territory is null || plan.Territory.Length == 0)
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
        plan.Name ??= "";
        plan.Source ??= "";
        plan.Fight ??= "";
        plan.Jobs ??= [];
        plan.Entries.RemoveAll(e => e is null);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < plan.Entries.Count; i++)
        {
            var entry = plan.Entries[i];
            if (string.IsNullOrWhiteSpace(entry.Id))
                entry.Id = $"entry-{i + 1}";
            while (!seen.Add(entry.Id))
                entry.Id += "-dup";

            entry.Phase ??= "";
            entry.Name ??= "";
            entry.Time ??= "";
            entry.Note ??= "";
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
            foreach (var key in entry.Actions.Keys.ToList())
                entry.Actions[key] ??= [];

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
            if (trigger.Occurrence < 0)
                trigger.Occurrence = 0;
            if (trigger.Interval < 0)
                trigger.Interval = 0;
        }

        if (plan.Jobs.Length == 0)
            plan.Jobs = plan.Entries.SelectMany(e => e.Actions.Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Turns every string in the plan into ids / enums once, at load.</summary>
    private static void Precompute(MitPlan plan, Dictionary<string, List<uint>> castNames)
    {
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        plan.JobSet = [];

        foreach (var entry in plan.Entries)
        {
            entry.ByJob = [];
            entry.BudgetByJob = [];
            foreach (var (jobText, names) in entry.Actions)
            {
                if (!Enum.TryParse<Job>(jobText.Trim(), true, out var job))
                {
                    unknown.Add($"job '{jobText}'");
                    continue;
                }

                var planned = new List<PlannedAction>(names.Length);
                foreach (var name in names)
                {
                    var key = Key(name ?? "");
                    if (Vocabulary.TryGetValue(key, out var baseId))
                        planned.Add(new PlannedAction(baseId, EukrasianNames.Contains(key)));
                    else
                        unknown.Add(name ?? "");
                }

                if (planned.Count == 0)
                    continue;
                entry.ByJob[job] = planned.ToArray();
                // A Eukrasian shield is two presses (Eukrasia, then the shield).
                entry.BudgetByJob[job] = planned.Count + planned.Count(p => p.Eukrasian);
                plan.JobSet.Add(job);
            }

            var conditions = new List<(Job, bool)>();
            foreach (var raw in entry.Conditions)
            {
                var condition = (raw ?? "").Trim();
                bool want;
                string jobText;
                if (condition.StartsWith("no", StringComparison.OrdinalIgnoreCase))
                    (want, jobText) = (false, condition[2..]);
                else if (condition.StartsWith("has", StringComparison.OrdinalIgnoreCase))
                    (want, jobText) = (true, condition[3..]);
                else
                    continue; // unknown condition: ignore rather than block the row
                if (Enum.TryParse<Job>(jobText, true, out var condJob))
                    conditions.Add((condJob, want));
            }

            entry.ParsedConditions = conditions.ToArray();

            var castIds = new SortedSet<uint>(entry.Trigger.Cast);
            foreach (var name in entry.Trigger.CastName)
                if (name is not null && castNames.TryGetValue(name.Trim(), out var ids))
                    castIds.UnionWith(ids);
            entry.CastIds = castIds.ToArray();
            entry.CastKey = string.Join(",", entry.CastIds);

            entry.AnchorIds = entry.Trigger.After is { } after
                ? new SortedSet<uint>(after.Cast).ToArray()
                : [];
            entry.AnchorKey = string.Join(",", entry.AnchorIds);
        }

        plan.UnknownNames = unknown.Where(n => n.Length > 0).OrderBy(n => n).ToArray();
    }

    #endregion

    #region Plan selection

    /// <summary>The plan in use for the current duty, or null.</summary>
    internal static MitPlan? ActivePlan { get; private set; }

    private static uint _planTerritory;
    private static string _planChoice = "";
    private static Job _planJob;
    private static int _planLoadVersion = -1;

    /// <summary>Plans that apply to a territory.</summary>
    internal static IEnumerable<MitPlan> PlansFor(uint territory) =>
        Plans.Where(p => p.Territory.Contains(territory));

    /// <summary>Whether the plan has rows for this job.</summary>
    internal static bool CoversJob(MitPlan plan, Job job) => plan.JobSet.Contains(job);

    private static void ResolveActivePlan(uint territory, Job job)
    {
        var choice = Service.Configuration.AutoMitPlanSelection.GetValueOrDefault(territory, "");
        var version = _loadVersion;
        if (_planTerritory == territory && _planChoice == choice && _planJob == job && _planLoadVersion == version)
            return;

        _planTerritory = territory;
        _planChoice = choice;
        _planJob = job;
        _planLoadVersion = version;

        MitPlan? chosen = null, covering = null, any = null;
        foreach (var plan in Plans)
        {
            if (!plan.Territory.Contains(territory))
                continue;
            any ??= plan;
            if (covering is null && plan.JobSet.Contains(job))
                covering = plan;
            if (chosen is null && plan.Name.Equals(choice, StringComparison.OrdinalIgnoreCase))
                chosen = plan;
        }

        var next = chosen ?? covering ?? any;
        if (ReferenceEquals(next, ActivePlan) && Groups.Count > 0)
            return; // same plan (e.g. a job swap between pulls): keep the pull's counts

        ActivePlan = next;
        IndexPlan();
    }

    /// <summary>Trigger groups of the active plan, by their id set.</summary>
    private static readonly Dictionary<string, TriggerGroup> Groups = [];

    /// <summary>Trigger groups each action id belongs to.</summary>
    private static readonly Dictionary<uint, List<TriggerGroup>> GroupsById = [];

    private static void IndexPlan()
    {
        Groups.Clear();
        GroupsById.Clear();
        ResetState();
        if (ActivePlan is null)
            return;

        foreach (var entry in ActivePlan.Entries)
        {
            entry.CastGroup = GetGroup(entry.CastKey, entry.CastIds);
            entry.AnchorGroup = entry.Trigger.After is null ? null : GetGroup(entry.AnchorKey, entry.AnchorIds);
        }
    }

    private static TriggerGroup? GetGroup(string key, uint[] ids)
    {
        if (ids.Length == 0)
            return null;
        if (Groups.TryGetValue(key, out var group))
            return group;

        Groups[key] = group = new TriggerGroup();
        foreach (var id in ids)
        {
            if (!GroupsById.TryGetValue(id, out var list))
                GroupsById[id] = list = new List<TriggerGroup>(1);
            list.Add(group);
        }

        return group;
    }

    #endregion

    #region Observation

    private static long _scanTick;

    /// <summary>Scans completed since load; lets callers do per-scan work once.</summary>
    internal static int ScanSerial { get; private set; }

    /// <summary>Called at the start of every castbar scan.</summary>
    internal static void BeginScan(long now, uint territory, Job job)
    {
        _scanTick = now;
        ResolveActivePlan(territory, job);
        foreach (var group in Groups.Values)
            group.BeginScan();
    }

    /// <summary>Called for every casting hostile during the scan.</summary>
    internal static void ObserveCast(IBattleChara caster, uint castId, float remaining)
    {
        if (GroupsById.Count == 0 || !GroupsById.TryGetValue(castId, out var groups))
            return;

        var start = _scanTick - (long)(caster.CurrentCastTime * 1000);
        var end = _scanTick + (long)(remaining * 1000);
        foreach (var group in groups)
            group.ObserveCast(start, end, caster.GameObjectId, caster.CastTargetObjectId);
    }

    /// <summary>
    ///     Called from the action-effect hook for every resolved action (any
    ///     caster): counts occurrences of the plan's casts. Works however rarely
    ///     the combos are evaluated (Performance Mode), since it does not depend
    ///     on a scan having seen the castbar.
    /// </summary>
    internal static void OnActionEffect(uint actionId)
    {
        if (GroupsById.Count == 0 || !GroupsById.TryGetValue(actionId, out var groups))
            return;

        var now = Environment.TickCount64;
        foreach (var group in groups)
            group.OnResolved(now);
    }

    /// <summary>Called when combat ends (wipe / kill): occurrences restart next pull.</summary>
    internal static void OnCombatEnd()
    {
        foreach (var group in Groups.Values)
            group.Reset();
        ResetState();
    }

    #endregion

    #region Timing (pure: no game state, covered by the plan simulation)

    // <timing>
    /// <summary>
    ///     A set of action ids that announce one mechanic (the boss's visual cast
    ///     and its helpers' casts). Counts how many times the mechanic resolved in
    ///     this pull and remembers the castbar seen in the latest scan.
    /// </summary>
    internal sealed class TriggerGroup
    {
        /// <summary>Resolutions closer together than this belong to the same occurrence.</summary>
        public const long ResolveGapMs = 2000;

        /// <summary>Occurrences that resolved this pull.</summary>
        public int Completed;

        /// <summary>First resolution of the latest occurrence.</summary>
        public long FirstEffect = long.MinValue;

        /// <summary>Latest resolution.</summary>
        public long LastEffect = long.MinValue;

        public bool Casting;
        public long CastStart;
        public long CastEnd;
        public ulong Caster;
        public ulong Target;

        public void BeginScan() => Casting = false;

        public void ObserveCast(long start, long end, ulong caster, ulong target)
        {
            // Several helpers may cast the same mechanic: keep the soonest hit.
            if (Casting && end >= CastEnd)
                return;
            Casting = true;
            CastStart = start;
            CastEnd = end;
            Caster = caster;
            Target = target;
        }

        public void OnResolved(long now)
        {
            if (LastEffect == long.MinValue || now - LastEffect > ResolveGapMs)
            {
                Completed++;
                FirstEffect = now;
            }

            LastEffect = now;
        }

        /// <summary>
        ///     The occurrence the visible castbar belongs to: a cast that started
        ///     after the latest resolution is the next occurrence; one that started
        ///     before it is a sibling of the occurrence that just resolved.
        /// </summary>
        public int CastOccurrence => CastStart > LastEffect ? Completed + 1 : Completed;

        public void Reset()
        {
            Completed = 0;
            FirstEffect = LastEffect = long.MinValue;
            Casting = false;
        }
    }

    /// <summary>
    ///     When a row's hit lands, if it is coming up (or just landed). Castbar
    ///     rows use the castbar of their occurrence; "after" rows a fixed delay
    ///     after their anchor; rows for a later hit of a multi-hit mechanic wait
    ///     until the first hit actually landed.
    /// </summary>
    internal static bool TryGetHitTick(MitTrigger trigger, TriggerGroup? cast, TriggerGroup? anchor, long now,
        ulong playerId, bool bossTargetingMe, out long hitTick, out bool aimedAtMe)
    {
        hitTick = 0;
        aimedAtMe = bossTargetingMe;
        var want = trigger.Occurrence;
        var laterHit = trigger.Hit > 1;
        var hitOffset = laterHit ? (long)((trigger.Hit - 1) * trigger.Interval * 1000) : 0;
        const long expiry = (long)(HitExpiry * 1000);

        if (cast is not null)
        {
            // 1. The castbar of this row's occurrence is up
            if (!laterHit && cast.Casting && (want == 0 || cast.CastOccurrence == want))
            {
                hitTick = cast.CastEnd;
                var castAtSomeone = cast.Target != 0 && cast.Target != NoObject && cast.Target != cast.Caster;
                aimedAtMe = castAtSomeone ? cast.Target == playerId : bossTargetingMe;
                return true;
            }

            // 2. A later hit of a multi-hit mechanic whose first hit landed
            if (laterHit && cast.Completed > 0 && (want == 0 || cast.Completed == want) &&
                now >= cast.FirstEffect && now - (cast.FirstEffect + hitOffset) <= expiry)
            {
                hitTick = cast.FirstEffect + hitOffset;
                return true;
            }
        }

        if (anchor is null || trigger.After is not { } after)
            return false;

        // 3. A fixed delay after the anchor cast of this row's occurrence
        long anchorEnd;
        if (anchor.Casting && (want == 0 || anchor.CastOccurrence == want))
            anchorEnd = anchor.CastEnd;
        else if (anchor.Completed > 0 && (want == 0 || anchor.Completed == want))
            anchorEnd = anchor.FirstEffect;
        else
            return false;

        var firstHit = anchorEnd + (long)(after.Delay * 1000);
        hitTick = firstHit + hitOffset;
        if (laterHit && now < firstHit)
            return false;
        var eta = (hitTick - now) / 1000f;
        return eta >= -1f && eta <= MaxLookahead;
    }
    // </timing>

    #endregion

    #region Due rows

    /// <summary>A plan row whose hit is coming up.</summary>
    internal sealed record PlanDue(MitPlanEntry Entry, float Eta, string Key, IGameObject? Target);

    private sealed class LiveHit
    {
        public required string Key;
        public long HitTick;
    }

    private static readonly Dictionary<MitPlanEntry, LiveHit> Live = [];
    private static readonly List<MitPlanEntry> Expired = [];
    private static int _serial;

    /// <summary>Rows due now, soonest first. Rebuilt every scan.</summary>
    internal static readonly List<PlanDue> Due = [];

    /// <summary>Hand-out keys still worth keeping.</summary>
    internal static readonly HashSet<string> LiveKeys = [];

    private static readonly HashSet<Job> PartyJobs = [];
    private static readonly List<IGameObject> Tanks = new(2);
    private static IGameObject? _coTank;
    private static IGameObject? _mainTank;
    private static IGameObject? _offTank;

    private static readonly Comparison<PlanDue> BySoonest = (a, b) => a.Eta.CompareTo(b.Eta);

    private static void ResetState()
    {
        Live.Clear();
        Due.Clear();
        LiveKeys.Clear();
    }

    /// <summary>Called at the end of every scan: turns the casts seen into due rows.</summary>
    /// <param name="bossTargetId">Who a boss is attacking (0 if no boss was seen).</param>
    internal static void EndScan(long now, ulong playerId, Job job, bool bossTargetingMe, ulong bossTargetId)
    {
        ScanSerial++;
        Due.Clear();
        if (ActivePlan is not { } plan || !plan.JobSet.Contains(job))
        {
            LiveKeys.Clear();
            return;
        }

        RefreshParty(playerId, bossTargetId);
        var isTank = job.IsTank();
        var disabled = Service.Configuration.AutoMitPlanDisabledEntries.GetValueOrDefault(plan.Name);

        foreach (var entry in plan.Entries)
        {
            if (!entry.ByJob.ContainsKey(job))
                continue;
            if (disabled is not null && disabled.Contains(entry.Id))
                continue;
            if (!ConditionsMet(entry))
                continue;
            if (!TryGetHitTick(entry.Trigger, entry.CastGroup, entry.AnchorGroup, now, playerId, bossTargetingMe,
                    out var hitTick, out var aimedAtMe))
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
            if (!Live.TryGetValue(entry, out var live) ||
                Math.Abs(live.HitTick - hitTick) > SameHitTolerance * 1000)
            {
                live = new LiveHit { Key = $"{entry.Id}#{++_serial}", HitTick = hitTick };
                Live[entry] = live;
            }
            else
                live.HitTick = hitTick;

            Due.Add(new PlanDue(entry, (hitTick - now) / 1000f, live.Key, target));
        }

        // Rows whose hit is over
        Expired.Clear();
        LiveKeys.Clear();
        foreach (var (entry, live) in Live)
        {
            if (now - live.HitTick > HitExpiry * 1000)
                Expired.Add(entry);
            else
                LiveKeys.Add(live.Key);
        }

        foreach (var entry in Expired)
            Live.Remove(entry);

        if (Due.Count > 1)
            Due.Sort(BySoonest);
    }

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
        foreach (var tank in Tanks)
            if (tank.GameObjectId == bossTargetId)
                _mainTank = tank;
        _mainTank ??= Tanks.Count > 0 ? Tanks[0] : null;
        foreach (var tank in Tanks)
            if (!ReferenceEquals(tank, _mainTank))
            {
                _offTank = tank;
                break;
            }
    }

    private static bool ConditionsMet(MitPlanEntry entry)
    {
        foreach (var (job, want) in entry.ParsedConditions)
            if (PartyJobs.Contains(job) != want)
                return false;
        return true;
    }

    #endregion

    #region Action vocabulary

    /// <summary>A plan action, resolved at load.</summary>
    internal readonly record struct PlannedAction(uint BaseId, bool Eukrasian);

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
        // SGE (Eukrasian shields resolve to Eukrasia first, see AddReadyActions)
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

    /// <summary>Debuffs on enemies: useless (and a wasted press) without an enemy in reach.</summary>
    private static readonly HashSet<uint> NeedsEnemyInRange =
    [
        RoleActions.Tank.Reprisal, RoleActions.Melee.Feint, RoleActions.Caster.Addle, MCH.Dismantle,
    ];

    /// <summary>Buffs an action applies: it is not handed out while one is already running.</summary>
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

    /// <summary>
    ///     The row's actions for this job that can be pressed right now and would
    ///     work, in plan order: learned, off cooldown, the right kind for this
    ///     moment (oGCD in a weave window, GCD in the GCD slot), castable (no
    ///     cast-time spell while moving), with a living target in range (or an
    ///     enemy in reach for Reprisal / Feint / Addle / Dismantle), and not
    ///     already running on whoever it is for.
    /// </summary>
    /// <param name="weaveWindow">
    ///     True in a weave window (only oGCDs are offered), false when the GCD is
    ///     coming up (only GCD heals / shields are offered), so GCDs are never
    ///     delayed and a GCD is never clipped.
    /// </param>
    internal static void AddReadyActions(MitPlanEntry entry, Job job, IGameObject? target, List<uint> list, bool weaveWindow)
    {
        if (!entry.ByJob.TryGetValue(job, out var planned))
            return;

        var me = LocalPlayer;
        if (me is null)
            return;
        if (target is IBattleChara { IsDead: true })
            return;

        var statusHolder = (target as IBattleChara) ?? me;
        bool? moving = null;
        foreach (var plannedAction in planned)
        {
            var action = plannedAction.Eukrasian && !me.HasStatus(SGE.Buffs.Eukrasia)
                ? SGE.Eukrasia
                : OriginalHook(plannedAction.BaseId);
            if (action == 0 || !action.LevelChecked() || !ActionReady(action))
                continue;
            if (!ActionSheet.TryGetValue(action, out var sheet))
                continue;

            // Eukrasia does not use the GCD, so it goes in a weave window.
            var isGcd = action != SGE.Eukrasia &&
                        GetAttackType(action) is ActionAttackType.Spell or ActionAttackType.Weaponskill;
            if (isGcd == weaveWindow)
                continue;

            // A cast-time spell cannot be cast while moving (Wrath may also block it).
            if (isGcd && (moving ??= IsMoving()) && CastTimeMs(action) > 0)
                continue;

            if (!sheet.TargetArea)
            {
                if (target is not null)
                {
                    if (!InActionRange(action, target))
                        continue;
                }
                else if (NeedsEnemyInRange.Contains(plannedAction.BaseId) &&
                         (!HasBattleTarget() || !InActionRange(action)))
                    continue;
            }

            if (ActiveStatuses.TryGetValue(plannedAction.BaseId, out var statuses) &&
                statusHolder.HasStatusEffects(statuses, anyOwner: true))
                continue;

            if (!list.Contains(action))
                list.Add(action);
        }
    }

    /// <summary>Cast time after haste / Swiftcast, in ms (0 = instant).</summary>
    private static unsafe int CastTimeMs(uint action) =>
        ActionManager.GetAdjustedCastTime(ActionType.Action, action);

    /// <summary>Number of presses the row lists for this job (the hand-out budget).</summary>
    internal static int Budget(MitPlanEntry entry, Job job) =>
        entry.BudgetByJob.GetValueOrDefault(job);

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
        ImGui.TextUnformatted(_loading != 0 ? "Loading plans..." : $"Plans loaded: {Plans.Count}");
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
        if (plan.UnknownNames.Length > 0)
            ImGuiEx.TextWrapped(ImGuiColors.DalamudOrange, $"Unknown names (skipped): {string.Join(", ", plan.UnknownNames)}");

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
                    if (entry.Trigger.Occurrence > 0)
                        tip.AppendLine($"Occurrence: {entry.Trigger.Occurrence}");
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
