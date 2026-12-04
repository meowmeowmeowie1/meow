using Dalamud.Interface.Colors;
using ECommons.ImGuiMethods;
using WrathCombo.CustomComboNS.Functions;
using WrathCombo.Extensions;
using WrathCombo.Window;
using WrathCombo.Window.Functions;
using WrathCombo.Resources.Localization.JobConfigs;
namespace WrathCombo.Combos.PvE;

internal partial class All
{
    internal static class Config
    {
        internal static void Draw(Preset preset)
        {
            switch (preset)
            {
                case Preset.ALL_Tank_Reprisal:
                    UserConfig.DrawSliderInt(0, 9, AllTankReprisalThreshold,
                        Text.FormatAndCache(Generics.TimeRemainingOnOthers, Tank.Role.Reprisal.ActionName()));
                    break;

                case Preset.ALL_Caster_Addle:
                    UserConfig.DrawSliderInt(0, 5, AllCasterAddleThreshold,
                        Text.FormatAndCache(Generics.TimeRemainingOnOthers, Caster.Role.Addle.ActionName()));
                    break;

                case Preset.ALL_Melee_Feint:
                    UserConfig.DrawSliderInt(0, 5, AllMeleeFeintThreshold,
                        Text.FormatAndCache(Generics.TimeRemainingOnOthers, Melee.Role.Feint.ActionName()));
                    break;

                case Preset.ALL_Ranged_Mitigation:
                    UserConfig.DrawSliderInt(0, 5, AllRangedMitigationThreshold,
                        Text.FormatAndCache(Generics.TimeRemainingOnOthers3,
                            BRD.Troubadour.ActionName(), MCH.Tactician.ActionName(), DNC.ShieldSamba.ActionName()
                        ));
                    break;

                case Preset.ALL_AutoMitigation:
                    DrawAutoMitGeneral();
                    DrawAutoMitPlansToggle();
                    if (AllAutoMitPlans)
                    {
                        ImGui.Indent();
                        DrawAutoMitPlanSettings();
                        ImGui.Spacing();
                        if (ImGui.Button("Open the Mitigation page (plans, hits, your actions)"))
                            P.ConfigWindow.OpenWindow = OpenWindow.Mitigation;
                        ImGui.Unindent();
                    }
                    break;

                case Preset.ALL_Healer_RescueRetargeting:
                    ImGui.Indent();
                    ImGuiEx.TextWrapped(ImGuiColors.DalamudYellow, Generics.AllHealerRetargetting);
                    ImGui.Unindent();
                    UserConfig.DrawHorizontalMultiChoice(AllHealerRescueRetargetingOptions, Generics.FieldMouseover, string.Format(Generics.WillAdd_0_ToThePriorityStack, Generics.FieldMouseover), 3, 0);
                    UserConfig.DrawHorizontalMultiChoice(AllHealerRescueRetargetingOptions, Generics.FocusTarget, string.Format(Generics.WillAdd_0_ToThePriorityStack, Generics.FocusTarget), 3, 1);
                    UserConfig.DrawHorizontalMultiChoice(AllHealerRescueRetargetingOptions, Generics.SoftTarget, string.Format(Generics.WillAdd_0_ToThePriorityStack, Generics.SoftTarget), 3, 2);
                    break;
            }
        }

        /// <summary>The generic castbar / marker / timeline reaction options (also on the Mitigation page).</summary>
        internal static void DrawAutoMitGeneral()
        {
            UserConfig.DrawAdditionalBoolChoice(AllAutoMitRaidwide, "Raidwides",
                "Mitigate detected raidwides: Reprisal + party mitigation (tanks), Feint (melee), Troubadour / Tactician / Shield Samba (ranged), Addle + Magick Barrier / Manaward / Tempera Coat / Radiant Aegis (casters), Temperance / Expedient / Kerachole / Holos / Collective Unconscious (healers).");
            UserConfig.DrawSliderFloat(0.5f, 10f, AllAutoMitRaidwideLead,
                "Raidwide lead time: start mitigating this many seconds before the hit", decimals: 1);
            UserConfig.DrawSliderInt(1, 3, AllAutoMitRaidwideBudget,
                "Mitigation actions per raidwide");
            UserConfig.DrawAdditionalBoolChoice(AllAutoMitTankbuster, "Tankbusters (tanks)",
                "When a tankbuster is aimed at you: a short mitigation (Holy Sheltron / Bloodwhetting / The Blackest Night / Heart of Corundum) then one big mitigation (Guardian / Damnation / Shadowed Vigil / Great Nebula, else Rampart). Never stacks two big mitigations.");
            UserConfig.DrawSliderFloat(0.5f, 10f, AllAutoMitTankbusterLead,
                "Tankbuster lead time: start mitigating this many seconds before the hit", decimals: 1);
            UserConfig.DrawAdditionalBoolChoice(AllAutoMitTankbusterShortOnly, "Short mitigation only for unconfirmed busters",
                "Any single-target boss cast aimed at you counts as a tankbuster. With this on, only the short mitigation is used for those; the big mitigation is kept for busters confirmed by a tankbuster marker, the known-buster list or the BossModReborn timeline.");
            UserConfig.DrawAdditionalBoolChoice(AllAutoMitHeals, "Self-heals (DPS)",
                "Also use Second Wind / Bloodbath when damage is incoming and your HP is at or below the threshold.");
            UserConfig.DrawSliderInt(1, 100, AllAutoMitHealHP, "Self-heal HP% threshold");
            UserConfig.DrawAdditionalBoolChoice(AllAutoMitBossOnly, "Boss encounters only",
                "Only mitigate while fighting a boss, so cooldowns are not spent on trash packs.");
            UserConfig.DrawAdditionalBoolChoice(AllAutoMitTimeline, "Use BossModReborn's timeline",
                "If BossModReborn is installed and has a module for the current fight, its timeline (next raidwide / tankbuster) is read too, so mitigation is queued even for instant or untelegraphed hits. Ignored when BossModReborn is not loaded.");
        }

