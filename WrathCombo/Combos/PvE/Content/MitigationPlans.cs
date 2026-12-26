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

    /// <summary>A variant of another plan for the same fight (alternative strategy): never picked automatically over the main one.</summary>
    public bool Alternative;

    /// <summary>Actions per job before the pull (the ACT overlay shows them during the pull countdown).</summary>
    public Dictionary<string, string[]>? Prepull;

    /// <summary>A note shown with the pre-pull actions.</summary>
    public string PrepullNote = "";

    public List<MitPlanEntry> Entries = [];

    [JsonIgnore] public string FileName = "";
    [JsonIgnore] public bool UserPlan;

    // Built once at load (never on the game thread's hot path)
    internal HashSet<Job> JobSet = [];
    internal string[] UnknownNames = [];

    /// <summary>Rows per job (a plan made for one job has many; a party overview has few).</summary>
    internal Dictionary<Job, int> RowCount = [];

    /// <summary>Jobs and rows per job of the plan as written (the player's edits do not change which plan is picked).</summary>
    internal HashSet<Job> PlanJobSet = [];

    internal Dictionary<Job, int> PlanRowCount = [];

    /// <summary>Base ids of every action the plan assigns to each job.</summary>
    internal Dictionary<Job, HashSet<uint>> ActionIds = [];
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
    ///     icon:N - a party member wearing head marker N (a Lockon row, e.g. 375 for
    ///     FRU's Luminous Hammer puddles), someone other than me when there is a choice;
    ///     the row waits until the marker is up.
    /// </summary>
    public string Target = "self";

    /// <summary>How the page names an icon:N target ("a puddle player"); empty = "the marked player".</summary>
    public string TargetName = "";

    /// <summary>The head marker of an icon:N target, 0 otherwise.</summary>
    [JsonIgnore] internal uint TargetIcon;

    /// <summary>Per job (PLD, WAR, ...), the action names in the order to use them.</summary>
    public Dictionary<string, string[]> Actions = new(StringComparer.OrdinalIgnoreCase);

    public string Note = "";

    /// <summary>
    ///     False for rows that are off unless the player turns them on (their hit
    ///     cannot be told apart from other casts of the same mechanic, so they
    ///     would also fire at the wrong moments).
    /// </summary>
    public bool Enabled = true;

    /// <summary>
    ///     A reminder for the player only (an action on a player the plan cannot
    ///     name, such as "Haima on a #3"): shown, never pressed by auto-mitigation.
    /// </summary>
    public bool Manual;

    // Built once at load
    internal Dictionary<Job, MitigationPlans.PlannedAction[]> ByJob = [];
    internal Dictionary<Job, int> BudgetByJob = [];
    internal (Job Job, bool Want)[] ParsedConditions = [];
    internal uint[] CastIds = [];
    internal string CastKey = "";
    internal uint[] AnchorIds = [];
    internal string AnchorKey = "";

    /// <summary>The actions in use per job: the plan's, or the player's own where they edited the row.</summary>
    internal Dictionary<string, string[]> EffectiveActions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Jobs whose actions on this row the player edited.</summary>
    internal HashSet<string> EditedJobs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>False when nothing can make the row due (no castbar among its ids and no anchor): it is pressed by hand.</summary>
    internal bool CanFire = true;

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

    /// <summary>
    ///     Phase markers (action ids): the row only applies once one of these has
    ///     resolved in this pull, and <see cref="Occurrence" /> counts from that
    ///     moment. For mechanics that also happen in an earlier phase that is not
    ///     always part of the pull (DSR's P1 is skipped once cleared).
    /// </summary>
    public uint[] PhaseAfter = [];

    /// <summary>Phase markers: the row no longer applies once one of these has resolved in this pull.</summary>
    public uint[] PhaseBefore = [];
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

    private static string? _userPlanDirectory;

    internal static string UserPlanDirectory =>
        _userPlanDirectory ??= Path.Combine(Svc.PluginInterface.GetPluginConfigDirectory(), "MitPlans");

    /// <summary>A copy of the player's action edits, taken on the game thread for a background load.</summary>
    private static Dictionary<string, Dictionary<string, Dictionary<string, string[]>>> SnapshotOverrides()
    {
        var copy = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (plan, rows) in Service.Configuration.AutoMitPlanActionOverrides)
        {
            if (rows is null)
                continue;
            var rowCopy = new Dictionary<string, Dictionary<string, string[]>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (row, jobs) in rows)
                if (jobs is not null)
                    rowCopy[row] = new Dictionary<string, string[]>(
                        jobs.Where(j => j.Value is not null).ToDictionary(j => j.Key, j => j.Value.ToArray()),
                        StringComparer.OrdinalIgnoreCase);
            copy[plan] = rowCopy;
        }

        return copy;
    }

    /// <summary>Re-reads the embedded and user plan files on a background thread.</summary>
    internal static void Reload()
    {
        _loadRequested = true;
        if (Interlocked.Exchange(ref _loading, 1) != 0)
            return;

        var overrides = SnapshotOverrides();
        Task.Run(() =>
        {
            try
            {
                LoadAll(overrides);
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

    private static void LoadAll(Dictionary<string, Dictionary<string, Dictionary<string, string[]>>> overrides)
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
                {
                    // One unreadable file (locked by an editor / sync tool) only skips itself.
                    string json;
                    try
                    {
                        json = File.ReadAllText(file);
                    }
                    catch (Exception ex)
                    {
                        errors.AppendLine($"{Path.GetFileName(file)}: {ex.Message}");
                        continue;
                    }

                    TryAdd(list, json, Path.GetFileName(file), true, errors);
                }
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
                // Only enemy actions: a player action of the same name (Holy,
                // Flare, ...) must not count as the boss's mechanic.
                if (sheet.IsPlayerAction || sheet.ClassJobCategory.RowId != 0)
                    continue;
                var name = sheet.Name.ToString();
                if (name.Length == 0 || !wanted.Contains(name))
                    continue;
                if (!byName.TryGetValue(name, out var ids))
                    byName[name] = ids = [];
                ids.Add(id);
            }

        foreach (var plan in list)
            Precompute(plan, byName, overrides.GetValueOrDefault(plan.Name));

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
            entry.TargetName = (entry.TargetName ?? "").Trim();
            entry.TargetIcon = 0;
            if (entry.Target.StartsWith("icon:", StringComparison.Ordinal) &&
                uint.TryParse(entry.Target.AsSpan(5), out var icon) && icon > 0)
                entry.TargetIcon = icon;
            else if (entry.Target is not ("self" or "cotank" or "mt" or "ot"))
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
            trigger.PhaseAfter ??= [];
            trigger.PhaseBefore ??= [];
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
            if (!(trigger.Interval >= 0)) // also NaN
                trigger.Interval = 0;
            trigger.Interval = MathF.Min(trigger.Interval, 30f);
            if (trigger.After is { } a && !float.IsFinite(a.Delay))
                trigger.After = null;
            // A lead is "seconds before the hit"; a negative or absurd one would
            // never fire or would fire long before the hit.
            if (entry.Lead is { } lead)
                entry.Lead = float.IsFinite(lead) ? Math.Clamp(lead, 0f, 30f) : null;
        }

        if (plan.Jobs.Length == 0)
            plan.Jobs = plan.Entries.SelectMany(e => e.Actions.Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Turns every string in the plan into ids / enums once, at load.</summary>
    private static void Precompute(MitPlan plan, Dictionary<string, List<uint>> castNames,
        Dictionary<string, Dictionary<string, string[]>>? planOverrides)
    {
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in plan.Entries)
        {
            BuildEntryActions(entry, planOverrides?.GetValueOrDefault(entry.Id), unknown);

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
            // Later-hit rows become due from the first hit's effect, castbar or not.
            entry.CanFire = entry.AnchorIds.Length > 0 ||
                            (entry.Trigger.Hit > 1 && entry.CastIds.Length > 0) ||
                            entry.CastIds.Any(id => ActionSheet.TryGetValue(id, out var sheet) && sheet.Cast100ms > 0);
            entry.AnchorKey = string.Join(",", entry.AnchorIds);
        }

        // The plan as written, for picking plans automatically.
        var planJobs = new HashSet<Job>();
        var planRows = new Dictionary<Job, int>();
        foreach (var entry in plan.Entries)
        foreach (var (jobText, names) in entry.Actions)
            if (Enum.TryParse<Job>(jobText.Trim(), true, out var job) &&
                names.Any(n => n is not null && Vocabulary.ContainsKey(Key(n))))
            {
                planJobs.Add(job);
                planRows[job] = planRows.GetValueOrDefault(job) + 1;
            }

        plan.PlanJobSet = planJobs;
        plan.PlanRowCount = planRows;

        RebuildPlanAggregates(plan);
        plan.UnknownNames = unknown.Where(n => n.Length > 0).OrderBy(n => n).ToArray();
    }

    /// <summary>The row's actions per job (the plan's, with the player's edits on top), resolved to ids.</summary>
    private static void BuildEntryActions(MitPlanEntry entry, Dictionary<string, string[]>? rowOverrides,
        HashSet<string>? unknown)
    {
        var effective = new Dictionary<string, string[]>(entry.Actions, StringComparer.OrdinalIgnoreCase);
        var edited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (rowOverrides is not null)
            foreach (var (jobText, names) in rowOverrides)
            {
                effective[jobText] = names ?? [];
                edited.Add(jobText);
            }

        var byJob = new Dictionary<Job, PlannedAction[]>();
        var budget = new Dictionary<Job, int>();
        foreach (var (jobText, names) in effective)
        {
            if (!Enum.TryParse<Job>(jobText.Trim(), true, out var job))
            {
                unknown?.Add($"job '{jobText}'");
                continue;
            }

            var planned = new List<PlannedAction>(names.Length);
            foreach (var name in names)
            {
                var key = Key(name ?? "");
                if (Vocabulary.TryGetValue(key, out var baseId))
                    planned.Add(new PlannedAction(baseId, EukrasianNames.Contains(key)));
                else
                    unknown?.Add(name ?? "");
            }

            if (planned.Count == 0)
                continue;
            byJob[job] = planned.ToArray();
            // A Eukrasian shield is two presses (Eukrasia, then the shield).
            budget[job] = planned.Count + planned.Count(p => p.Eukrasian);
        }

        entry.EffectiveActions = effective;
        entry.EditedJobs = edited;
        entry.ByJob = byJob;
        entry.BudgetByJob = budget;
    }

    /// <summary>Which jobs the plan covers, its rows per job and every action it assigns per job.</summary>
    private static void RebuildPlanAggregates(MitPlan plan)
    {
        var jobSet = new HashSet<Job>();
        var rowCount = new Dictionary<Job, int>();
        var actionIds = new Dictionary<Job, HashSet<uint>>();
        foreach (var entry in plan.Entries)
        foreach (var (job, planned) in entry.ByJob)
        {
            jobSet.Add(job);
            rowCount[job] = rowCount.GetValueOrDefault(job) + 1;
            if (!actionIds.TryGetValue(job, out var ids))
                actionIds[job] = ids = [];
            foreach (var p in planned)
                ids.Add(p.BaseId);
        }

        plan.JobSet = jobSet;
        plan.RowCount = rowCount;
        plan.ActionIds = actionIds;
    }

    #endregion

    #region Plan selection

    /// <summary>The plan in use for the current duty, or null.</summary>
    internal static MitPlan? ActivePlan { get; private set; }

    private static uint _planTerritory;
    private static Job _planJob;
    private static int _planLoadVersion = -1;
    private static int _planSelectionVersion = -1;
    private static ulong _planPartyMask;
    private static int _selectionVersion;

    /// <summary>Plans that apply to a territory.</summary>
    internal static IEnumerable<MitPlan> PlansFor(uint territory) =>
        Plans.Where(p => p.Territory.Contains(territory));

    /// <summary>Whether the plan has rows for this job (with the player's edits).</summary>
    internal static bool CoversJob(MitPlan plan, Job job) => plan.JobSet.Contains(job);

    /// <summary>Whether the plan can be picked for this job: it has rows for it as written or after the player's edits.</summary>
    internal static bool CanPick(MitPlan plan, Job job) => plan.PlanJobSet.Contains(job) || plan.JobSet.Contains(job);

    /// <summary>Key of the stored plan choice: per duty and per job.</summary>
    internal static string ChoiceKey(uint territory, Job job) => $"{territory}/{job}";

    /// <summary>The plan the page shows for a fight and job: what would be used there.</summary>
    internal static MitPlan? PlanForPage(uint territory, Job job)
    {
        if (Player.Available && job == Player.Job.GetUpgradedJob())
            return territory == Svc.ClientState.TerritoryType
                ? CurrentDutyPlan()
                : ResolvePlan(territory, job, PartyListMask());
        return ResolvePlan(territory, job, 0);
    }

    /// <summary>
    ///     Jobs in the party list, members in other zones included (0 when
    ///     solo: no composition is known yet).
    /// </summary>
    private static ulong PartyListMask()
    {
        ulong mask = 0;
        foreach (var member in Svc.Party)
            if (member.ClassJob.RowId is var row and not 0)
                mask |= JobBit(((Job)row).GetUpgradedJob());
        return Svc.Party.Length > 1 ? mask : 0;
    }

    /// <summary>Whether the automatic choice for this duty and job depends on the party (composition plans exist).</summary>
    internal static bool AutomaticDependsOnParty(uint territory, Job job)
    {
        var key = (territory, job, _loadVersion);
        if (_dependsKey == key)
            return _dependsOnParty;
        _dependsKey = key;
        _dependsOnParty = false;
        foreach (var plan in Plans)
            if (plan.Territory.Contains(territory) && CanPick(plan, job) && IsCompositionPlan(plan, job))
                _dependsOnParty = true;
        return _dependsOnParty;
    }

    private static (uint, Job, int) _dependsKey = (uint.MaxValue, Job.ADV, -1);
    private static bool _dependsOnParty;

    /// <summary>
    ///     A plan written for a composition that names a partner of this job's
    ///     role (WAR+DRK, WHM+SGE): it only fits a party that has that partner.
    /// </summary>
    internal static bool IsCompositionPlan(MitPlan plan, Job job)
    {
        if (!job.IsTank() && !job.IsHealer())
            return false;
        var sameRole = plan.PlanJobSet.Where(j => job.IsTank() ? j.IsTank() : j.IsHealer()).ToList();
        return sameRole.Count <= 2 && sameRole.Any(j => j != job);
    }

    /// <summary>Whether the player picked a plan for this duty and job (else it is chosen automatically).</summary>
    internal static bool HasChoice(uint territory, Job job) => ChosenPlan(territory, job) is not null;

    /// <summary>The plan the player picked for this duty and job, if it still exists and covers the job.</summary>
    private static MitPlan? ChosenPlan(uint territory, Job job)
    {
        var choice = Service.Configuration.AutoMitPlanChoice.GetValueOrDefault(ChoiceKey(territory, job));
        if (string.IsNullOrEmpty(choice))
            return null;
        foreach (var plan in Plans)
            if (plan.Territory.Contains(territory) && CanPick(plan, job) &&
                plan.Name.Equals(choice, StringComparison.OrdinalIgnoreCase))
                return plan;
        return null;
    }

    /// <summary>
    ///     The plan to follow in this duty on this job: the player's choice, else
    ///     the best automatic match: plans written for a specific composition
    ///     ("WAR+DRK") only when the party has those jobs, then the plan with the
    ///     most rows for this job (a SCH sheet over a party overview).
    /// </summary>
    /// <param name="partyMask">Jobs in the party (bit per job id), 0 if unknown.</param>
    internal static MitPlan? ResolvePlan(uint territory, Job job, ulong partyMask)
    {
        if (ChosenPlan(territory, job) is { } chosen)
            return chosen;

        MitPlan? best = null;
        var bestFits = false;
        var bestMain = false;
        var bestRows = -1;
        foreach (var plan in Plans)
        {
            if (!plan.Territory.Contains(territory) || !CanPick(plan, job))
                continue;
            var fits = partyMask == 0 || FitsParty(plan, partyMask, job);
            var main = !plan.Alternative;
            var rows = plan.PlanRowCount.GetValueOrDefault(job);
            var better = best is null ||
                         (fits != bestFits ? fits : main != bestMain ? main : rows > bestRows);
            if (better)
            {
                best = plan;
                bestFits = fits;
                bestMain = main;
                bestRows = rows;
            }
        }

        return best;
    }

    /// <summary>
    ///     A plan naming at most two tanks (or two healers) is for that
    ///     composition: it fits only if the party has them.
    /// </summary>
    /// <summary>
    ///     A plan naming at most two jobs of this job's role (WAR+DRK, WHM+SGE)
    ///     is for that composition: it fits only if the party has them. Other
    ///     roles' rows in it (a tank sheet's AST rows) do not matter.
    /// </summary>
    private static bool FitsParty(MitPlan plan, ulong partyMask, Job job)
    {
        if (!job.IsTank() && !job.IsHealer())
            return true;
        int sameRole = 0, missing = 0;
        foreach (var other in plan.PlanJobSet)
        {
            if (job.IsTank() ? !other.IsTank() : !other.IsHealer())
                continue;
            sameRole++;
            if ((partyMask & JobBit(other)) == 0)
                missing++;
        }

        return !(sameRole <= 2 && missing > 0);
    }

    private static ulong JobBit(Job job) => (byte)job < 64 ? 1UL << (byte)job : 0;

    /// <summary>
    ///     The plan that applies here and now on the current job (what the config
    ///     window and the commands show and edit): the one in use, or the one
    ///     that will be used at the next pull.
    /// </summary>
    internal static MitPlan? CurrentDutyPlan()
    {
        var territory = (uint)Svc.ClientState.TerritoryType;
        if (!Player.Available)
            return PlansFor(territory).FirstOrDefault();
        // In a pull the plan in use stays until it ends; otherwise what the next pull will pick.
        if (InCombat() && ActivePlan is { } active && active.Territory.Contains(territory))
            return active;
        return ResolvePlan(territory, Player.Job.GetUpgradedJob(), PartyMaskNow());
    }

    /// <summary>Whether this pull already counted or handed out something for the plan in use.</summary>
    private static bool PullInProgress()
    {
        if (Live.Count > 0)
            return true;
        foreach (var group in Groups.Values)
            if (group.Completed > 0 || group.Visible.Count > 0)
                return true;
        return false;
    }

    private static bool _switchPending;
    private static MitPlan? _pendingPlan;

    private static void ResolveActivePlan(uint territory, Job job)
    {
        var version = _loadVersion;
        if (_planTerritory != territory || _planJob != job || _planLoadVersion != version ||
            _planSelectionVersion != _selectionVersion || _planPartyMask != _partyMask)
        {
            _planTerritory = territory;
            _planJob = job;
            _planLoadVersion = version;
            _planSelectionVersion = _selectionVersion;
            _planPartyMask = _partyMask;
            _pendingPlan = ResolvePlan(territory, job, _partyMask);
            _switchPending = true;
        }

        if (!_switchPending)
            return;

        // Never swap plans mid-pull (a reload, a new choice, a party change):
        // the pull's occurrence counts and hand-outs belong to the plan in use.
        // The new plan takes over when combat ends.
        if (!ReferenceEquals(_pendingPlan, ActivePlan) && ActivePlan is not null &&
            ActivePlan.Territory.Contains(territory) && InCombat() && PullInProgress())
            return;

        _switchPending = false;
        if (ReferenceEquals(_pendingPlan, ActivePlan))
            return; // same plan (e.g. a job swap between pulls): keep the pull's counts

        ActivePlan = _pendingPlan;
        IndexPlan();

        // Picked up after the pull started (plugin or plans loaded mid-pull, the
        // feature turned on): the earlier occurrences were not counted, so rows
        // for a specific occurrence would land on the wrong hits. Until combat
        // ends, only rows for every occurrence (0) are used.
        _joinedMidPull = ActivePlan is not null && InCombat() &&
                         (_pullStartTick == 0 || Environment.TickCount64 - _pullStartTick > 3000);
    }

    private static bool _joinedMidPull;

    /// <summary>When this combat started, as seen by the plan code (0 = not seen: loaded mid-pull).</summary>
    private static long _pullStartTick;

    /// <summary>Trigger groups of the active plan, by their id set.</summary>
    private static readonly Dictionary<string, TriggerGroup> Groups = [];

    /// <summary>Trigger groups each action id belongs to.</summary>
    private static readonly Dictionary<uint, List<TriggerGroup>> GroupsById = [];

    /// <summary>Phase marker ids of the active plan, and when each first resolved this pull.</summary>
    private static readonly HashSet<uint> MarkerIds = [];

    private static readonly Dictionary<uint, long> MarkerTicks = [];

    private static bool TryGetMarkerTick(uint[] ids, out long tick)
    {
        tick = long.MaxValue;
        foreach (var id in ids)
            if (MarkerTicks.TryGetValue(id, out var t) && t < tick)
                tick = t;
        return tick != long.MaxValue;
    }

    private static void IndexPlan()
    {
        Groups.Clear();
        GroupsById.Clear();
        MarkerIds.Clear();
        MarkerTicks.Clear();
        ResetState();
        if (ActivePlan is null)
            return;

        foreach (var entry in ActivePlan.Entries)
        {
            MarkerIds.UnionWith(entry.Trigger.PhaseAfter);
            MarkerIds.UnionWith(entry.Trigger.PhaseBefore);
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

        Groups[key] = group = new TriggerGroup { Ids = ids };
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
    internal static void BeginScan(long now, uint territory, Job job, ulong playerId)
    {
        _scanTick = now;
        BossTargets.Clear();

        // The party picks between composition plans, so it is read before the
        // plan is resolved, in duties that have plans (and only there).
        if (TerritoryHasPlans(territory))
            RefreshParty(playerId);
        else
            _partyMask = 0;

        ResolveActivePlan(territory, job);
        foreach (var group in Groups.Values)
            group.BeginScan();
    }

    private static uint _hasPlansTerritory = uint.MaxValue;
    private static int _hasPlansVersion = -1;
    private static bool _hasPlans;

    private static bool TerritoryHasPlans(uint territory)
    {
        if (_hasPlansTerritory != territory || _hasPlansVersion != _loadVersion)
        {
            _hasPlansTerritory = territory;
            _hasPlansVersion = _loadVersion;
            _hasPlans = false;
            foreach (var plan in Plans)
                if (plan.Territory.Contains(territory))
                    _hasPlans = true;
        }

        return _hasPlans;
    }

    /// <summary>Who the bosses are attacking this scan.</summary>
    private static readonly List<ulong> BossTargets = new(4);

    /// <summary>Called for every boss that has a target during the scan.</summary>
    internal static void ObserveBossTarget(ulong targetId)
    {
        if (BossTargets.Count < 8 && !BossTargets.Contains(targetId))
            BossTargets.Add(targetId);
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
    internal static void OnActionEffect(uint actionId, bool fromPlayer)
    {
        if (fromPlayer)
            return;
        if (MarkerIds.Count > 0 && MarkerIds.Contains(actionId))
            MarkerTicks.TryAdd(actionId, Environment.TickCount64);
        if (GroupsById.Count == 0 || !GroupsById.TryGetValue(actionId, out var groups))
            return;

        var now = Environment.TickCount64;
        var castMs = ActionSheet.TryGetValue(actionId, out var sheet) ? sheet.Cast100ms * 100L : 0;
        foreach (var group in groups)
        {
            // A new occurrence: read the group's castbars now, so helpers cast
            // together with this one count with it even if no scan saw them
            // (Performance Mode, dead). The castbar that just ended is only in
            // the last scan's list, so its end is taken first.
            if (!group.InLatestOccurrence(now))
            {
                var seenEnd = group.SeenEndNear(now); // the effect time if no castbar was seen
                RescanGroup(group, now);
                group.OnResolved(now, now - castMs);
                group.AnchorTick = seenEnd;
            }
            else
                group.OnResolved(now, now - castMs);
        }
    }

    /// <summary>Replaces a group's castbars with the ones up right now (rare: once per occurrence).</summary>
    private static void RescanGroup(TriggerGroup group, long now)
    {
        group.Visible.Clear();
        foreach (var obj in Svc.Objects)
        {
            if (obj is not IBattleChara { IsCasting: true } caster || !group.Ids.Contains(caster.CastActionId))
                continue;
            group.ObserveCast(now - (long)(caster.CurrentCastTime * 1000),
                now + (long)(MathF.Max(0f, caster.TotalCastTime - caster.CurrentCastTime) * 1000),
                caster.GameObjectId, caster.CastTargetObjectId);
        }
    }

    /// <summary>Called as combat starts: the plan for the pull is picked (and indexed) right away.</summary>
    internal static void OnCombatStart()
    {
        // This plan code's own pull start (Wrath's combat timer is reset by a
        // handler that runs after this one).
        _pullStartTick = Environment.TickCount64;
        _joinedMidPull = false;
        try
        {
            if (!IsEnabled(Preset.ALL_AutoMitigation) || !All.Config.AllAutoMitPlans ||
                !Player.Available || Player.Object is not { } me)
                return;
            var territory = (uint)Svc.ClientState.TerritoryType;
            if (!TerritoryHasPlans(territory))
                return;
            RefreshParty(me.GameObjectId);
            ResolveActivePlan(territory, Player.Job.GetUpgradedJob());
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, "[MitPlans] Could not pick the plan at the pull");
        }
    }

    /// <summary>Called when combat ends (wipe / kill): occurrences restart next pull.</summary>
    internal static void OnCombatEnd()
    {
        foreach (var group in Groups.Values)
            group.Reset();
        ResetState();
        MarkerTicks.Clear();
        _stickyMainTank = 0;
        _joinedMidPull = false;
        _pullStartTick = 0;
        _planTerritory = 0; // a plan change waiting for the pull to end applies from the next scan
    }

    #endregion

    #region Timing (pure: no game state, covered by the plan simulation)

    // <timing>
    /// <summary>A castbar of a trigger group seen in the latest scan.</summary>
    internal readonly record struct SeenCast(long Start, long End, ulong Caster, ulong Target);

    /// <summary>
    ///     A set of action ids that announce one mechanic (the boss's visual cast
    ///     and its helpers' casts). Counts how many times the mechanic resolved in
    ///     this pull and keeps the castbars seen in the latest scan.
    /// </summary>
    /// <remarks>
    ///     One occurrence = everything of the set that lands close together:
    ///     effects less than <see cref="ResolveGapMs" /> apart, plus the hits of
    ///     castbars that started together with the first one (helpers with longer
    ///     casts, e.g. Gigaflare's Edge's 9 / 13 / 17 s helpers). A castbar is
    ///     attributed with the very same rule, applied to the moment it will land,
    ///     so the castbar and the count always agree on the occurrence number.
    /// </remarks>
    internal sealed class TriggerGroup
    {
        /// <summary>Resolutions closer together than this belong to the same occurrence.</summary>
        public const long ResolveGapMs = 2000;

        /// <summary>Castbars that started within this of each other were cast together.</summary>
        public const long TogetherMs = 1000;

        /// <summary>Occurrences that resolved this pull.</summary>
        public int Completed;

        /// <summary>First resolution of the latest occurrence.</summary>
        public long FirstEffect = long.MinValue;

        /// <summary>Latest resolution.</summary>
        public long LastEffect = long.MinValue;

        /// <summary>When the last castbar cast together with the latest occurrence's first one ends.</summary>
        public long WaveEnd = long.MinValue;

        /// <summary>
        ///     When the latest occurrence's castbar ended (plans count "after" delays
        ///     from the castbar end; the effect can land a moment later), or its
        ///     first effect if no castbar was seen.
        /// </summary>
        public long AnchorTick = long.MinValue;

        /// <summary>Castbars of this group seen in the latest scan (reused, never reallocated).</summary>
        public readonly List<SeenCast> Visible = new(4);

        /// <summary>The action ids of the set.</summary>
        public uint[] Ids = [];

        /// <summary>When each occurrence of this pull started (in order; reused).</summary>
        public readonly List<long> Starts = new(8);

        /// <summary>Occurrences that started after <paramref name="tick" /> (all of them for long.MinValue).</summary>
        public int CountSince(long tick)
        {
            if (tick == long.MinValue)
                return Completed;
            var n = 0;
            for (var i = Starts.Count - 1; i >= 0 && Starts[i] > tick; i--)
                n++;
            return n;
        }

        public void BeginScan() => Visible.Clear();

        public void ObserveCast(long start, long end, ulong caster, ulong target) =>
            Visible.Add(new SeenCast(start, end, caster, target));

        /// <summary>Whether something landing at <paramref name="tick" /> is part of the latest occurrence.</summary>
        public bool InLatestOccurrence(long tick) =>
            LastEffect != long.MinValue &&
            (tick - LastEffect <= ResolveGapMs || tick <= WaveEnd + ResolveGapMs);

        /// <param name="now">When the effect landed.</param>
        /// <param name="resolvedStart">
        ///     When the resolving action's cast started (its effect time minus its
        ///     cast time; <paramref name="now" /> for an instant one).
        /// </param>
        public void OnResolved(long now, long resolvedStart)
        {
            if (!InLatestOccurrence(now))
            {
                Completed++;
                Starts.Add(now);
                FirstEffect = now;
                AnchorTick = SeenEndNear(now);
                WaveEnd = WaveEndAt(now, resolvedStart);
            }

            LastEffect = now;
        }

        /// <summary>The end of a castbar seen ending around now (up to 3 s before the effect), else now.</summary>
        public long SeenEndNear(long now)
        {
            var best = now;
            var bestGap = long.MaxValue;
            foreach (var cast in Visible)
            {
                var gap = now - cast.End;
                if (gap is >= -500 and <= 3000 && Math.Abs(gap) < bestGap)
                {
                    best = Math.Min(cast.End, now);
                    bestGap = Math.Abs(gap);
                }
            }

            return best;
        }

        public void OnResolved(long now) => OnResolved(now, now);

        /// <summary>The end of the castbars that started together with the one resolving now.</summary>
        private long WaveEndAt(long now, long resolvedStart)
        {
            var firstStart = resolvedStart;
            foreach (var cast in Visible)
                if (cast.Start <= now && cast.Start < firstStart)
                    firstStart = cast.Start;

            var end = now;
            foreach (var cast in Visible)
                if (cast.Start <= now && cast.Start - firstStart <= TogetherMs && cast.End > end)
                    end = cast.End;
            return end;
        }

        /// <summary>
        ///     The soonest castbar of an occurrence that has not resolved yet (the
        ///     next one, <see cref="Completed" /> + 1). Castbars that will land
        ///     inside the occurrence that just resolved are its stragglers.
        /// </summary>
        public bool TryGetPendingCast(out SeenCast pending)
        {
            pending = default;
            var found = false;
            foreach (var cast in Visible)
            {
                if (InLatestOccurrence(cast.End))
                    continue;
                if (!found || cast.End < pending.End)
                {
                    pending = cast;
                    found = true;
                }
            }

            return found;
        }

        public void Reset()
        {
            Completed = 0;
            Starts.Clear();
            FirstEffect = LastEffect = WaveEnd = AnchorTick = long.MinValue;
            Visible.Clear();
        }
    }

    /// <summary>
    ///     When a row's hit lands, if it is coming up (or landed less than a
    ///     second ago). Castbar rows use the castbar of their occurrence; "after"
    ///     rows (whatever ids they also list in "cast") a fixed delay after their
    ///     anchor; rows for a later hit of a multi-hit mechanic count from the
    ///     moment the first hit actually landed.
    /// </summary>
    /// <param name="aimedAt">
    ///     The object the castbar is aimed at, or 0 when the hit is not aimed at
    ///     anyone in particular (self / ground casts, "after" rows): then the main
    ///     tank is the one taking it.
    /// </param>
    internal static bool TryGetHitTick(MitTrigger trigger, TriggerGroup? cast, TriggerGroup? anchor, long now,
        ulong playerId, long phaseStart, out long hitTick, out ulong aimedAt)
    {
        hitTick = 0;
        aimedAt = 0;
        var want = trigger.Occurrence;
        var laterHit = trigger.Hit > 1;
        var hitOffset = laterHit ? (long)((trigger.Hit - 1) * trigger.Interval * 1000) : 0;
        const long grace = 1000; // a hit that landed less than this ago is still "due"
        const long LaterHitWindowMs = 2500;

        if (trigger.After is null)
        {
            if (cast is null)
                return false;

            // 1. The castbar of this row's occurrence is up
            if (!laterHit)
            {
                if (!cast.TryGetPendingCast(out var pending) || (want != 0 && cast.CountSince(phaseStart) + 1 != want))
                    return false;
                hitTick = pending.End;
                // Several castbars of one hit (a buster on each tank): the one
                // aimed at me, if any, decides; else the soonest one.
                foreach (var other in cast.Visible)
                    if (other.Target == playerId && other.Target != other.Caster &&
                        Math.Abs(other.End - pending.End) <= TriggerGroup.TogetherMs && !cast.InLatestOccurrence(other.End))
                    {
                        aimedAt = playerId;
                        return true;
                    }

                var castAtSomeone = pending.Target != 0 && pending.Target != NoObject && pending.Target != pending.Caster;
                aimedAt = castAtSomeone ? pending.Target : 0;
                return true;
            }

            // 2. A later hit of a multi-hit mechanic whose first hit landed
            var done = cast.CountSince(phaseStart);
            if (done == 0 || (want != 0 && done != want) || now < cast.FirstEffect)
                return false;
            hitTick = cast.FirstEffect + hitOffset;
            // "Just after hit N" rows: due for at least one GCD after the first hit.
            return hitTick - now >= -grace || now - cast.FirstEffect <= LaterHitWindowMs;
        }

        if (anchor is null)
            return false;

        // 3. A fixed delay after the anchor cast of this row's occurrence
        long anchorEnd;
        var anchorDone = anchor.CountSince(phaseStart);
        if (anchor.TryGetPendingCast(out var next) && (want == 0 || anchorDone + 1 == want))
            anchorEnd = next.End;
        else if (anchorDone > 0 && (want == 0 || anchorDone == want))
            anchorEnd = anchor.AnchorTick;
        else
            return false;

        var firstHit = anchorEnd + (long)(trigger.After.Delay * 1000);
        hitTick = firstHit + hitOffset;
        if (laterHit && now < firstHit)
            return false;
        var eta = hitTick - now;
        return (eta >= -grace || (laterHit && now - firstHit <= LaterHitWindowMs)) &&
               eta <= (long)(MaxLookahead * 1000);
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

        /// <summary>An icon:N row's player, kept for the whole hit so every action goes on the same one.</summary>
        public ulong TargetId;
    }

    /// <summary>A head marker older than this is not the current mechanic's.</summary>
    private const long MarkerMaxAgeMs = 15_000;

    private static readonly Dictionary<uint, string?> LockonPaths = [];

    /// <summary>
    ///     The VFX of head marker <paramref name="icon" /> (a Lockon row), without the
    ///     extension: vfx/lockon/eff/&lt;IconName&gt; (375 -> target_ae_s7k1), or null.
    /// </summary>
    private static string? LockonPath(uint icon)
    {
        if (LockonPaths.TryGetValue(icon, out var path))
            return path;

        var name = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Lockon>()
            .GetRowOrDefault(icon)?.IconName.ToString();
        path = string.IsNullOrWhiteSpace(name) ? null : $"vfx/lockon/eff/{name}";
        LockonPaths[icon] = path;
        return path;
    }

    /// <summary>
    ///     The party member an icon:N row goes on: the one picked earlier for this hit
    ///     while they are still in the party and alive, else a party member wearing the
    ///     marker now, preferring someone other than me. Null until the marker is up.
    /// </summary>
    private static IBattleChara? MarkedTarget(uint icon, LiveHit live, ulong playerId)
    {
        if (live.TargetId != 0 && PartyIds.Contains(live.TargetId) &&
            Svc.Objects.SearchById(live.TargetId) is IBattleChara kept && !kept.IsDead)
            return kept;

        if (LockonPath(icon) is not { } path)
            return null;

        IBattleChara? pick = null;
        var now = Environment.TickCount64;
        lock (ECommons.GameHelpers.VfxManager.TrackedEffects)
        {
            foreach (var vfx in ECommons.GameHelpers.VfxManager.TrackedEffects)
            {
                if (now - vfx.SpawnTick > MarkerMaxAgeMs || vfx.Path is not { } vfxPath ||
                    !vfxPath.StartsWith(path, StringComparison.OrdinalIgnoreCase) ||
                    (vfxPath.Length > path.Length && vfxPath[path.Length] != '.'))
                    continue;

                var id = PartyIds.Contains(vfx.TargetID) ? vfx.TargetID : vfx.CasterID;
                if (!PartyIds.Contains(id) || Svc.Objects.SearchById(id) is not IBattleChara marked || marked.IsDead)
                    continue;

                if (pick is null || (pick.GameObjectId == playerId && id != playerId))
                    pick = marked;
            }
        }

        if (pick is not null)
            live.TargetId = pick.GameObjectId;
        return pick;
    }

    private static readonly Dictionary<MitPlanEntry, LiveHit> Live = [];
    private static readonly List<MitPlanEntry> Expired = [];
    private static int _serial;

    /// <summary>Rows due now, soonest first. Rebuilt every scan.</summary>
    internal static readonly List<PlanDue> Due = [];

    /// <summary>Hand-out keys still worth keeping.</summary>
    internal static readonly HashSet<string> LiveKeys = [];

    private static readonly HashSet<Job> PartyJobs = [];
    private static readonly List<ulong> PartyIds = new(8);
    private static readonly List<IGameObject> Tanks = new(2);
    private static IGameObject? _coTank;
    private static IGameObject? _mainTank;
    private static IGameObject? _offTank;
    private static ulong _partyMask;
    private static ulong _stickyMainTank;

    /// <summary><see cref="All.Config.AllAutoMitPlanTankRole" /> values.</summary>
    internal const int TankRoleAuto = 0, TankRoleMain = 1, TankRoleOff = 2;

    private static readonly Comparison<PlanDue> BySoonest = (a, b) => a.Eta.CompareTo(b.Eta);

    private static void ResetState()
    {
        Live.Clear();
        Due.Clear();
        LiveKeys.Clear();
    }

    /// <summary>Called at the end of every scan: turns the casts seen into due rows.</summary>
    internal static void EndScan(long now, ulong playerId, Job job)
    {
        ScanSerial++;
        Due.Clear();

        if (ActivePlan is not { } plan || !plan.JobSet.Contains(job))
        {
            LiveKeys.Clear();
            return;
        }

        ResolveMainTank(job);

        var isTank = job.IsTank();
        var mainTankIsMe = _mainTank is not null && _mainTank.GameObjectId == playerId;
        var disabled = Service.Configuration.AutoMitPlanDisabledEntries.GetValueOrDefault(plan.Name);

        foreach (var entry in plan.Entries)
        {
            if (!entry.ByJob.ContainsKey(job) || entry.Manual)
                continue;
            if (!IsEntryEnabled(disabled, entry))
                continue;
            var phaseStart = long.MinValue;
            if (entry.Trigger.PhaseAfter.Length > 0 && !TryGetMarkerTick(entry.Trigger.PhaseAfter, out phaseStart))
                continue;
            if (entry.Trigger.PhaseBefore.Length > 0 && TryGetMarkerTick(entry.Trigger.PhaseBefore, out _))
                continue;
            if (!ConditionsMet(entry))
                continue;
            if (_joinedMidPull && entry.Trigger.Occurrence > 0)
                continue;
            if (!TryGetHitTick(entry.Trigger, entry.CastGroup, entry.AnchorGroup, now, playerId, phaseStart,
                    out var hitTick, out var aimedAt))
                continue;

            // A castbar aimed at a party member lands on them; anything else
            // (self / ground casts, helpers, "after" rows) on the main tank.
            var aimedAtMe = aimedAt != 0 && PartyIds.Contains(aimedAt) ? aimedAt == playerId : mainTankIsMe;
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
            if (entry.TargetIcon == 0 && entry.Target != "self" && target is null)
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

            // icon:N - wait for the head marker, then stay on the same player.
            if (entry.TargetIcon != 0 && (target = MarkedTarget(entry.TargetIcon, live, playerId)) is null)
                continue;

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

    private static IGameObject? _meAsTank;

    private static void RefreshParty(ulong playerId)
    {
        PartyJobs.Clear();
        PartyIds.Clear();
        Tanks.Clear();
        _coTank = _meAsTank = null;
        ulong mask = 0;
        foreach (var member in GetPartyMembers())
        {
            var row = member.RealJob?.RowId ?? 0;
            if (row == 0)
                continue;
            var job = ((Job)row).GetUpgradedJob();
            PartyJobs.Add(job);
            mask |= JobBit(job);
            PartyIds.Add(member.GameObjectId);
            if (!job.IsTank() || member.GameObject is not { } tank)
                continue;
            Tanks.Add(tank);
            if (member.GameObjectId == playerId)
                _meAsTank = tank;
            else
                _coTank ??= tank;
        }

        _partyMask = mask;
    }

    /// <summary>Jobs in the party right now (for the config window and commands, outside the scan).</summary>
    private static ulong PartyMaskNow()
    {
        ulong mask = 0;
        foreach (var member in GetPartyMembers())
            if ((member.RealJob?.RowId ?? 0) is var row and not 0)
                mask |= JobBit(((Job)row).GetUpgradedJob());
        return mask;
    }

    private static void ResolveMainTank(Job myJob)
    {
        // Main tank: the tank the boss is attacking. With two bosses on the two
        // tanks (split phases) or none (boss untargetable), the last clear
        // answer stands, so the MT stays the MT through those phases.
        ulong targeted = 0;
        var targetedCount = 0;
        foreach (var tank in Tanks)
            if (BossTargets.Contains(tank.GameObjectId))
            {
                targeted = tank.GameObjectId;
                targetedCount++;
            }

        if (targetedCount == 1)
            _stickyMainTank = targeted;
        else if (targetedCount > 1 && _stickyMainTank == 0)
        {
            // Two bosses on the two tanks from the pull on (DSR P1): no history to
            // go by. Pick the same tank on both tanks' clients (the lower object
            // id), so one follows the MT rows and the other the OT rows. A tank
            // can fix their role in the settings instead.
            var lowest = ulong.MaxValue;
            foreach (var tank in Tanks)
                if (BossTargets.Contains(tank.GameObjectId) && tank.GameObjectId < lowest)
                    lowest = tank.GameObjectId;
            _stickyMainTank = lowest;
        }

        // A tank can fix their role instead (sheets say MT / OT for the whole fight).
        _mainTank = _offTank = null;
        var role = myJob.IsTank() ? All.Config.AllAutoMitPlanTankRole.Value : TankRoleAuto;
        if (role == TankRoleMain && _meAsTank is not null)
            _mainTank = _meAsTank;
        else if (role == TankRoleOff && _meAsTank is not null)
            _mainTank = _coTank;
        else
            foreach (var tank in Tanks)
                if (tank.GameObjectId == _stickyMainTank)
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
        // Resolving presses (the button's follow-up form): plans name them explicitly
        ["HoroscopeHeal"] = AST.HoroscopeHeal,
        ["HoroscopeActivation"] = AST.HoroscopeHeal,
        ["Microcosmos"] = 25875,
        ["LiturgyOfTheBellBurst"] = WHM.LiturgyOfTheBellRecast,
        ["Synastry"] = AST.Synastry,
        ["SunSign"] = AST.SunSign,
        ["LadyOfCrowns"] = AST.LadyOfCrown,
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
    ///     Actions with a short layer that should land close to the hit: handed
    ///     out at most this many seconds before it, whatever the plan lead.
    ///     Collective Unconscious' 10% lasts 5 s; Holy Sheltron's Knight's
    ///     Resolve, Bloodwhetting's / Nascent Flash's Stem the Flow and Heart of
    ///     Corundum's Clarity of Corundum last 4 s.
    /// </summary>
    private static readonly Dictionary<uint, float> MaxLead = new()
    {
        [AST.CollectiveUnconscious] = 4f,
        [PLD.Sheltron] = 4f,
        [WAR.RawIntuition] = 4f,
        [WAR.NascentFlash] = 4f,
        [GNB.HeartOfStone] = 4f,
    };

    /// <summary>Follow-up forms a planned action's button turns into: never the planned action itself.</summary>
    private static readonly HashSet<uint> FollowUps =
    [
        AST.StellarDetonation, 25875 /* Microcosmos */, AST.SunSign, AST.HoroscopeHeal, WHM.DivineCaress,
        WHM.LiturgyOfTheBellRecast, SCH.DissolveUnion, SCH.Consolation, PCT.TemperaGrassa, MNK.EarthsReply,
        25789 /* Improvised Finish: pressed by the Improvisation hold, at the right moment */,
    ];

    /// <summary>The shields a Eukrasian row's base action turns into under Eukrasia.</summary>
    private static bool IsEukrasianShieldOf(uint baseId, uint fired) =>
        baseId == SGE.Prognosis ? fired is SGE.EukrasianPrognosis or SGE.EukrasianPrognosis2
        : baseId == SGE.Diagnosis && fired == SGE.EukrasianDiagnosis;

    /// <summary>Whether a row's target (co-tank / MT / OT) applies to this action, or it is used on me.</summary>
    internal static bool UsesRowTarget(Lumina.Excel.Sheets.Action sheet) =>
        sheet.TargetArea || sheet.CanTargetParty || sheet.CanTargetAlly;

    /// <summary>
    ///     Party mitigation somebody else already put up: a second one would not
    ///     stack and would waste the cooldown (two melee both told to Feint).
    /// </summary>
    private static bool AlreadyCovered(uint baseId, IBattleChara me, float eta)
    {
        var enemy = CurrentTarget as IBattleChara;
        return baseId switch
        {
            RoleActions.Melee.Feint => Lasts(enemy, RoleActions.Melee.Debuffs.Feint, eta),
            RoleActions.Caster.Addle => Lasts(enemy, RoleActions.Caster.Debuffs.Addle, eta),
            RoleActions.Tank.Reprisal => Lasts(enemy, RoleActions.Tank.Debuffs.Reprisal, eta),
            MCH.Dismantle => Lasts(enemy, MCH.Debuffs.Dismantled, eta),
            BRD.Troubadour or MCH.Tactician or DNC.ShieldSamba =>
                Lasts(me, BRD.Buffs.Troubadour, eta) || Lasts(me, MCH.Buffs.Tactician, eta) ||
                Lasts(me, DNC.Buffs.ShieldSamba, eta),
            _ => false,
        };
    }

    /// <summary>Whether a status (from anyone) is up and still will be when the hit lands.</summary>
    private static bool Lasts(IBattleChara? holder, uint status, float eta) =>
        holder is not null && holder.HasStatus(status, out var st, anyOwner: true) &&
        (st.RemainingTime <= 0f || st.RemainingTime > MathF.Max(0f, eta) + 0.5f);

    /// <summary>
    ///     The row's actions for this job that can be pressed right now and would
    ///     work, in plan order: learned, off cooldown, the right kind for this
    ///     moment, castable (no cast-time spell while moving), close enough to the
    ///     hit, with a living target in range (or an enemy in reach for actions
    ///     used on one), and not already running on whoever it is for.
    /// </summary>
    /// <param name="eta">Seconds until the row's hit.</param>
    /// <param name="allowOgcd">oGCDs may be offered (a weave window, or the GCD is not in use).</param>
    /// <param name="allowGcd">GCD heals / shields may be offered (the GCD slot).</param>
    /// <param name="fired">What this row's hit already handed out (null: nothing yet).</param>
    internal static void AddReadyActions(MitPlanEntry entry, Job job, IGameObject? target, float eta, List<uint> list,
        bool allowOgcd, bool allowGcd, ICollection<uint>? fired)
    {
        if (!entry.ByJob.TryGetValue(job, out var planned))
            return;

        var me = LocalPlayer;
        if (me is null)
            return;
        if (target is IBattleChara { IsDead: true })
            return;

        bool? moving = null;
        uint wings = 0;
        foreach (var plannedAction in planned)
        {
            var baseId = plannedAction.BaseId;
            uint action;
            if (plannedAction.Eukrasian && !me.HasStatus(SGE.Buffs.Eukrasia))
            {
                // The shield already went out (on an Eukrasia that was up): no stray Eukrasia after it.
                var shieldDone = false;
                if (fired is not null)
                    foreach (var f in fired)
                        if (IsEukrasianShieldOf(baseId, f))
                            shieldDone = true;
                if (shieldDone)
                    continue;
                action = SGE.Eukrasia;
            }
            else
                action = OriginalHook(baseId);

            if (action == 0 || !action.LevelChecked() || !ActionReady(action))
                continue;

            // The button shows the action's follow-up (Earthly Star -> Stellar
            // Detonation, Macrocosmos -> Microcosmos, Liturgy -> the bell,
            // Neutral Sect -> Sun Sign, Temperance -> Divine Caress, ...): the
            // planned action itself was already used. Upgrades share the base's
            // recast, so they are never ready while it is on cooldown.
            if (action != baseId && !plannedAction.Eukrasian &&
                (FollowUps.Contains(action) ||
                 (GetAttackType(baseId) == ActionAttackType.Ability && IsOnCooldown(baseId))))
                continue;

            if (MaxLead.TryGetValue(baseId, out var maxLead) && eta > maxLead)
                continue;

            if (!ActionSheet.TryGetValue(action, out var sheet))
                continue;

            // Eukrasia does not use the GCD, so it goes in a weave window.
            var isGcd = action != SGE.Eukrasia &&
                        GetAttackType(action) is ActionAttackType.Spell or ActionAttackType.Weaponskill;
            if (isGcd ? !allowGcd : !allowOgcd)
                continue;

            // A cast-time spell cannot be cast while moving (Wrath may also block it).
            if (isGcd && (moving ??= IsMoving()) && CastTimeMs(action) > 0)
                continue;

            // Self-only actions on a co-tank / MT row are still used on me.
            var actionTarget = target is not null && UsesRowTarget(sheet) ? target : null;
            // The row's MT / OT is me: the action is used on me.
            if (actionTarget is not null && actionTarget.GameObjectId == me.GameObjectId && !sheet.TargetArea)
                actionTarget = null;
            if (!sheet.TargetArea)
            {
                if (actionTarget is not null)
                {
                    if (!InActionRange(action, actionTarget))
                        continue;
                }
                else if (!sheet.CanTargetSelf)
                {
                    // Needs another player (Nascent Flash, Intervention, Cover,
                    // Shirk on a self row): there is nobody to put it on.
                    if (!sheet.CanTargetHostile)
                        continue;
                    // Used on an enemy (Feint, Addle, Pneuma, Provoke).
                    if (!HasBattleTarget() || !InActionRange(action))
                        continue;
                }
                else if (NeedsEnemyInRange.Contains(baseId) && (!HasBattleTarget() || !InActionRange(action)))
                    continue;
            }

            var statusHolder = (actionTarget as IBattleChara) ?? me;
            if (ActiveStatuses.TryGetValue(baseId, out var statuses) &&
                statusHolder.HasStatusEffects(statuses, anyOwner: true))
                continue;
            if (AlreadyCovered(baseId, me, eta))
                continue;

            // Passage of Arms channels (any other action ends it): the row's
            // other actions go first.
            if (baseId == PLD.PassageOfArms)
            {
                wings = action;
                continue;
            }

            if (!list.Contains(action))
                list.Add(action);
        }

        if (wings != 0 && !list.Contains(wings))
            list.Add(wings);
    }

    /// <summary>Cast time after haste / Swiftcast, in ms (0 = instant).</summary>
    private static unsafe int CastTimeMs(uint action) =>
        ActionManager.GetAdjustedCastTime(ActionType.Action, action);

    /// <summary>Number of presses the row lists for this job (the hand-out budget).</summary>
    internal static int Budget(MitPlanEntry entry, Job job) =>
        entry.BudgetByJob.GetValueOrDefault(job);

    #endregion

    #region Toggles

    // The stored set holds, per plan, the ids the player turned off, plus
    // "+id" for rows that are off by default and the player turned on.
    internal static bool IsEntryEnabled(MitPlan plan, MitPlanEntry entry) =>
        IsEntryEnabled(Service.Configuration.AutoMitPlanDisabledEntries.GetValueOrDefault(plan.Name), entry);

    private static bool IsEntryEnabled(HashSet<string>? stored, MitPlanEntry entry) =>
        entry.Enabled
            ? stored is null || !stored.Contains(entry.Id)
            : stored is not null && stored.Contains(OnKey(entry));

    private static string OnKey(MitPlanEntry entry) => "+" + entry.Id;

    private static int _toggleVersion;
    private static readonly HashSet<uint> ReservedIds = [];
    private static (MitPlan? Plan, Job Job, ulong Party, int Toggles, bool MidPull) _reservedKey;

    /// <summary>
    ///     Actions the active plan can still hand out to this job (rows that are
    ///     on, whose conditions hold): the generic reaction keeps them for the
    ///     plan. Rebuilt only when the plan, job, party or toggles change.
    /// </summary>
    internal static HashSet<uint> ReservedFor(Job job)
    {
        var key = (ActivePlan, job, _partyMask, _toggleVersion, _joinedMidPull);
        if (key == _reservedKey)
            return ReservedIds;
        _reservedKey = key;
        ReservedIds.Clear();
        if (ActivePlan is not { } plan)
            return ReservedIds;
        var stored = Service.Configuration.AutoMitPlanDisabledEntries.GetValueOrDefault(plan.Name);
        foreach (var entry in plan.Entries)
        {
            if (!entry.ByJob.TryGetValue(job, out var actions) || !IsEntryEnabled(stored, entry) ||
                !ConditionsMet(entry) || (_joinedMidPull && entry.Trigger.Occurrence > 0))
                continue;
            foreach (var action in actions)
                ReservedIds.Add(action.BaseId);
        }

        return ReservedIds;
    }

    internal static void SetEntryEnabled(MitPlan plan, MitPlanEntry entry, bool enabled)
    {
        _toggleVersion++;
        var all = Service.Configuration.AutoMitPlanDisabledEntries;
        if (!all.TryGetValue(plan.Name, out var set))
            all[plan.Name] = set = [];
        if (entry.Enabled)
        {
            if (enabled)
                set.Remove(entry.Id);
            else
                set.Add(entry.Id);
        }
        else if (enabled)
            set.Add(OnKey(entry));
        else
            set.Remove(OnKey(entry));

        if (set.Count == 0)
            all.Remove(plan.Name);
        Service.Configuration.Save();
    }

    internal static void SetAllEntries(MitPlan plan, bool enabled)
    {
        _toggleVersion++;
        var all = Service.Configuration.AutoMitPlanDisabledEntries;
        var set = enabled
            ? plan.Entries.Where(e => !e.Enabled).Select(OnKey).ToHashSet()
            : plan.Entries.Where(e => e.Enabled).Select(e => e.Id).ToHashSet();
        if (set.Count == 0)
            all.Remove(plan.Name);
        else
            all[plan.Name] = set;
        Service.Configuration.Save();
    }

    /// <summary>Bumped whenever the player edits a row's actions (UI caches key on it).</summary>
    internal static int EditVersion { get; private set; }

    /// <summary>The actions a row uses for a job (the player's edit, else the plan's).</summary>
    internal static string[] ActionsFor(MitPlanEntry entry, string job) =>
        entry.EffectiveActions.GetValueOrDefault(job) ?? [];

    internal static bool IsEdited(MitPlanEntry entry, string job) => entry.EditedJobs.Contains(job);

    /// <summary>
    ///     Sets the player's own actions for a row and job (null = back to the
    ///     plan's). Saved in the settings and applied at once; a different plan
    ///     choice it causes waits for the pull to end like any other.
    /// </summary>
    internal static void SetActions(MitPlan plan, MitPlanEntry entry, string job, string[]? names)
    {
        var all = Service.Configuration.AutoMitPlanActionOverrides;
        if (!all.TryGetValue(plan.Name, out var rows))
            all[plan.Name] = rows = new Dictionary<string, Dictionary<string, string[]>>(StringComparer.OrdinalIgnoreCase);
        if (!rows.TryGetValue(entry.Id, out var jobs))
            rows[entry.Id] = jobs = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        var cleaned = names?.Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();
        // The same as the plan: keep following the plan (and its later corrections).
        if (cleaned is not null &&
            cleaned.Select(Key).SequenceEqual((entry.Actions.GetValueOrDefault(job) ?? []).Select(n => Key(n ?? "")),
                StringComparer.OrdinalIgnoreCase))
            cleaned = null;
        if (cleaned is null)
            jobs.Remove(job);
        else
            jobs[job] = cleaned;
        if (jobs.Count == 0)
            rows.Remove(entry.Id);
        if (rows.Count == 0)
            all.Remove(plan.Name);
        Service.Configuration.Save();

        BuildEntryActions(entry, rows.GetValueOrDefault(entry.Id), null);
        RebuildPlanAggregates(plan);
        EditVersion++;
        _toggleVersion++;
        _selectionVersion++; // the plan may now cover another job
    }

    /// <summary>Removes every edit the player made to a plan.</summary>
    internal static void ResetActions(MitPlan plan)
    {
        if (!Service.Configuration.AutoMitPlanActionOverrides.Remove(plan.Name))
            return;
        Service.Configuration.Save();
        foreach (var entry in plan.Entries)
            BuildEntryActions(entry, null, null);
        RebuildPlanAggregates(plan);
        EditVersion++;
        _toggleVersion++;
        _selectionVersion++;
    }

    /// <summary>An action a job can put on a plan row: its plan name and what the game calls it.</summary>
    internal readonly record struct PlanActionChoice(string Key, string Label, uint Id, int Level);

    private static readonly Dictionary<Job, PlanActionChoice[]> ChoicesByJob = [];

    /// <summary>The actions of the plan vocabulary this job can use, by level then name.</summary>
    internal static PlanActionChoice[] ChoicesFor(Job job)
    {
        if (ChoicesByJob.TryGetValue(job, out var cached))
            return cached;
        var seen = new HashSet<(uint, bool)>();
        var list = new List<PlanActionChoice>();
        foreach (var (key, id) in Vocabulary)
        {
            // A Eukrasian shield shares its base heal's id but is its own choice.
            var eukrasian = EukrasianNames.Contains(key);
            if (!seen.Add((id, eukrasian)) || !ActionSheet.TryGetValue(id, out var sheet))
                continue;
            var category = sheet.ClassJobCategory.ValueNullable;
            if (category is null || !category.Value.IsJobInCategory(job))
                continue;
            list.Add(new PlanActionChoice(key, LabelFor(key), id, eukrasian ? Math.Max((int)sheet.ClassJobLevel, 30) : sheet.ClassJobLevel));
        }

        var result = list.OrderBy(c => c.Level).ThenBy(c => c.Label, StringComparer.OrdinalIgnoreCase).ToArray();
        ChoicesByJob[job] = result;
        return result;
    }

    /// <summary>What the game calls a plan action name (for display).</summary>
    internal static string LabelFor(string name)
    {
        var key = Key(name);
        if (!Vocabulary.TryGetValue(key, out var id) || !ActionSheet.TryGetValue(id, out var sheet))
            return name;
        return EukrasianNames.Contains(key) ? $"Eukrasian {sheet.Name}" : sheet.Name.ToString();
    }

    /// <summary>Back to the plan's defaults (rows that are off by default stay off).</summary>
    internal static void ResetEntries(MitPlan plan)
    {
        _toggleVersion++;
        Service.Configuration.AutoMitPlanDisabledEntries.Remove(plan.Name);
        Service.Configuration.Save();
    }

    internal static void SelectPlan(uint territory, Job job, string? planName)
    {
        var key = ChoiceKey(territory, job);
        if (string.IsNullOrEmpty(planName))
            Service.Configuration.AutoMitPlanChoice.Remove(key);
        else
            Service.Configuration.AutoMitPlanChoice[key] = planName;
        Service.Configuration.Save();
        _selectionVersion++; // re-resolved on the next scan (after the pull, if in one)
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

    /// <summary>Plans are being (re)loaded in the background.</summary>
    internal static bool IsLoading => _loading != 0;

    /// <summary>A different plan was chosen during the pull: it takes over when the pull ends.</summary>
    internal static bool SwitchPending => _switchPending && InCombat();

    #endregion
}
