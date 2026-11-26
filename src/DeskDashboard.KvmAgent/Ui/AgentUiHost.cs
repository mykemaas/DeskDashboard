using System.Diagnostics;

using DeskDashboard.KvmAgent.Settings;

namespace DeskDashboard.KvmAgent.Ui;

/// <summary>The running agent as the UI sees it: Program sets the delegates; the UI calls them on its thread.</summary>
internal sealed class AgentUiHost(AgentOptions options) : IAgentUiHost
{
    public Func<AgentStatus> Status { get; set; } = () => AgentStatus.From(options.MachineId, options.DisplayName, null, false, false, null,
        null, null, null, null, options.ToggleHotkey, DateTimeOffset.Now);
    public Func<Task<string>> Switch { get; set; } = () => Task.FromResult("Not ready yet.");
    public Func<Task<string>> SendTest { get; set; } = () => Task.FromResult("Not ready yet.");
    public Func<string> ReleaseKeys { get; set; } = () => "";
    public Func<int, Task> SetVolume { get; set; } = _ => Task.CompletedTask;
    public Action<string> OpenEditor { get; set; } = _ => { };
    public string ConfigFolder { get; set; } = "";
    public IAgentSettings? Settings { get; set; }
    public Launchers.LauncherStore? Launchers { get; set; }
    public Launchers.ShellLauncher? Shell { get; set; }
    public Panels.PanelStore? Panels { get; set; }
    public Panels.PanelService? PanelService { get; set; }
    public Integrations.IntegrationSettingsStore? Integrations { get; set; }
    public Integrations.SlackCollector? Slack { get; set; }
    public Integrations.ClaudeUsageCollector? Claude { get; set; }
    public bool ShowTrayIcon => options.ShowTrayIcon;

    public event EventHandler? OpenRequested;

    private static string PageRequestPath => Path.Combine(Installer.ConfigDir, "open-page.txt");

    /// <summary>A second launch with <c>--open page</c> leaves the page here for the running agent.</summary>
    public static void RequestPage(string page)
    {
        try { File.WriteAllText(PageRequestPath, page); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public string? TakeOpenPage()
    {
        try
        {
            if (!File.Exists(PageRequestPath)) return null;
            var page = File.ReadAllText(PageRequestPath).Trim();
            File.Delete(PageRequestPath);
            return page.Length > 0 ? page : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Another launch of the agent asked for the window (any thread).</summary>
    public void RequestOpen() => OpenRequested?.Invoke(this, EventArgs.Empty);

    /// <summary><c>run --open</c>: open the window at start. <c>run --snapshot file.png</c>: also render it to a PNG after 3 s (development).</summary>
    public bool OpenOnStart { get; set; }
    public string OpenPage { get; set; } = "overview";
    public string? SnapshotPath { get; set; }

    public event EventHandler? Changed;

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>This PC's colour on the panel: port 1 (Home) blue, port 2 (Work) amber, as the panel's KVM buttons.</summary>
    public string Accent => Status().ThisPc.Id.Equals("work", StringComparison.OrdinalIgnoreCase) ? "#FFB74D" : "#4FC3F7";

    AgentStatus IAgentUiHost.Status() => Status();
    Task<string> IAgentUiHost.SwitchAsync() => Switch();
    Task<string> IAgentUiHost.SendTestReportAsync() => SendTest();
    string IAgentUiHost.ReleaseStuckKeys() => ReleaseKeys();
    Task IAgentUiHost.SetVolumeAsync(int volume) => SetVolume(volume);
    void IAgentUiHost.OpenEditor(string page) => OpenEditor(page);

    public void OpenLog() => Open(FileLoggerProvider.DefaultDirectory);

    public void OpenConfigFolder() => Open(ConfigFolder);

    public Stream TrayIcon(TrayLook look)
    {
        using var icon = LegacyTrayIcon.Draw(look switch
        {
            TrayLook.Selected or TrayLook.Switching => TrayState.Selected,
            TrayLook.Other => TrayState.NotSelected,
            TrayLook.Unknown => TrayState.Unknown,
            _ => TrayState.PiUnreachable,
        });
        var stream = new MemoryStream();
        icon.Save(stream);
        stream.Position = 0;
        return stream;
    }

    public void Exit() => AgentApp.Shutdown();

    public Action<Exception> UiError { get; set; } = _ => { };

    public Updates.UpdateService? Update { get; set; }
    public event EventHandler<Notice>? Noticed;
    public Action<Notice> LogNotice { get; set; } = _ => { };
    private readonly NotificationGate _gate = new();

    public void Notify(Notice notice)
    {
        if (!_gate.Allow(notice)) return;
        LogNotice(notice);
        Noticed?.Invoke(this, notice);
    }

    void IAgentUiHost.ReportUiError(Exception ex) => UiError(ex);

    private static void Open(string folder)
    {
        if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}
