#region

using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using ECommons.ImGuiMethods;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using WrathCombo.Combos.PvE;
using WrathCombo.Combos.PvE.Content;
using WrathCombo.Core;
using WrathCombo.Services;

#endregion

namespace WrathCombo.Window.Tabs;

/// <summary>
///     Everything about auto-mitigation on one page: on/off, the generic
///     reaction, fight plans (choice, timing, tank role, ground placement), the
///     plan's hits with a toggle each, and the player's own actions per hit.
/// </summary>
internal static class MitigationTab
{
    private static readonly (string Fight, uint Territory, string Label)[] KnownFights =
    [
        ("UCOB", 733, "UCoB: The Unending Coil of Bahamut"),
        ("UWU", 777, "UWU: The Weapon's Refrain"),
        ("TEA", 887, "TEA: The Epic of Alexander"),
        ("DSR", 968, "DSR: Dragonsong's Reprise"),
        ("TOP", 1122, "TOP: The Omega Protocol"),
        ("FRU", 1238, "FRU: Futures Rewritten"),
        ("UMAD", 1363, "UMAD: Dancing Mad"),
        ("M9S", 1321, "M9S: AAC Heavyweight M1 (Savage)"),
        ("M10S", 1323, "M10S: AAC Heavyweight M2 (Savage)"),
        ("M11S", 1325, "M11S: AAC Heavyweight M3 (Savage)"),
        ("M12S", 1327, "M12S: AAC Heavyweight M4 (Savage)"),
    ];

    private static readonly Job[] Jobs =
    [
        Job.PLD, Job.WAR, Job.DRK, Job.GNB,
        Job.WHM, Job.SCH, Job.AST, Job.SGE,
        Job.MNK, Job.DRG, Job.NIN, Job.SAM, Job.RPR, Job.VPR,
        Job.BRD, Job.MCH, Job.DNC,
        Job.BLM, Job.SMN, Job.RDM, Job.PCT,
    ];

    // The ultimates and the savage tier, plus any other duty one of the loaded plans (your own) covers.
    private static (string Fight, uint Territory, string Label)[] Fights = KnownFights;
    private static IReadOnlyList<MitPlan>? _fightsFor;

    private static void RefreshFights()
    {
        var plans = MitigationPlans.Plans;
        if (ReferenceEquals(plans, _fightsFor))
            return;
        _fightsFor = plans;
        var list = KnownFights.ToList();
        foreach (var plan in plans)
        foreach (var territory in plan.Territory)
            if (list.FindIndex(f => f.Territory == territory) < 0)
            {
                var name = plan.Fight.Length > 0 ? plan.Fight : $"Duty {territory}";
                list.Add((name, territory, $"{name} (your plan, territory {territory})"));
            }

        Fights = list.ToArray();
        if (_fight >= Fights.Length || !_fightPicked)
            _fight = -1;
    }

    private static int _fight = -1;
    private static bool _fightPicked;
    private static Job _job = Job.ADV;
    private static string _search = "";
    private static bool _onlyMine = true;
    private static string _phase = "";

    // Row list cache (rebuilt only when what it shows changes)
    private static readonly List<RowView> Rows = [];
    private static (MitPlan? Plan, Job Job, int Edits, string Search, bool OnlyMine, string Phase, int Load) _rowsKey;
    private static string[] _phases = [];

    private sealed record RowView(MitPlanEntry Entry, string Phase, string Time, string Name, string For,
        string Actions, bool Edited, string Flags, string Tooltip);

    // Action editor
    private static MitPlan? _editPlan;
    private static MitPlanEntry? _editEntry;
    private static string _editJob = "";
    private static readonly List<string> EditList = [];
    private static string _addSearch = "";
    private static bool _openEditor;

