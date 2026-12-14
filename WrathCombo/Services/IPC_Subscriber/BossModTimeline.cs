#region

using ECommons;
using ECommons.EzIpcManager;
using ECommons.DalamudServices;
using ECommons.Throttlers;
using System;
using System.Linq;

#endregion

namespace WrathCombo.Services.IPC_Subscriber;

/// <summary>
///     Read-only subscriber for BossModReborn's fight-timeline IPC
///     (<c>BossMod.Timeline.*</c> / <c>BossMod.Hints.*</c>), used by
///     <see cref="Combos.PvE.Content.AutoMitigation" /> to queue mitigation
///     ahead of raidwides and tankbusters that have no castbar.<br />
///     Upstream BossMod (vbm) does not expose these endpoints, so this is only
///     active while the <c>BossModReborn</c> plugin is loaded.
/// </summary>
internal static class BossModTimelineIPC
{
    private const string PluginName = "BossModReborn";
    private const string Prefix = "BossMod";

    private static EzIPCDisposalToken[]? _disposalTokens;
    private static bool _available;
    private static bool _disposed;

    /// <summary>Last IPC failure (type name), for the Debug tab; null when calls work.</summary>
    internal static string? LastError { get; private set; }

    /// <summary>Whether BossModReborn is loaded (checked every 2s).</summary>
    internal static bool IsAvailable
    {
        get
        {
            if (_disposed)
                return false;

            if (EzThrottler.Throttle("BossModTimelineIPC.Available", 2000))
            {
                // Cheap installed-plugins check (no reflection on the hot path).
                _available = Svc.PluginInterface.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == PluginName);
                if (_available)
                    // No safe wrapper: failures are caught (and remembered) by the callers below
                    _disposalTokens ??= EzIPC.Init(typeof(BossModTimelineIPC), Prefix);
            }

            return _available && _disposalTokens is not null;
        }
    }

#pragma warning disable CS0649, CS8618 // Assigned by EzIPC.Init via reflection
    [EzIPC("Timeline.NextRaidwideIn")] private static Func<float> _nextRaidwideIn;
    [EzIPC("Timeline.NextTankbusterIn")] private static Func<float> _nextTankbusterIn;
    [EzIPC("Hints.NextRaidwideDamageIn")] private static Func<float> _nextRaidwideDamageIn;
    [EzIPC("Hints.NextTankbusterDamageIn")] private static Func<float> _nextTankbusterDamageIn;
    [EzIPC("Hints.NextDamageIn")] private static Func<float> _nextDamageIn;
    [EzIPC("Hints.NextDamageType")] private static Func<int> _nextDamageType;
    [EzIPC("HasActiveModule")] private static Func<bool> _hasActiveModule;
    [EzIPC("Timeline.NextDowntimeIn")] private static Func<float> _nextDowntimeIn;
#pragma warning restore CS8618, CS0649

    private const int DamageTypeTankbuster = 1;
    private const int DamageTypeRaidwide = 2;

    /// <summary>Seconds until the event, or ∞ for "none" (non-finite / ≤ 0).</summary>
    private static float Seconds(Func<float>? ipc)
    {
        try
        {
            var value = ipc?.Invoke() ?? 0f;
            LastError = null;
            return float.IsFinite(value) && value > 0f ? value : float.PositiveInfinity;
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name;
            return float.PositiveInfinity;
        }
    }

    private static int DamageType()
    {
        try
        {
            return _nextDamageType?.Invoke() ?? 0;
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name;
            return 0;
        }
    }

    internal static bool ModuleActive()
    {
        try
        {
            return IsAvailable && (_hasActiveModule?.Invoke() ?? false);
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name;
            return false;
        }
    }

    /// <summary>Seconds until the next raidwide on the timeline (∞ if none).</summary>
    internal static float RaidwideEta()
    {
        if (!IsAvailable)
            return float.PositiveInfinity;

        var eta = MathF.Min(Seconds(_nextRaidwideIn), Seconds(_nextRaidwideDamageIn));
        if (DamageType() == DamageTypeRaidwide)
            eta = MathF.Min(eta, Seconds(_nextDamageIn));
        return eta;
    }

    /// <summary>Seconds until the next tankbuster on the timeline (∞ if none).</summary>
    internal static float TankbusterEta()
    {
        if (!IsAvailable)
            return float.PositiveInfinity;

        var eta = MathF.Min(Seconds(_nextTankbusterIn), Seconds(_nextTankbusterDamageIn));
        if (DamageType() == DamageTypeTankbuster)
            eta = MathF.Min(eta, Seconds(_nextDamageIn));
        return eta;
    }

    private static float _downtimeEta = float.PositiveInfinity;

    /// <summary>
    ///     Seconds until the boss next leaves (a phase transition or jump on the
    ///     fight timeline: BossModReborn's DowntimeStart), or ∞ when none is known.
    ///     Refreshed at most every 250 ms.
    /// </summary>
    internal static float DowntimeEta()
    {
        if (!EzThrottler.Throttle("BossModTimelineIPC.Downtime", 250))
            return _downtimeEta;
        _downtimeEta = IsAvailable ? Seconds(_nextDowntimeIn) : float.PositiveInfinity;
        return _downtimeEta;
    }

    internal static void Dispose()
    {
        _disposed = true;
        if (_disposalTokens is null)
            return;

        foreach (var token in _disposalTokens)
        {
            try
            {
                token.Dispose();
            }
            catch (Exception ex)
            {
                ex.Log();
            }
        }

        _disposalTokens = null;
    }
}
