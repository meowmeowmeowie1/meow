using System;
using WrathCombo.Combos.PvE.Content;
using WrathCombo.Services.IPC_Subscriber;

namespace WrathCombo.CustomComboNS.Functions;

internal abstract partial class CustomComboFunctions
{
    /// <summary>
    ///     Seconds until the boss leaves (goes untargetable for a phase change, an
    ///     intermission or a jump), or ∞ when not known. From the plugin's built-in
    ///     fight timelines (<see cref="FightDowntime" />: FRU), and from
    ///     BossModReborn's fight timeline when that plugin is loaded.
    /// </summary>
    public static float SecondsUntilBossLeaves() =>
        MathF.Min(FightDowntime.SecondsUntilBossLeaves(), BossModTimelineIPC.DowntimeEta());

    /// <summary>
    ///     Whether the boss leaves within <paramref name="seconds" />
    ///     (see <see cref="SecondsUntilBossLeaves" />).
    /// </summary>
    /// <remarks>
    ///     Used to hold DoTs: one applied or refreshed now would tick for less than
    ///     the GCD it costs before the boss is gone.
    /// </remarks>
    public static bool BossLeavingWithin(float seconds) =>
        InCombat() && SecondsUntilBossLeaves() <= seconds;
}