    internal static void Draw()
    {
        RefreshFights();
        ImGuiEx.TextWrapped("Auto-mitigation queues your mitigation into your rotation's weave slots shortly before a hit. " +
                            "In the ultimates and in M9S-M12S savage it can follow a fight plan (a community mitigation sheet): which cooldown goes on which hit, per job. " +
                            "Pick your plan and role here, turn hits off (for example when your co-tank invulns them) and change the actions you use on each hit.");
        ImGui.Spacing();
        DrawStatus();
        ImGui.Spacing();

        if (ImGui.CollapsingHeader("Reaction to castbars, markers and the timeline"))
        {
            using var indent = ImRaii.PushIndent();
            All.Config.DrawAutoMitGeneral();
        }

        if (ImGui.CollapsingHeader("Fight plans: settings", ImGuiTreeNodeFlags.DefaultOpen))
        {
            using var indent = ImRaii.PushIndent();
            All.Config.DrawAutoMitPlansToggle();
            All.Config.DrawAutoMitPlanSettings();
            ImGui.Spacing();
            DrawLoadInfo();
        }

        if (ImGui.CollapsingHeader("Fight plans: hits and your actions", ImGuiTreeNodeFlags.DefaultOpen))
        {
            using var indent = ImRaii.PushIndent();
            DrawPlanPicker();
        }

        if (ImGui.CollapsingHeader("ACT overlay"))
        {
            using var indent = ImRaii.PushIndent();
            DrawActOverlay();
        }

        DrawEditor();
    }

    #region Status

    private static void DrawStatus()
    {
        var on = ActionResolution.IsAutoMitigationEnabled();
        if (ImGui.Checkbox("Auto-Mitigation enabled", ref on))
            ActionResolution.SetAutoMitigation(on, out _);
        ImGui.SameLine();
        ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, "(also /mytweak mit, or the Stream Deck key)");

