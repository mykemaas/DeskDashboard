using System.Text.Json;
using DeskDashboard.KvmAgent.Launchers;

namespace DeskDashboard.KvmAgent.Panels;

/// <summary>
/// The starter profiles shipped inside the agent (plan/11-context-panels.md § Configuring panels): Zoom, Microsoft
/// Teams, Slack huddle, VS Code and StarCraft II Cheats. The editor imports one and you adjust it.
/// </summary>
public static class PanelTemplates
{
    private const string Prefix = "PanelTemplates.";

    public static IReadOnlyList<PanelProfile> All { get; } = Load();

    private static List<PanelProfile> Load()
    {
        var asm = typeof(PanelTemplates).Assembly;
        var list = new List<PanelProfile>();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).Order())
        {
            using var stream = asm.GetManifestResourceStream(name)!;
            list.Add(JsonSerializer.Deserialize<PanelProfile>(stream, LauncherStore.Json)!);
        }
        // Meetings first, then the rest by name.
        return [.. list.OrderByDescending(p => p.Priority).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
    }
}
