using Microsoft.Extensions.Configuration;

namespace DeskDashboard.KvmAgent;

/// <summary>The <c>Agent</c> section of the agent's appsettings.json (plan/05-kvm-agent.md § Configuration).</summary>
public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    public string MachineId { get; set; } = "";
    public string DisplayName { get; set; } = "";

    /// <summary>"http://192.168.1.132": the Pi, by IP (mDNS from Windows is unreliable).</summary>
    public string DashboardUrl { get; set; } = "";

    public string Token { get; set; } = "";
    public int HeartbeatSeconds { get; set; } = 15;
    public int PollSeconds { get; set; } = 5;
    public int DebounceMilliseconds { get; set; } = 1000;
    public string ToggleHotkey { get; set; } = "Ctrl+Alt+Win+K";
    public bool ShowTrayIcon { get; set; } = true;
    public List<DeviceMatcher> Devices { get; set; } = [];

    /// <summary>Problems that stop the agent from reporting, or none.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(MachineId)) problems.Add("Agent:MachineId is missing.");
        if (!Uri.TryCreate(DashboardUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            problems.Add("Agent:DashboardUrl must be an http:// address, such as http://192.168.1.132.");
        if (string.IsNullOrWhiteSpace(Token)) problems.Add("Agent:Token is missing. Download the config from the admin site's KVM page.");
        if (Devices.Count == 0) problems.Add("Agent:Devices is empty. Run 'KvmAgent discover' to find the KVM's devices.");
        if (HeartbeatSeconds is < 5 or > 300) problems.Add("Agent:HeartbeatSeconds must be 5–300.");
        if (PollSeconds is < 1 or > 300) problems.Add("Agent:PollSeconds must be 1–300.");
        if (DebounceMilliseconds is < 0 or > 10000) problems.Add("Agent:DebounceMilliseconds must be 0–10000.");
        return problems;
    }

    /// <summary>
    /// Where the config is read from, first match wins: <c>--config</c>, then %LOCALAPPDATA% (what install-agent.ps1
    /// writes, no admin needed), then %ProgramData%, then next to the exe.
    /// </summary>
    public static IEnumerable<string> CandidatePaths(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath)) { yield return Path.GetFullPath(explicitPath); yield break; }
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskDashboard", "KvmAgent", "appsettings.json");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DeskDashboard", "KvmAgent", "appsettings.json");
        yield return Path.Combine(AppContext.BaseDirectory, "appsettings.json");
    }

    /// <summary>Loads the first config found, or returns null with the paths tried.</summary>
    public static (AgentOptions? Options, string? Path, IReadOnlyList<string> Tried) Load(string? explicitPath)
    {
        var tried = new List<string>();
        foreach (var path in CandidatePaths(explicitPath))
        {
            tried.Add(path);
            if (!File.Exists(path)) continue;
            var config = new ConfigurationBuilder().AddJsonFile(path, optional: false, reloadOnChange: false).Build();
            var options = new AgentOptions();
            config.GetSection(SectionName).Bind(options);
            return (options, path, tried);
        }
        return (null, null, tried);
    }
}

/// <summary>A USB device that means "the KVM is on this PC" (Phase 0.8: the KVM hub, the receiver, the keyboard).</summary>
public sealed class DeviceMatcher
{
    /// <summary>Hub (counts as keyboard and mouse), Keyboard, Mouse or Receiver (counts as mouse).</summary>
    public string Role { get; set; } = "";

    public string Vid { get; set; } = "";
    public string Pid { get; set; } = "";

    public bool Matches(string vid, string pid) =>
        string.Equals(Vid, vid, StringComparison.OrdinalIgnoreCase) && string.Equals(Pid, pid, StringComparison.OrdinalIgnoreCase);

    public bool CountsAsKeyboard => Role.Equals("Hub", StringComparison.OrdinalIgnoreCase) || Role.Equals("Keyboard", StringComparison.OrdinalIgnoreCase);

    public bool CountsAsMouse => Role.Equals("Hub", StringComparison.OrdinalIgnoreCase) || Role.Equals("Mouse", StringComparison.OrdinalIgnoreCase)
                                 || Role.Equals("Receiver", StringComparison.OrdinalIgnoreCase);
}