        var territory = (uint)Svc.ClientState.TerritoryType;
        var here = Array.FindIndex(Fights, f => f.Territory == territory);
        if (here < 0)
        {
            ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, "Not in a duty with a plan: the plans below are shown for preview and set-up.");
            return;
        }

        var job = Player.Available ? Player.Job.GetUpgradedJob() : Job.ADV;
        var plan = MitigationPlans.CurrentDutyPlan();
        ImGui.TextUnformatted($"In {Fights[here].Fight} as {job}: " +
                              (!Combos.PvE.All.Config.AllAutoMitPlans ? "plans are turned off." :
                                  plan is null ? "no plan covers this job." : $"following \"{plan.Name}\"."));
        if (MitigationPlans.SwitchPending)
            ImGuiEx.TextWrapped(ImGuiColors.DalamudYellow, "A different plan was picked during this pull; it takes over when the pull ends.");
        if (CustomComboNS.Functions.CustomComboFunctions.InCombat())
            ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, $"Next: {AutoMitigation.DebugPlan}");
    }

    private static void DrawLoadInfo()
    {
        ImGui.TextUnformatted(MitigationPlans.IsLoading ? "Loading plans..." : $"Plans loaded: {MitigationPlans.Plans.Count}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Reload"))
            MitigationPlans.Reload();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Re-reads the shipped plans and your own plan files.");
        ImGui.SameLine();
        if (ImGui.SmallButton("Open my plans folder"))
            OpenFolder(MitigationPlans.UserPlanDirectory);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Your own plan files (.json) go here; one with the same name as a shipped plan replaces it.\n{MitigationPlans.UserPlanDirectory}");
        if (MitigationPlans.LoadError.Length > 0)
            ImGuiEx.TextWrapped(ImGuiColors.DalamudRed, MitigationPlans.LoadError);
    }

    private static void OpenFolder(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Svc.Log.Warning(ex, "[MitPlans] Could not open the plans folder");
        }
    }

    #endregion

    #region ACT overlay

    private const string OverlayDownload =
        "https://github.com/meowmeowmeowie1/meow/releases/latest/download/mytweak-mit-overlay.html";
    private static long _overlayCopiedAt;

    private static void DrawActOverlay()
    {
        ImGuiEx.TextWrapped("The ACT overlay shows the same plans on screen: your mitigation in big text in the middle when it is time " +
                            "(your co-healer's / co-tank's under it in smaller text), and a table at the side with the coming hits: " +
                            "time left, cast name and the mitigation needed. Where no plan covers your job it suggests mitigation for raidwide " +
                            "and tankbuster castbars. It runs in ACT's OverlayPlugin and works without this plugin.");
        if (ImGui.Button("Copy my settings for the ACT overlay"))
        {
            ImGui.SetClipboardText(OverlaySettingsJson());
            _overlayCopiedAt = Environment.TickCount64;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Your plan choices, hit toggles, action changes, tank role and lead.\n" +
                             "Paste it in the overlay: settings (gear) -> From the MyTweak plugin -> Import.");
        if (_overlayCopiedAt != 0 && Environment.TickCount64 - _overlayCopiedAt < 3000)
        {
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.HealerGreen, "Copied");
        }

        ImGui.SameLine();
        if (ImGui.Button("Download the overlay"))
            try
            {
                Dalamud.Utility.Util.OpenLink(OverlayDownload);
            }
            catch (Exception ex)
            {
                Svc.Log.Warning(ex, "[MitPlans] Could not open the overlay download");
            }

        ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey,
            "In ACT: Plugins -> OverlayPlugin.dll -> New -> Preset \"Custom\", type \"MiniParse\" -> " +
            "URL: the downloaded file; size the overlay over the whole game window. Your own plan files are not carried over; " +
            "the overlay has the shipped plans.");
    }

    /// <summary>The overlay's import text: the same keys and names the overlay uses.</summary>
    internal static string OverlaySettingsJson()
    {
        var cfg = Service.Configuration;
        var role = All.Config.AllAutoMitPlanTankRole.Value switch
        {
            MitigationPlans.TankRoleMain => "mt",
            MitigationPlans.TankRoleOff => "ot",
            _ => "both",
        };
        return JsonConvert.SerializeObject(new
        {
            mytweakOverlay = 1,
            choices = cfg.AutoMitPlanChoice,
            disabled = cfg.AutoMitPlanDisabledEntries,
            overrides = cfg.AutoMitPlanActionOverrides,
            role,
            lead = (float)All.Config.AllAutoMitPlanLead,
        });
    }

    #endregion

    #region Plan picker and rows

    private static void DrawPlanPicker()
    {
        var territory = (uint)Svc.ClientState.TerritoryType;
        if (_fight < 0)
        {
            var here = Array.FindIndex(Fights, f => f.Territory == territory);
            _fight = here >= 0 ? here : 0;
        }

        if (_job == Job.ADV)
            _job = Player.Available && Array.IndexOf(Jobs, Player.Job.GetUpgradedJob()) >= 0
                ? Player.Job.GetUpgradedJob()
                : Job.WAR;

        var fight = Fights[_fight];
        ImGui.SetNextItemWidth(300f.Scale());
        using (var combo = ImRaii.Combo("Fight", fight.Label))
            if (combo)
                for (var i = 0; i < Fights.Length; i++)
                    if (ImGui.Selectable(Fights[i].Label, i == _fight))
                    {
                        _fight = i;
                        _fightPicked = true;
                    }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(90f.Scale());
        using (var combo = ImRaii.Combo("Job", _job.ToString()))
            if (combo)
                foreach (var job in Jobs)
                    if (ImGui.Selectable(job.ToString(), job == _job))
                        _job = job;

        fight = Fights[_fight];
        var plans = MitigationPlans.PlansFor(fight.Territory).ToList();
        if (plans.Count == 0)
        {
            ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, MitigationPlans.IsLoading ? "Loading..." : "No plan for this fight.");
            return;
        }

        var shown = MitigationPlans.PlanForPage(fight.Territory, _job);
        var chosen = MitigationPlans.HasChoice(fight.Territory, _job);
        ImGui.SetNextItemWidth(400f.Scale());
        var preview = shown is null ? $"no plan has rows for {_job}" : chosen ? shown.Name : $"Automatic: {shown.Name}";
        using (var combo = ImRaii.Combo($"Plan for {fight.Fight} on {_job}", preview))
            if (combo)
            {
                if (ImGui.Selectable("Automatic (best match for your job and party)", !chosen))
                    MitigationPlans.SelectPlan(fight.Territory, _job, null);
                foreach (var plan in plans)
                {
                    var covers = MitigationPlans.CanPick(plan, _job);
                    using (ImRaii.Disabled(!covers))
                        if (ImGui.Selectable(covers ? plan.Name : $"{plan.Name}  (no rows for {_job})",
                                chosen && ReferenceEquals(plan, shown)))
                            MitigationPlans.SelectPlan(fight.Territory, _job, plan.Name);
                    if (ImGui.IsItemHovered() && plan.Source.Length > 0)
                        ImGui.SetTooltip($"Jobs: {string.Join(", ", plan.Jobs)}\n{plan.Source}");
                }
            }

        if (shown is null)
        {
            ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey,
                $"None of the {plans.Count} plans for {fight.Fight} has rows for {_job}. Pick another job to see them.");
            return;
        }

        if (!chosen && MitigationPlans.AutomaticDependsOnParty(fight.Territory, _job))
        {
            if (ImGui.SmallButton("Pin this plan"))
                MitigationPlans.SelectPlan(fight.Territory, _job, shown.Name);
            ImGui.SameLine();
            ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey,
                "Automatic picks the plan that fits your party's tanks / healers in the duty, so it can differ from this one. " +
                "Pin it to be sure your hit toggles and action changes are the ones used.");
        }

        DrawPlan(shown);
    }

    private static void DrawPlan(MitPlan plan)
    {
        if (plan.Source.Length > 0)
        {
            if (ImGui.SmallButton("Open source##mitsource"))
                foreach (var url in plan.Source.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        try
                        {
                            Dalamud.Utility.Util.OpenLink(url);
                        }
                        catch (Exception ex)
                        {
                            Svc.Log.Warning(ex, "[MitPlans] Could not open the plan source");
                        }

            ImGui.SameLine();
            ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, plan.Source);
        }

        if (plan.UnknownNames.Length > 0)
            ImGuiEx.TextWrapped(ImGuiColors.DalamudOrange, $"Unknown names (skipped): {string.Join(", ", plan.UnknownNames)}");

        // Row toggles
        if (ImGui.SmallButton("All hits on"))
            MitigationPlans.SetAllEntries(plan, true);
        ImGui.SameLine();
        if (ImGui.SmallButton("All hits off"))
            MitigationPlans.SetAllEntries(plan, false);
        ImGui.SameLine();
        if (ImGui.SmallButton("Plan's defaults"))
            MitigationPlans.ResetEntries(plan);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Turns every hit back to the plan's default (rows marked 'off by default' stay off).");
        ImGui.SameLine();
        var ctrl = ImGui.GetIO().KeyCtrl;
        using (ImRaii.Disabled(!ctrl))
            if (ImGui.SmallButton("Undo all my action changes"))
                MitigationPlans.ResetActions(plan);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Hold Ctrl and click: every hit of this plan goes back to the plan's own actions.");

        // Filters
        ImGui.SetNextItemWidth(220f.Scale());
        ImGui.InputTextWithHint("##mitsearch", "Search hits, notes, ids...", ref _search, 64);
        ImGui.SameLine();
        ImGui.Checkbox($"Only hits with {_job} actions", ref _onlyMine);
        ImGui.SameLine();
        RebuildRows(plan);
        ImGui.SetNextItemWidth(140f.Scale());
        using (var combo = ImRaii.Combo("Phase", _phase.Length == 0 ? "All phases" : _phase))
            if (combo)
            {
                if (ImGui.Selectable("All phases", _phase.Length == 0))
                    _phase = "";
                foreach (var phase in _phases)
                    if (ImGui.Selectable(phase, phase == _phase))
                        _phase = phase;
            }

        RebuildRows(plan);
        DrawRows(plan);
    }

    private static void RebuildRows(MitPlan plan)
    {
        var key = (plan, _job, MitigationPlans.EditVersion, _search, _onlyMine, _phase, MitigationPlans.Plans.Count);
        if (key == _rowsKey)
            return;
        _rowsKey = key;
        Rows.Clear();
        _phases = plan.Entries.Select(e => e.Phase).Where(p => p.Length > 0).Distinct().ToArray();
        var job = _job.ToString();
        foreach (var entry in plan.Entries)
        {
            var actions = MitigationPlans.ActionsFor(entry, job);
            if (_onlyMine && actions.Length == 0)
                continue;
            if (_phase.Length > 0 && entry.Phase != _phase)
                continue;
            if (_search.Length > 0 &&
                !(entry.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) ||
                  entry.Note.Contains(_search, StringComparison.OrdinalIgnoreCase) ||
                  entry.Id.Contains(_search, StringComparison.OrdinalIgnoreCase)))
                continue;

            var who = entry.Role switch { "MT" => "MT", "OT" => "OT", _ => "" };
            var onWhom = entry.TargetIcon != 0
                ? "on " + (entry.TargetName.Length > 0 ? entry.TargetName : "the marked player")
                : entry.Target switch { "cotank" => "on co-tank", "mt" => "on MT", "ot" => "on OT", _ => "" };
            var flags = (entry.Enabled ? "" : "off by default ") + (entry.CanFire && !entry.Manual ? "" : "press yourself");
            var tip = $"Row id: {entry.Id}" +
                      (entry.Trigger.Occurrence > 0 ? $"\nOccurrence: {entry.Trigger.Occurrence}" : "") +
                      (entry.Conditions.Length > 0 ? $"\nOnly when: {string.Join(", ", entry.Conditions)}" : "") +
                      $"\nPlan's {job} actions: " +
                      (entry.Actions.TryGetValue(job, out var original) && original.Length > 0
                          ? string.Join(" + ", original.Select(MitigationPlans.LabelFor))
                          : "none") +
                      (entry.Note.Length > 0 ? $"\n\n{entry.Note}" : "");
            Rows.Add(new RowView(entry, entry.Phase, entry.Time, entry.Name, string.Join(" ", new[] { who, onWhom }.Where(x => x.Length > 0)),
                actions.Length == 0 ? "-" : string.Join(" + ", actions.Select(MitigationPlans.LabelFor)),
                MitigationPlans.IsEdited(entry, job), flags.Trim(), tip));
        }
    }

    private static void DrawRows(MitPlan plan)
    {
        if (Rows.Count == 0)
        {
            ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, "No hits match.");
            return;
        }

        using var table = ImRaii.Table("##mitrows", 7,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Resizable |
            ImGuiTableFlags.SizingStretchProp);
        if (!table)
            return;

        ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 28f.Scale());
        ImGui.TableSetupColumn("Phase", ImGuiTableColumnFlags.WidthFixed, 70f.Scale());
        ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, 60f.Scale());
        ImGui.TableSetupColumn("Hit", ImGuiTableColumnFlags.WidthStretch, 2.2f);
        ImGui.TableSetupColumn("For", ImGuiTableColumnFlags.WidthFixed, 90f.Scale());
        ImGui.TableSetupColumn($"Your actions ({_job})", ImGuiTableColumnFlags.WidthStretch, 2.6f);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 44f.Scale());
        ImGui.TableHeadersRow();

        foreach (var row in Rows)
        {
            using var id = ImRaii.PushId(row.Entry.Id);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            var enabled = MitigationPlans.IsEntryEnabled(plan, row.Entry);
            if (ImGui.Checkbox("##on", ref enabled))
                MitigationPlans.SetEntryEnabled(plan, row.Entry, enabled);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Phase);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Time);
            ImGui.TableNextColumn();
            using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey, !enabled))
                ImGui.TextUnformatted(row.Name);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(row.Tooltip);
            if (row.Flags.Length > 0)
            {
                ImGui.SameLine();
                ImGuiEx.Text(ImGuiColors.DalamudOrange, $"({row.Flags})");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(row.Flags.Contains("press yourself")
                        ? "This hit has no castbar and no fixed lead-up, so it cannot be timed: press its actions yourself."
                        : "Off by default: this hit cannot be told apart from other casts of the same mechanic. Tick it only if you know when it fires.");
            }
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.For);
            ImGui.TableNextColumn();
            if (row.Edited)
                ImGuiEx.TextWrapped(ImGuiColors.DalamudYellow, row.Actions + "  (yours)");
            else
                ImGuiEx.TextWrapped(row.Actions);
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Edit"))
                StartEdit(plan, row.Entry);
        }
    }

    #endregion

    #region Action editor

    private static void StartEdit(MitPlan plan, MitPlanEntry entry)
    {
        _editPlan = plan;
        _editEntry = entry;
        _editJob = _job.ToString();
        EditList.Clear();
        EditList.AddRange(MitigationPlans.ActionsFor(entry, _editJob));
        _addSearch = "";
        _openEditor = true;
    }

    private static void DrawEditor()
    {
        const string popup = "Your actions for this hit###mitedit";
        if (_openEditor)
        {
            ImGui.OpenPopup(popup);
            _openEditor = false;
        }

        ImGui.SetNextWindowSize(new Vector2(520f, 0f).Scale(), ImGuiCond.Appearing);
        var open = true;
        using var modal = ImRaii.PopupModal(popup, ref open, ImGuiWindowFlags.NoSavedSettings);
        if (!modal || _editPlan is null || _editEntry is null)
            return;

        var entry = _editEntry;
        ImGui.TextUnformatted($"{entry.Phase} {entry.Time}  {entry.Name}");
        ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, $"{_editPlan.Name} - {_editJob}");
        if (entry.Note.Length > 0)
            ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, entry.Note);
        ImGui.Separator();

        ImGui.TextUnformatted("Used in this order, in the weave slots before the hit:");
        var remove = -1;
        var swap = -1;
        for (var i = 0; i < EditList.Count; i++)
        {
            using var id = ImRaii.PushId(i);
            ImGui.TextUnformatted($"{i + 1}. {MitigationPlans.LabelFor(EditList[i])}");
            ImGui.SameLine(300f.Scale());
            using (ImRaii.Disabled(i == 0))
                if (ImGui.SmallButton("Up"))
                    swap = i - 1;
            ImGui.SameLine();
            using (ImRaii.Disabled(i == EditList.Count - 1))
                if (ImGui.SmallButton("Down"))
                    swap = i;
            ImGui.SameLine();
            if (ImGui.SmallButton("Remove"))
                remove = i;
        }

        if (EditList.Count == 0)
            ImGuiEx.TextWrapped(ImGuiColors.DalamudGrey, "Nothing: this hit gets no action from you.");
        if (swap >= 0)
            (EditList[swap], EditList[swap + 1]) = (EditList[swap + 1], EditList[swap]);
        if (remove >= 0)
            EditList.RemoveAt(remove);

        ImGui.Spacing();
        if (Enum.TryParse<ECommons.ExcelServices.Job>(_editJob, true, out var job))
        {
            ImGui.SetNextItemWidth(260f.Scale());
            using var combo = ImRaii.Combo("Add an action", "choose...", ImGuiComboFlags.HeightLarge);
            if (combo)
            {
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##addsearch", "Search...", ref _addSearch, 32);
                foreach (var choice in MitigationPlans.ChoicesFor(job))
                {
                    if (_addSearch.Length > 0 && !choice.Label.Contains(_addSearch, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (ImGui.Selectable($"{choice.Label}  (lv {choice.Level})##{choice.Key}"))
                        EditList.Add(choice.Key);
                }
            }
        }

        ImGui.Separator();
        if (ImGui.Button("Save"))
        {
            var (plan, row) = Current(_editPlan, entry);
            MitigationPlans.SetActions(plan, row, _editJob, EditList.ToArray());
            Close();
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(!MitigationPlans.IsEdited(entry, _editJob)))
            if (ImGui.Button("Use the plan's actions"))
            {
                var (plan, row) = Current(_editPlan, entry);
                MitigationPlans.SetActions(plan, row, _editJob, null);
                Close();
            }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
            Close();
        return;

        // Plans reloaded while the editor was open: apply to the loaded copy.
        static (MitPlan, MitPlanEntry) Current(MitPlan plan, MitPlanEntry entry)
        {
            var now = MitigationPlans.Plans.FirstOrDefault(p => p.Name.Equals(plan.Name, StringComparison.OrdinalIgnoreCase));
            var row = now?.Entries.FirstOrDefault(e => e.Id == entry.Id);
            return now is not null && row is not null ? (now, row) : (plan, entry);
        }

        void Close()
        {
            _editEntry = null;
            _editPlan = null;
            ImGui.CloseCurrentPopup();
        }
    }

    #endregion
}
