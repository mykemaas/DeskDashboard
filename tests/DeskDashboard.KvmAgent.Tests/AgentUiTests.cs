using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Launchers;
using DeskDashboard.KvmAgent.Panels;
using DeskDashboard.KvmAgent.Ui;
using Control = Avalonia.Controls.Control;
using Window = Avalonia.Controls.Window;
using ScrollViewer = Avalonia.Controls.ScrollViewer;

[assembly: AvaloniaTestApplication(typeof(DeskDashboard.KvmAgent.Tests.AgentTestApp))]

namespace DeskDashboard.KvmAgent.Tests;

/// <summary>The agent's theme without its tray, headless.</summary>
public sealed class AgentTestApp : Avalonia.Application
{
    public override void Initialize() => AgentApp.ApplyTheme(this, "#4FC3F7");

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<AgentTestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

/// <summary>
/// The pages, opened in a window and driven through the things a click does (Phase 8.5: switching panels crashed the
/// agent because a rebuilt tab reused a control that still had a parent). These catch that kind of bug.
/// </summary>
public sealed class AgentUiTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kvmagent-ui-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static Window Show(Control page)
    {
        var window = new Window { Width = 1320, Height = 860, Content = new ScrollViewer { Content = page } };
        window.Show();
        Pump();
        return window;
    }

