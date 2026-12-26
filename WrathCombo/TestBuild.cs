#if MYTWEAK_TEST
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using ECommons.DalamudServices;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WrathCombo;

/// <summary>
///     The side-by-side test build, "MyTweak Test" (built with
///     <c>-p:MyTweakTest=true</c>). It is its own Dalamud plugin, so it installs next to
///     MyTweak with its own settings file. Only one of the two should run: while MyTweak
///     is running, the test build pauses itself (see <see cref="Paused" />) rather than
///     failing to load, so it can never stop MyTweak from loading either.
/// </summary>
internal static partial class TestBuild
{
    private const string MainInternalName = "MyTweak";
    private const string TestInternalName = "MyTweakTest";

    private static IDalamudPluginInterface? _pluginInterface;
    private static Action? _claim, _release;
    private static bool _claimed;
    private static long _nextCheck;

    /// <summary>
    ///     True while MyTweak is running. The test build then acts as if its master
    ///     kill-switch were on (never saved), its action hooks pass straight through and
    ///     its own per-frame work, alerts and status-bar entries stop, leaving the game to
    ///     MyTweak. (Chat commands and IPC names are the test build's own, so never shared.)
    /// </summary>
    public static bool Paused { get; private set; }

    /// <summary> Starts watching for MyTweak; pauses at once if it is already running. </summary>
    public static void Start(IDalamudPluginInterface pluginInterface)
    {
        _pluginInterface = pluginInterface;
        pluginInterface.ActivePluginsChanged += OnActivePluginsChanged;
        Update();
    }

    /// <summary>
    ///     What only one plugin should hold: the Stream Deck port. Claimed once logged in
    ///     (by then a MyTweak enabled at game start has finished loading, so it wins)
    ///     and only while not paused; given back on pause.
    /// </summary>
    public static void SetClaims(Action claim, Action release)
    {
        _claim = claim;
        _release = release;
        Svc.Framework.Update -= OnFrameworkUpdate;
        Svc.Framework.Update += OnFrameworkUpdate;
    }

    public static void Stop()
    {
        if (_pluginInterface is not null)
            _pluginInterface.ActivePluginsChanged -= OnActivePluginsChanged;
        _pluginInterface = null;
        Svc.Framework.Update -= OnFrameworkUpdate;
    }

    private static void OnFrameworkUpdate(Dalamud.Plugin.Services.IFramework framework)
    {
        var now = Environment.TickCount64;
        if (now < _nextCheck)
            return;
        _nextCheck = now + 1000;

        var want = !Paused && (_claimed || Svc.ClientState.IsLoggedIn);
        if (want == _claimed)
            return;

        try
        {
            if (want)
                _claim?.Invoke();
            else
                _release?.Invoke();
            _claimed = want;
        }
        catch (Exception e)
        {
            Svc.Log.Warning(e, "[MyTweak Test] Could not claim or release the Stream Deck port.");
        }
    }

    // Also covers both starting together at login: MyTweak counts as running only once
    // it has finished loading, and this fires then.
    private static void OnActivePluginsChanged(IActivePluginsChangedEventArgs args) => Update();

    private static void Update()
    {
        var mainRunning = _pluginInterface?.InstalledPlugins
            .Any(p => p.IsLoaded && p.InternalName == MainInternalName) ?? false;
        if (mainRunning == Paused)
            return;

        Paused = mainRunning;
        var (title, text, type) = Paused
            ? ("MyTweak Test paused",
               "MyTweak is running, so MyTweak Test is doing nothing. Disable MyTweak to test, or disable MyTweak Test to go back.",
               NotificationType.Warning)
            : ("MyTweak Test active", "MyTweak is off, so MyTweak Test is running.", NotificationType.Info);
        Svc.Log.Information($"[MyTweak Test] {title}");
        Svc.NotificationManager.AddNotification(new Notification
        {
            Title = title,
            Content = text,
            Type = type,
            InitialDuration = TimeSpan.FromSeconds(15),
        });
    }

    /// <summary>
    ///     First start only: begin from a copy of MyTweak's settings. MyTweak's own files
    ///     are only read; everything changed in the test build stays in its own copy.
    /// </summary>
    public static void SeedSettingsFromMainPlugin(IDalamudPluginInterface pluginInterface)
    {
        try
        {
            var testFile = pluginInterface.ConfigFile;
            if (testFile.Exists || testFile.DirectoryName is not { } configRoot)
                return;

            var mainFile = Path.Combine(configRoot, MainInternalName + ".json");
            if (!File.Exists(mainFile))
                return;

            File.WriteAllText(testFile.FullName, RenameAssembly(File.ReadAllText(mainFile)));

            var mainDir = Path.Combine(configRoot, MainInternalName);
            if (Directory.Exists(mainDir))
                foreach (var source in Directory.EnumerateFiles(mainDir, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(pluginInterface.ConfigDirectory.FullName,
                        Path.GetRelativePath(mainDir, source));
                    if (File.Exists(target))
                        continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (source.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        File.WriteAllText(target, RenameAssembly(File.ReadAllText(source)));
                    else
                        File.Copy(source, target);
                }

            Svc.Log.Information("[MyTweak Test] Started from a copy of MyTweak's settings.");
        }
        catch (Exception e)
        {
            Svc.Log.Warning(e, "[MyTweak Test] Could not copy MyTweak's settings; starting with defaults.");
        }
    }

    /// <summary>
    ///     Saved settings name their types with the assembly ("WrathCombo.Configuration,
    ///     MyTweak"); point those at this build's assembly so they load here.
    /// </summary>
    private static string RenameAssembly(string json) => AssemblyRef().Replace(json, TestInternalName);

    [GeneratedRegex(@"(?<=, )MyTweak(?=[\]"",])")]
    private static partial Regex AssemblyRef();
}
#endif
