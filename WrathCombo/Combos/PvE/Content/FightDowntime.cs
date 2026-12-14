#region

using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using ECommons.GameFunctions;
using ECommons.Throttlers;

#endregion

namespace WrathCombo.Combos.PvE.Content;

/// <summary>
///     Built-in fight timelines of when the boss leaves (goes untargetable for a
///     phase change, an intermission or a jump), so DoTs are not spent right before
///     it, without BossModReborn. Each point is "the boss leaves N seconds after
///     this castbar ends", the Nth time that cast comes in the pull; several
///     castbars lead up to the same point so it is known 10-25 s ahead. Delays are
///     BossMod's FRU module (FRUStates), checked against cactbot's FRU timeline.
/// </summary>
internal static class FightDowntime
{
    private sealed record Anchor(uint[] Ids, int Occurrence, float LeavesAfterEnd, string Label)
    {
        public readonly string Key = string.Join(",", Ids);
    }

    private const uint FRU = 1238;

    private static readonly Dictionary<uint, Anchor[]> Fights = new()
    {
        [FRU] =
        [
            // P1: Utopian Sky, the boss jumps away for the Fatebreaker's Images
            new([40144, 40148], 1, 21.3f, "P1 Cyclonic Break -> Utopian Sky"),
            new([40168], 1, 10.7f, "P1 Powder Mark Trail 1 -> Utopian Sky"),
            new([40154, 40155], 1, 0f, "P1 Utopian Sky"),

            // P2: Diamond Dust, Shiva leaves after the raidwide
            new([40191], 1, 23.9f, "P2 Quadruple Slap 1 -> Diamond Dust"),
            new([40192], 1, 19.7f, "P2 Quadruple Slap 2 -> Diamond Dust"),
            new([40180], 1, 10.2f, "P2 Mirror Image -> Diamond Dust"),
            new([40197], 1, 3.1f, "P2 Diamond Dust"),

            // P2: Light Rampant
            new([40220, 40221], 1, 12.6f, "P2 Banish III 1 -> Light Rampant"),
            new([40212], 1, 3.1f, "P2 Light Rampant"),

            // P2: Absolute Zero, the intermission
            new([40188, 40189], 1, 19.3f, "P2 The House of Light -> Absolute Zero"),
            new([40224], 1, 0f, "P2 Absolute Zero"),

            // P3: Memory's End, the end of P3
            new([40282], 2, 17.2f, "P3 Shockwave Pulsar 2 -> Memory's End"),
            new([40300], 1, 3.5f, "P3 Memory's End"),

            // P4: Crystallize Time, both bosses leave
            new([40249, 40304], 1, 18.6f, "P4 Morn Afah 1 -> Crystallize Time"),
            new([40298, 40240], 1, 3.1f, "P4 Crystallize Time"), // the Oracle's and the Usurper's castbars
        ],
    };

    /// <summary>Every anchor id, per fight.</summary>
    private static readonly Dictionary<uint, HashSet<uint>> IdsByFight =
        Fights.ToDictionary(f => f.Key, f => f.Value.SelectMany(a => a.Ids).ToHashSet());

    /// <summary>How many times each anchor cast resolved this pull, by cast group.</summary>
    private static readonly Dictionary<string, int> Counts = [];

    /// <summary>When each cast group last resolved (several targets / casters of one cast count once).</summary>
    private static readonly Dictionary<string, long> LastResolved = [];

    /// <summary>When the boss leaves, from the anchors that resolved this pull.</summary>
    private static readonly List<long> LeaveTicks = [];

    private static float _castbarEta = float.PositiveInfinity;

    private static Anchor[]? Current() =>
        Fights.TryGetValue(Svc.ClientState.TerritoryType, out var anchors) ? anchors : null;

    /// <summary>Called from the action-effect hook for every resolved action.</summary>
    internal static void OnActionEffect(uint actionId, bool fromPlayer)
    {
        if (fromPlayer || Current() is not { } anchors ||
            !IdsByFight[Svc.ClientState.TerritoryType].Contains(actionId))
            return;

        var now = Environment.TickCount64;
        foreach (var key in anchors.Where(a => a.Ids.Contains(actionId)).Select(a => a.Key).Distinct())
        {
            if (LastResolved.TryGetValue(key, out var last) && now - last < 2000)
                continue;
            LastResolved[key] = now;
            var count = Counts[key] = Counts.GetValueOrDefault(key) + 1;
            foreach (var anchor in anchors)
                if (anchor.Key == key && anchor.Occurrence == count)
                    LeaveTicks.Add(now + (long)(anchor.LeavesAfterEnd * 1000));
        }
    }

    /// <summary>A new pull, or the end of one: counts restart.</summary>
    internal static void Reset()
    {
        Counts.Clear();
        LastResolved.Clear();
        LeaveTicks.Clear();
        _castbarEta = float.PositiveInfinity;
    }

    /// <summary>
    ///     Seconds until the boss leaves, or ∞ when no leave is known to be coming
    ///     (not a fight with a built-in timeline, or none of its castbars seen yet).
    /// </summary>
    internal static float SecondsUntilBossLeaves()
    {
        if (Current() is not { } anchors)
            return float.PositiveInfinity;

        var now = Environment.TickCount64;
        var best = float.PositiveInfinity;
        LeaveTicks.RemoveAll(t => t < now - 1000);
        foreach (var tick in LeaveTicks)
            best = MathF.Min(best, (tick - now) / 1000f);

        // Castbars up right now (the next occurrence of their cast), read at most every 250 ms
        if (EzThrottler.Throttle("FightDowntime.Castbars", 250))
        {
            _castbarEta = float.PositiveInfinity;
            var ids = IdsByFight[Svc.ClientState.TerritoryType];
            foreach (var obj in Svc.Objects)
            {
                if (obj is not IBattleChara { IsCasting: true } caster || !ids.Contains(caster.CastActionId) ||
                    !caster.IsHostile())
                    continue;
                var remaining = MathF.Max(0f, caster.TotalCastTime - caster.CurrentCastTime);
                foreach (var anchor in anchors)
                    if (anchor.Ids.Contains(caster.CastActionId) &&
                        anchor.Occurrence == Counts.GetValueOrDefault(anchor.Key) + 1)
                        _castbarEta = MathF.Min(_castbarEta, remaining + anchor.LeavesAfterEnd);
            }
        }

        return MathF.Min(best, _castbarEta);
    }
}
