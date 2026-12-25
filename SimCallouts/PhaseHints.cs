using System.Collections.Generic;

namespace SimCallouts;

// Cactbot only learns which phase it is in from one early cast, and a simulated mechanic can start
// after it. The first cast such a mechanic does have stands in for the one it skips.
public static class PhaseHints
{
    private static readonly Dictionary<uint, uint> SkippedCast = new()
    {
        [0x9CF4] = 0x9CFF, // FRU: Mirror Image, opening Diamond Dust -> Quadruple Slap
        [0x9D05] = 0x9CFF, // FRU: Diamond Dust -> Quadruple Slap
        [0x9D4A] = 0x9D49, // FRU: Ultimate Relativity -> Hell's Judgment
        [0x9D2F] = 0x9D36, // FRU: Darklit Dragonsong -> Materialization
    };

    public static uint? For(uint actionId) => SkippedCast.TryGetValue(actionId, out var skipped) ? skipped : null;
}