    private static void Pump()
    {
        for (var i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
    }

    private sealed class NoWindows : IWindowSystem, IMicUsage, IInputSender, ILauncherRunner, IUrlOpener, DeskDashboard.KvmAgent.Integrations.ISlackToastSource, DeskDashboard.KvmAgent.Integrations.IClaudeAuthProbe
    {
        public IReadOnlyList<DeskDashboard.KvmAgent.Integrations.RawToast> ReadAfter(long afterOrder, int limit) => [];
        public long LatestOrder() => 0;
        public Task<string?> AuthMethodAsync(CancellationToken ct) => Task.FromResult<string?>("claude.ai");
        public (IReadOnlyList<WindowInfo> Windows, WindowInfo? Foreground) Scan() => ([], null);
        public nint Foreground() => 0;
        public bool IsMinimized(nint window) => false;
        public bool Focus(nint window) => false;
        public void Minimize(nint window) { }
        public MicUsers Read() => MicUsers.None;
        public void SendChord(KeyChord chord, bool scanCodes) { }
        public Task TypeAsync(string text, int charDelayMs, bool scanCodes, CancellationToken ct) => Task.CompletedTask;
        public Task<CommandResult> LaunchAsync(string launcherId, CancellationToken ct) => Task.FromResult(CommandResult.Done);
        public CommandResult Open(string url) => CommandResult.Done;
    }

    private (PanelsPage Page, PanelStore Store) Panels()
    {
        var store = new PanelStore(_dir, watch: false);
        store.Save([.. PanelTemplates.All]); // every shipped template: tabs, steps, styles
        var fake = new NoWindows();
        var service = new PanelService(store, fake, fake, new ActionRunner(fake, fake, fake, null), (_, _) => Task.CompletedTask);
        var host = new AgentUiHost(new AgentOptions { MachineId = "home", DisplayName = "Home", ToggleHotkey = "Ctrl+Alt+Win+K" });
        return (new PanelsPage(host, store, service, new LauncherStore(_dir, watch: false)), store);
    }

    [AvaloniaFact]
    public void Every_panel_every_tab_and_every_button_opens()
    {
        var (page, store) = Panels();
        using var _ = store;
        var window = Show(page);
        foreach (var p in page.Draft.Items.ToList())
        {
            page.SelectProfile(p.Id);
            Pump();
            foreach (var (_, b) in PanelDraft.Buttons(p)) { page.SelectButton(b.Id); Pump(); }
            foreach (var tab in new[] { "when", "details", "buttons" }) { page.ShowTab(tab); Pump(); }
        }
        page.SelectProfile(page.Draft.Items[0].Id); // back to the first: rebuilt again
        Pump();
        window.Close();
    }

    [AvaloniaFact]
    public void Edits_undo_and_revert_rebuild_the_page()
    {
        var (page, store) = Panels();
        using var _ = store;
        var window = Show(page);
        var p = page.Draft.Items[0];
        var added = page.Draft.AddButton(p.Id);
        page.SelectButton(added.Id);
        Pump();
        page.Draft.UpdateButton(p.Id, added.Id, (g, b) => ("New tab", b));
        Pump();
        page.Draft.Undo();
        Pump();
        page.Draft.ClearTabs(p.Id);
        Pump();
        page.Revert();
        Pump();
        Assert.False(page.Dirty);
        window.Close();
    }

    [AvaloniaFact]
    public void Integrations_opens_and_rebuilds_as_settings_change()
    {
        using var store = new DeskDashboard.KvmAgent.Integrations.IntegrationSettingsStore(_dir, watch: false);
        var fake = new NoWindows();
        using var slack = new DeskDashboard.KvmAgent.Integrations.SlackCollector(store, fake, fake, (_, _) => Task.CompletedTask);
        using var claude = new DeskDashboard.KvmAgent.Integrations.ClaudeUsageCollector(store, fake, (_, _) => Task.CompletedTask);
        var host = new AgentUiHost(new AgentOptions { MachineId = "home" });
        var window = Show(new IntegrationsPage(host, store, slack, claude));
        store.Update(s => s with { Slack = s.Slack with { Enabled = false } });
        Pump();
        store.Update(s => s with { Claude = s.Claude with { Mode = DeskDashboard.Contracts.ClaudeMode.ApiSpend, MonthlyBudgetUsd = 50 } });
        Pump();
        window.Close();
    }

    [AvaloniaFact]
    public void About_opens_with_the_log_and_the_update_state()
    {
        var host = new AgentUiHost(new AgentOptions { MachineId = "home", DashboardUrl = "http://pi.test", Token = "t" });
        host.Update = new DeskDashboard.KvmAgent.Updates.UpdateService(new AgentOptions { DashboardUrl = "http://pi.test", Token = "t" }, installedCopy: false);
        var window = Show(new AboutPage(host));
        Pump();
        window.Close();
    }

    [AvaloniaFact]
    public void The_setup_wizard_opens_with_a_package_and_without_one()
    {
        var config = Path.Combine(_dir, "appsettings.json");
        File.WriteAllText(config, """{ "Agent": { "MachineId": "work", "DisplayName": "Work", "DashboardUrl": "http://127.0.0.1:9", "Token": "t0k" } }""");
        var welcome = new SetupWindow(config);
        welcome.Show();
        Pump();
        Assert.False(welcome.Installed);
        welcome.Close();

        var none = new SetupWindow(null); // started without settings: how to get them
        none.Show();
        Pump();
        none.Close();

        var partial = Path.Combine(_dir, "partial.json");
        File.WriteAllText(partial, """{ "Agent": { "MachineId": "work" } }""");
        var noToken = new SetupWindow(partial);
        noToken.Show();
        Pump();
        noToken.Close();
    }

    [AvaloniaFact]
    public void Launchers_survive_emptying_and_refilling()
    {
        using var store = new LauncherStore(_dir, watch: false);
        store.Save([new Launcher { Id = "notepad", Name = "Notepad", Target = @"C:\Windows\notepad.exe" }, new Launcher { Id = "web", Name = "Web", Target = "https://example.com", OnPanel = false }]);
        var fake = new NoWindows();
        var page = new LaunchersPage(store, new ShellLauncher(store, new WindowsShellOps()));
        var window = Show(page);
        page.Select("web");
        Pump();
        page.Draft.Remove("notepad");
        page.Draft.Remove("web");
        Pump(); // the empty state
        page.Draft.Add("Calc", @"C:\Windows\System32\calc.exe");
        Pump(); // the list again
        page.Draft.Undo();
        page.Draft.Undo();
        Pump();
        page.Revert();
        Pump();
        Assert.Equal(2, page.Draft.Items.Count);
        window.Close();
    }
}
