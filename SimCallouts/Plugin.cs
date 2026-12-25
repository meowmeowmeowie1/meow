using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace SimCallouts;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/simcallouts";

    [PluginService] private static IDalamudPluginInterface PluginInterface { get; set; } = null!;
    [PluginService] private static ICommandManager Commands { get; set; } = null!;
    [PluginService] private static IFramework Framework { get; set; } = null!;
    [PluginService] private static IObjectTable Objects { get; set; } = null!;
    [PluginService] private static IDataManager Data { get; set; } = null!;
    [PluginService] private static ICondition Condition { get; set; } = null!;
    [PluginService] private static IGameInteropProvider Interop { get; set; } = null!;
    [PluginService] private static IPluginLog Log { get; set; } = null!;

    private readonly SimDetector detector = new();
    private readonly LineOutlet outlet = new();
    private readonly GameWatcher watcher;
    private bool open;

    public Plugin()
    {
        watcher = new GameWatcher(detector, outlet, Framework, Objects, Data, Condition, Interop, Log);
        Commands.AddHandler(Command, new CommandInfo((_, _) => open = !open) { HelpMessage = "Show whether cactbot is getting the simulated fight." });
        PluginInterface.UiBuilder.Draw += Draw;
        PluginInterface.UiBuilder.OpenMainUi += Open;
        PluginInterface.UiBuilder.OpenConfigUi += Open;
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= Draw;
        PluginInterface.UiBuilder.OpenMainUi -= Open;
        PluginInterface.UiBuilder.OpenConfigUi -= Open;
        Commands.RemoveHandler(Command);
        watcher.Dispose();
        outlet.Dispose();
    }

    private void Open() => open = true;

    private void Draw()
    {
        if (!open) return;
        if (ImGui.Begin("SimCallouts", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted(watcher.Simulating ? $"Simulation: running ({detector.Simulator})" : "Simulation: not running");
            ImGui.TextUnformatted(outlet.IinactConnected ? "IINACT: connected" : "IINACT: not found (fine if you use ACT)");
            if (outlet.IinactError.Length > 0) ImGui.TextUnformatted($"IINACT problem: {outlet.IinactError}");
            ImGui.TextUnformatted("ACT: its SimCallouts tab shows whether lines arrive");
            ImGui.TextUnformatted($"Lines sent: {outlet.Sent}");
            if (ImGui.Button("Copy recent lines")) ImGui.SetClipboardText(outlet.RecentLines());
        }
        ImGui.End();
    }
}
