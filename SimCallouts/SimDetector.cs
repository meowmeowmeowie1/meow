using System;
using System.Reflection;

namespace SimCallouts;

// Whether a simulation is loaded. AsuMech, AnoMech, SevMech and XIVMechSim share one codebase and all
// keep it in <Name>.Core.Native.Interfaces.Natives.Zone.IsActive. Not found means not simulating, so
// this plugin stays silent in real fights.
public sealed class SimDetector
{
    private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private DateTime lookAgainAt = DateTime.MinValue;
    private PropertyInfo? zone;
    private PropertyInfo? isActive;

    public string? Simulator { get; private set; }

    public bool IsSimulating()
    {
        try
        {
            if (ReadActive()) return true;
            if (DateTime.UtcNow < lookAgainAt) return false;
            lookAgainAt = DateTime.UtcNow.AddSeconds(2);
            Find();
            return ReadActive();
        }
        catch (Exception)
        {
            Forget();
            return false;
        }
    }

    private bool ReadActive() => zone?.GetValue(null) is { } control && isActive?.GetValue(control) is true;

    // An updated simulator leaves its old copy loaded for a while: prefer one that is active.
    private void Find()
    {
        Forget();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetName().Name is not { } name) continue;
            if (assembly.GetType($"{name}.Core.Native.Interfaces.Natives")?.GetProperty("Zone", AnyStatic) is not { } property) continue;
            if (property.PropertyType.GetProperty("IsActive") is not { } active) continue;
            zone = property;
            isActive = active;
            Simulator = name;
            if (ReadActive()) return;
        }
    }

    private void Forget()
    {
        zone = null;
        isActive = null;
        Simulator = null;
    }
}