        internal static void DrawAutoMitPlansToggle() =>
            UserConfig.DrawAdditionalBoolChoice(AllAutoMitPlans, "Follow fight mitigation plans",
                "In duties that have a mitigation plan (the ultimates, transcribed from community mitigation sheets), use the plan's cooldown assignments for your job. Pick the plan, turn hits off and change your actions on the Mitigation page.");

        /// <summary>Plan timing, tank role and ground placement (also on the Mitigation page).</summary>
        internal static void DrawAutoMitPlanSettings()
        {
            UserConfig.DrawSliderFloat(1f, 10f, AllAutoMitPlanLead,
                "Plan lead time: start a row's actions this many seconds before its hit", decimals: 1);
            UserConfig.DrawAdditionalBoolChoice(AllAutoMitPlanOnly, "Keep the plan's cooldowns for the plan",
                "While a plan covers your job, the generic reaction to castbars, markers and the timeline still runs, but never spends a cooldown the plan assigns to you, so it is there for the hit the plan put it on. Off: the generic reaction may use any cooldown.");
            ImGui.TextUnformatted("Tanks: rows marked MT / OT are for");
            UserConfig.DrawHorizontalRadioButton(AllAutoMitPlanTankRole, "Automatic",
                "Whoever the boss is attacking is the MT. In phases where two bosses are on the two tanks (or the boss is untargetable), the last tank that held the boss alone stays the MT.", Content.MitigationPlans.TankRoleAuto);
            UserConfig.DrawHorizontalRadioButton(AllAutoMitPlanTankRole, "I am MT",
                "You follow the sheet's MT rows for the whole fight. A castbar aimed at a specific player still counts for that player.", Content.MitigationPlans.TankRoleMain);
            UserConfig.DrawHorizontalRadioButton(AllAutoMitPlanTankRole, "I am OT",
                "You follow the sheet's OT rows for the whole fight. A castbar aimed at a specific player still counts for that player.", Content.MitigationPlans.TankRoleOff);
            ImGui.TextUnformatted("Ground-targeted actions (Sacred Soil, Asylum, Liturgy of the Bell, Earthly Star):");
            UserConfig.DrawHorizontalRadioButton(AllAutoMitGroundTarget, "On me",
                "Placed where you stand.", 0);
            UserConfig.DrawHorizontalRadioButton(AllAutoMitGroundTarget, "On the boss",
                "Placed on your target if it is a boss, else the nearest boss; stepped toward it if it is out of range. Falls back to you when no boss is in view.", Content.AutoMitigation.GroundOnBoss);
        }

        #region Variables

        public static readonly UserInt
            AllTankReprisalThreshold = new("AllTankReprisalThreshold"),
            AllCasterAddleThreshold = new("AllCasterAddleThreshold"),
            AllMeleeFeintThreshold = new("AllMeleeFeintThreshold"),
            AllRangedMitigationThreshold = new("AllRangedMitigationThreshold");

        public static readonly UserBoolArray AllHealerRescueRetargetingOptions = new("ALL_Healer_RescueRetargetingOptions");

        // Auto-Mitigation (ALL_AutoMitigation)
        public static readonly UserBool
            AllAutoMitRaidwide = new("AllAutoMitRaidwide", true),
            AllAutoMitTankbuster = new("AllAutoMitTankbuster", true),
            AllAutoMitTankbusterShortOnly = new("AllAutoMitTankbusterShortOnly"),
            AllAutoMitHeals = new("AllAutoMitHeals"),
            AllAutoMitBossOnly = new("AllAutoMitBossOnly"),
            AllAutoMitTimeline = new("AllAutoMitTimeline", true),
            AllAutoMitPlans = new("AllAutoMitPlans", true),
            AllAutoMitPlanOnly = new("AllAutoMitPlanOnly", true);

        public static readonly UserFloat
            AllAutoMitRaidwideLead = new("AllAutoMitRaidwideLead", 5f),
            AllAutoMitTankbusterLead = new("AllAutoMitTankbusterLead", 3f),
            AllAutoMitPlanLead = new("AllAutoMitPlanLead", 5f);

        public static readonly UserInt
            AllAutoMitRaidwideBudget = new("AllAutoMitRaidwideBudget", 1),
            AllAutoMitHealHP = new("AllAutoMitHealHP", 60),
            AllAutoMitGroundTarget = new("AllAutoMitGroundTarget", 0),
            AllAutoMitPlanTankRole = new("AllAutoMitPlanTankRole", 0);

        #endregion
    }
}
