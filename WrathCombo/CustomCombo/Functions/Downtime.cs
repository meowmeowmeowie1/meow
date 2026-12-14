using WrathCombo.Services.IPC_Subscriber;

namespace WrathCombo.CustomComboNS.Functions;

internal abstract partial class CustomComboFunctions
{
    /// <summary>
    ///     Whether the boss leaves (goes untargetable for a phase change or a jump)
    ///     within <paramref name="seconds" />, from BossModReborn's fight timeline.
    ///     False when BossModReborn is not loaded or has no module for the fight.
    /// </summary>
    /// <remarks>
    ///     Used to hold DoTs: one applied or refreshed now would tick for less than
    ///     the GCD it costs before the boss is gone.
    /// </remarks>
    public static bool BossLeavingWithin(float seconds) =>
        InCombat() && BossModTimelineIPC.DowntimeEta() <= seconds;
}
