using System.Runtime.InteropServices;
using System.Text.Json;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Audio;
using DeskDashboard.KvmAgent.Editor;
using DeskDashboard.KvmAgent.Integrations;
using DeskDashboard.KvmAgent.Launchers;
using DeskDashboard.KvmAgent.Panels;
using Microsoft.Extensions.Logging;

using DeskDashboard.KvmAgent.Settings;
using DeskDashboard.KvmAgent.Ui;

namespace DeskDashboard.KvmAgent;

/// <summary>
/// <c>KvmAgent.exe</c> runs the agent in the background; <c>list</c>, <c>discover</c>, <c>test</c> and <c>toggle</c>
/// are the CLI (plan/05-kvm-agent.md § CLI modes). Any command takes <c>--config path</c>.
/// </summary>
public static class Program
{
    private const string MutexName = @"Local\DeskDashboard.KvmAgent";
    private const string OpenEventName = @"Local\DeskDashboard.KvmAgent.Open";

    [STAThread]
    public static int Main(string[] args)
    {
        // The command is the first argument unless that's an option ("KvmAgent.exe --config x" runs the agent).
        var command = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) ? args[0].ToLowerInvariant() : "run";
        string? Opt(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var configPath = Opt("--config");

        // Double-clicked in the downloaded package (a config beside it, not the installed copy): offer to install.
        if (command == "run" && args.Length == 0 && !Installer.IsInstalledCopy && Installer.PackageConfig() is not null)
            return InstallInteractive();

        if (command is not ("run" or "setup") && !args.Contains("--ui")) ConsoleOutput.Attach();
        try
        {
            return command switch
            {
                "run" => Run(configPath, open: args.Contains("--open"), snapshot: Opt("--snapshot"), after: int.TryParse(Opt("--after"), out var pid) ? pid : null,
                    openPage: Opt("--open") is { } p && !p.StartsWith("--", StringComparison.Ordinal) ? p : null),
                "list" => List(),
                "discover" => Discover(int.Parse(Opt("--rounds") ?? "1"), int.Parse(Opt("--settle") ?? "4")),
                "test" => Test(configPath).GetAwaiter().GetResult(),
                "toggle" => Toggle(configPath).GetAwaiter().GetResult(),
                "release-keys" => ReleaseKeys(),
                "install" => InstallCli(configPath, start: !args.Contains("--no-start"), keepConfig: args.Contains("--keep-config"),
                    after: int.TryParse(Opt("--after"), out var oldAgent) ? oldAgent : null, updated: Opt("--updated")),
                "uninstall" when args.Contains("--ui") => SetupApp.Run(SetupMode.Uninstall, null),
                "setup" => SetupApp.Run(SetupMode.Install, Opt("--config") ?? Installer.InstalledConfig, snapshot: Opt("--snapshot")), // development
                "uninstall" => UninstallCli(args.Contains("--remove-config")),
                "launchers" => ListLaunchers(configPath, Opt("--icons")),
                "editor" => OpenEditorStandalone(configPath, Positional(args) == "panels"),
                "launch" => LaunchOne(configPath, Positional(args)),
                "volume" => Volume(Positional(args)),
                "panels" => Panels(configPath, args.Contains("--watch")),
                "slack" => SlackCheck(),
                "claude" => ClaudeCheck(configPath),
                _ => Help(),
            };
        }
        catch (Exception ex) when (command != "run")
        {
            Console.Error.WriteLine($"{ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>The value after the command ("launch zoom"), if it isn't an option.</summary>
    private static string? Positional(string[] args) =>
        args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) ? args[1] : null;

    private static int Help()
    {
        Console.WriteLine($"""
            DeskDashboard KVM agent {AgentCore.Version}

              KvmAgent.exe                 run in the background (started at sign-in by its Task Scheduler task)
              KvmAgent.exe list            print the present USB devices: VID:PID, name, device id
              KvmAgent.exe discover        switch the KVM away and back with its own button; prints what moved
                [--rounds N] [--settle s]
              KvmAgent.exe test            detect once, send one report, print the Pi's answer
              KvmAgent.exe toggle          ask the Pi to press the KVM button (then waits for confirmation)
              KvmAgent.exe install         install or update for this user (no admin); double-clicking the exe in
                [--config path] [--no-start]   the downloaded package does the same after asking
              KvmAgent.exe uninstall       remove the sign-in task and the installed exe [--remove-config]
              KvmAgent.exe release-keys    release Ctrl/Alt/Shift/Win if Windows thinks they're stuck down
              KvmAgent.exe volume [n|mute|unmute]   show or set this PC's volume (what the panel controls)
              KvmAgent.exe launchers       list this PC's launchers (launchers.json next to the config)
                [--icons folder]           and save their icons there as PNGs
              KvmAgent.exe launch <id>     run one of them, as the panel would
              KvmAgent.exe editor [panels] open the Launchers & Panels editor (also in the tray menu)
              KvmAgent.exe panels          list this PC's context-panel profiles (panels.json next to the config)
                [--watch]                  and print the active profile, foreground window and microphone users
                                           as they change (Ctrl+C to stop)
              KvmAgent.exe slack           check that Slack's notifications can be read (counts only, no content)
              KvmAgent.exe claude          show Claude Code's sign-in mode and whether the status line is connected

              --config path                use this appsettings.json (default: %LOCALAPPDATA%\DeskDashboard\KvmAgent,
                                           then %ProgramData%\DeskDashboard\KvmAgent, then next to the exe)
            From PowerShell, add "| Out-Host" so the prompt waits for the output.
            """);
        return 1;
    }

    // ---- run -------------------------------------------------------------------------------------------------

    private static int Run(string? configPath, bool open = false, string? snapshot = null, int? after = null, string? openPage = null)
    {
        // A restart (Settings): the old agent is exiting; wait for it so the mutex is free.
        if (after is { } oldPid)
        {
            try { using var old = System.Diagnostics.Process.GetProcessById(oldPid); old.WaitForExit(15_000); }
            catch (ArgumentException) { } // already gone
        }
        using var single = new Mutex(initiallyOwned: true, MutexName, out var first);
        if (!first)
        {
            // Already running for this user (the Start menu entry, or a second double-click): ask it to open its window.
            if (openPage is not null) AgentUiHost.RequestPage(openPage); // "Set up launchers" from the wizard
            if (EventWaitHandle.TryOpenExisting(OpenEventName, out var running)) using (running) running.Set();
            return 0;
        }
        using var openRequests = new EventWaitHandle(false, EventResetMode.AutoReset, OpenEventName);

        var logs = new FileLoggerProvider(FileLoggerProvider.DefaultDirectory, console: false);
        var logger = logs.CreateLogger("KvmAgent");
        var (options, path, tried) = AgentOptions.Load(configPath);
        if (options is null)
        {
            logger.LogError("No config found. Tried: {Paths}", string.Join("; ", tried));
            // Started without settings (copied without its package, or the settings deleted): say how to get them.
            single.ReleaseMutex();
            return SetupApp.Run(SetupMode.Install, null);
        }
        if (options.Validate() is { Count: > 0 } problems)
        {
            logger.LogError("Config {Path} isn't usable: {Problems}", path, string.Join(" ", problems));
            return 2;
        }
        logger.LogInformation("KvmAgent {Version} starting as {Machine}, reporting to {Url} (config {Path})",
            AgentCore.Version, options.MachineId, options.DashboardUrl, path);

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        UseSystemTheme();
        using var http = new PiClient(options);
        var pi = new PiConnection(options, http, logger);
        var core = new AgentCore(options, new WmiPresenceDetector(() => options.Devices), pi, logger: logger);

        // Volume and mute (Phase 4). Core Audio wants an MTA thread, so create it on the thread pool.
        CoreAudio? coreAudio = null;
        try { coreAudio = Task.Run(() => new CoreAudio()).GetAwaiter().GetResult(); }
        catch (Exception ex) { logger.LogWarning("No volume control: {Error}", ex.Message); }
        using var audio = coreAudio is null ? null : new AudioService(coreAudio, a => pi.PushAsync(nameof(IAgentHub.Audio), a), logger: logger);
        // Launchers (Phase 4): the PC's own list next to its config; the Pi only ever sends an id.
        using var launchers = new LauncherStore(Path.GetDirectoryName(path)!, logger);
        var shell = new ShellLauncher(launchers, new WindowsShellOps(), logger);
        var actions = new ActionRunner(shell, new InputSender(), shell, audio);
        var publisher = new LauncherPublisher(launchers, pi.PushAsync, logger: logger);
        launchers.Changed += (_, _) => _ = publisher.PublishAsync(allIcons: false);
        // Context panels (Phase 5): panels.json beside launchers.json; matching stays on this PC.
        using var panels = new PanelStore(Path.GetDirectoryName(path)!, logger);
        using var panelService = new PanelService(panels, new Win32WindowSystem(), new RegistryMicUsage(), actions, pi.PushAsync, logger);
        // Slack and Claude Code (Phase 5B): integrations.json beside the other files; this PC decides what leaves it.
        using var integrations = new IntegrationSettingsStore(Path.GetDirectoryName(path)!, logger);
        var windows = new Win32WindowSystem();
        using var slack = new SlackCollector(integrations, new WpnDatabaseSource(), windows, pi.PushAsync, logger: logger);
        using var claude = new ClaudeUsageCollector(integrations, new ClaudeCliAuthProbe(), pi.PushAsync, logger: logger);
        using var statusPipe = new StatusPipeServer(claude.OnStatusLine, logger);
        using var otlp = new OtlpReceiver(claude.OnApiRequests, logger: logger);
        statusPipe.Start();
        otlp.Start();
        claude.OtlpProblem = otlp.Problem;
        slack.Start();
        claude.Start();
        pi.RegisterCommands(new AgentCommandHandler(audio, actions, panelService, slack));
        // On the UI thread (it has the message loop the hook needs): re-check at once when the foreground window changes.
        using var foregroundHook = new ForegroundHook(panelService.Poke);
        if (!foregroundHook.Installed) logger.LogWarning("No foreground hook; context panels follow the 500 ms scan only");
        panelService.Start();
        using var window = new AgentWindow(core, logger);
        window.Start();

        LauncherEditorForm? editor = null;
        void OpenEditor(string page)
        {
            if (editor is not { IsDisposed: false })
            {
                editor = new LauncherEditorForm(launchers, shell, string.IsNullOrWhiteSpace(options.DisplayName) ? options.MachineId : options.DisplayName, panels, actions, integrations);
                editor.Show();
            }
            editor.WindowState = FormWindowState.Normal;
            editor.SelectPage(page);
            editor.Activate();
        }
        // The new UI (Phase 8.2) reads its state through this host and is told when anything changes.
        var ui = new AgentUiHost(options);
        void RefreshTray() => ui.RaiseChanged();


        void ReleaseStuckKeys(string why)
        {
            var released = KeyboardState.ReleaseStuckModifiers();
            if (released.Count > 0) logger.LogInformation("Released stuck keys ({Why}): {Keys}", why, string.Join(", ", released));
        }

        async Task<string> SwitchAsync()
        {
            try
            {
                // Switch only once the hotkey's keys are up, so this PC sees their key-ups before the keyboard moves away.
                var waited = await KeyboardState.WaitForReleaseAsync(Hotkey.Parse(options.ToggleHotkey)?.Key ?? Keys.None, TimeSpan.FromSeconds(3));
                ReleaseStuckKeys("before switching"); // anything still down after 3 s
                logger.LogInformation("Switch: asking the Pi to switch the KVM (keys released after {Ms:0} ms)", waited.TotalMilliseconds);
                var r = await pi.ToggleAsync(CancellationToken.None);
                logger.LogInformation("Toggle: {Outcome} {Machine}{Message}", r?.Outcome, r?.MachineId, r?.Message is { } m ? $" ({m})" : "");
                return r switch
                {
                    null => "The panel didn't answer.",
                    { Outcome: SwitchOutcome.Confirmed or SwitchOutcome.AlreadySelected } => $"Switched ({r.Outcome}).",
                    _ => r.Message ?? $"The KVM didn't switch ({r.Outcome}).",
                };
            }
            catch (Exception ex)
            {
                logger.LogWarning("Toggle failed: {Error}", ex.Message);
                return "Couldn't reach the Pi to switch the KVM.";
            }
        }
        // The hotkey: a failed switch says so (the tray and window show it too, but nobody is looking at them).
        void Toggle() => _ = Task.Run(async () =>
        {
            var result = await SwitchAsync();
            if (!result.StartsWith("Switched", StringComparison.Ordinal))
                ui.Notify(new Notice(NoticeKind.SwitchFailed, "The KVM didn't switch", result, "open:overview", "Open", StatusTone.Bad));
        });

        ui.Status = () => AgentStatus.From(options.MachineId, options.DisplayName, pi.LastState,
            pi.IsConnected || (core.LastSent is not null && !core.Unsent), pi.IsConnected, pi.LastContact,
            audio?.Current, panelService.Active, slack.Summary, claude.Current(), options.ToggleHotkey, DateTimeOffset.Now);
        ui.Switch = SwitchAsync;
        ui.SendTest = async () =>
        {
            var started = DateTimeOffset.Now;
            try
            {
                await core.ReportNowAsync(ReportReason.Heartbeat, CancellationToken.None);
                return core.Unsent ? "The test report didn't get through; the agent keeps retrying." : $"Test report reached the Pi in {(DateTimeOffset.Now - started).TotalMilliseconds:0} ms.";
            }
            catch (Exception ex) { return $"Test report failed: {ex.Message}"; }
        };
        ui.ReleaseKeys = () =>
        {
            var released = KeyboardState.ReleaseStuckModifiers();
            return released.Count == 0 ? "No keys were stuck." : $"Released {string.Join(", ", released)}.";
        };
        ui.SetVolume = v => audio?.SetVolumeAsync(v) ?? Task.CompletedTask;
        ui.OpenEditor = OpenEditor;
        ui.ConfigFolder = Path.GetDirectoryName(path)!;
        ui.Launchers = launchers;
        ui.Shell = shell;
        ui.UiError = ex => logger.LogError(ex, "UI error (the agent keeps running)");
        ui.Panels = panels;
        ui.PanelService = panelService;
        ui.Integrations = integrations;
        ui.Slack = slack;
        ui.Claude = claude;
        panelService.ActiveChanged += (_, _) => RefreshTray();

        // The keyboard just came back from the other PC: keys held while it left never got their key-up here.
        core.InputArrived += (_, _) => _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            ReleaseStuckKeys("keyboard arrived");
        });

        // Settings (Phase 8.3): saved to the config and applied live; it owns the hotkey's registration.
        var settings = new AgentSettingsController(options, path!, window, Toggle, core, RefreshTray, AgentApp.Shutdown, logger);
        if (settings.ApplyHotkey() == HotkeyRegistration.Taken)
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000); // once the tray is up
                ui.Notify(new Notice(NoticeKind.HotkeyTaken, $"{options.ToggleHotkey} is taken", "Another app registered it first, so the hotkey won't switch the KVM. Pick another in Settings.", "open:settings", "Settings", StatusTone.Warn));
            });

        // Self-update (Phase 8.9): ask the Pi on start, on every reconnect and every 3 h; offer it once per version.
        using var update = new Updates.UpdateService(options, logger);
        ui.Update = update;
        ui.LogNotice = n => logger.LogInformation("Notification: {Title} ({Text})", n.Title, n.Text);
        update.Changed += (_, s) =>
        {
            if (s.State == Updates.UpdateState.Available && update.CanUpdate)
                ui.Notify(new Notice(NoticeKind.UpdateReady, $"Update ready: {s.Version}", "The panel has a newer agent. Takes about 10 seconds; your settings, launchers and panels stay.", "update", "Update now", Key: s.Version));
        };
        pi.Connected += (_, _) => _ = update.CheckAsync();
        Updates.UpdateService.CleanUp();
        if (Updates.UpdateResult.Take() is { } updated)
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                ui.Notify(updated.Ok
                    ? new Notice(NoticeKind.Updated, $"Updated to {updated.Text}", "Everything carried over: settings, launchers and panels.", Tone: StatusTone.Ok)
                    : new Notice(NoticeKind.UpdateFailed, "The update didn't install", $"{updated.Text} The previous version is running.", "open:about", "Details", StatusTone.Bad));
            });
        ui.Settings = settings;
        ThreadPool.RegisterWaitForSingleObject(openRequests, (_, _) => ui.RequestOpen(), null, Timeout.Infinite, executeOnlyOnce: false);

        pi.StateReceived += (_, _) => RefreshTray();
        pi.ConnectionChanged += (_, _) => RefreshTray();
        core.StatusChanged += (_, _) => RefreshTray();
        // On every (re)connect, send the whole state again: the Pi may have restarted meanwhile.
        pi.Connected += (_, _) => _ = Task.Run(async () =>
        {
            if (audio is not null) await audio.PushNowAsync(force: true);
            await publisher.PublishAsync(allIcons: true);
            await panelService.PublishAsync();
            await slack.PublishAllAsync();
            await claude.PublishAsync();
            if (!core.Started) return; // StartAsync sends the first report itself
            try { await core.ReportNowAsync(ReportReason.Startup, CancellationToken.None); }
            catch (Exception ex) { logger.LogWarning("Report after connect failed: {Error}", ex.Message); }
        });
        pi.Start();
        update.Start();
        _ = Task.Run(async () =>
        {
            try { await core.StartAsync(); }
            catch (Exception ex) { logger.LogError(ex, "Startup detection failed"); }
        });

        // Avalonia owns this thread's message loop from here; it also services the hidden window, the hook and the old editor.
        ui.OpenOnStart = open || snapshot is not null;
        ui.OpenPage = openPage ?? "overview";
        ui.SnapshotPath = snapshot;
        AgentApp.Run(ui, []);
        core.DisposeAsync().AsTask().GetAwaiter().GetResult();
        pi.DisposeAsync().AsTask().GetAwaiter().GetResult();
        coreAudio?.Dispose();
        logger.LogInformation("KvmAgent stopped");
        return 0;
    }

    // ---- list / discover --------------------------------------------------------------------------------------

    private static int List()
    {
        foreach (var d in WmiPresenceDetector.Snapshot().Values.OrderBy(d => d.VidPid))
            Console.WriteLine($"{d.VidPid}  {d.Name,-45} {d.DeviceId}");
        return 0;
    }

    /// <summary>
    /// Snapshot, wait for the USB set to change (you press the KVM's own button; no keypress here, since the keyboard
    /// moves with the KVM), wait for it to settle, then the same coming back. Prints the devices that left and returned,
    /// and the matcher entries to paste into the config.
    /// </summary>
    private static int Discover(int rounds, int settleSeconds)
    {
        HashSet<string>? moved = null;
        var stable = true;
        Dictionary<string, UsbDevice> here = [];
        for (var r = 1; r <= rounds; r++)
        {
            Console.WriteLine($"--- round {r}/{rounds}");
            here = WmiPresenceDetector.Snapshot();
            var away = WaitForChange(here, "Press the KVM's front button to switch to the OTHER PC", settleSeconds);
            var back = WaitForChange(away, "Now press it again to come BACK to this PC", settleSeconds);
            var left = here.Keys.Except(away.Keys, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var returned = back.Keys.Except(away.Keys, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Console.WriteLine("left when switched away:");
            foreach (var id in left.Order()) Console.WriteLine($"  {here[id].VidPid}  {here[id].Name,-45} {id}");
            if (!left.SetEquals(returned)) { stable = false; Console.WriteLine("!! the devices that came back differ from the ones that left"); }
            if (moved is not null && !moved.SetEquals(left)) { stable = false; Console.WriteLine("!! a different set moved than in round 1"); }
            moved ??= left;
        }
        var matchers = (moved ?? []).Select(id => here[id]).DistinctBy(d => d.VidPid).OrderBy(d => d.VidPid)
            .Select(d => new { Role = GuessRole(d.Name), d.Vid, d.Pid }).ToList();
        Console.WriteLine(stable ? "STABLE. Suggested \"Devices\" for the config:" : "NOT STABLE: check the devices before using them.");
        Console.WriteLine(JsonSerializer.Serialize(matchers, new JsonSerializerOptions { WriteIndented = true }));
        return stable ? 0 : 2;
    }

    private static string GuessRole(string name) =>
        name.Contains("hub", StringComparison.OrdinalIgnoreCase) ? "Hub" :
        name.Contains("keyboard", StringComparison.OrdinalIgnoreCase) ? "Keyboard" :
        name.Contains("receiver", StringComparison.OrdinalIgnoreCase) || name.Contains("mouse", StringComparison.OrdinalIgnoreCase) ? "Receiver" :
        "Hub";

    private static Dictionary<string, UsbDevice> WaitForChange(Dictionary<string, UsbDevice> before, string prompt, int settleSeconds)
    {
        Console.WriteLine($"{prompt} (waiting for the USB devices to change)");
        var deadline = DateTime.UtcNow.AddMinutes(3);
        var current = WmiPresenceDetector.Snapshot();
        while (current.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(before.Keys))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("No USB change within 3 minutes.");
            Thread.Sleep(500);
            current = WmiPresenceDetector.Snapshot();
        }
        var stableSince = DateTime.UtcNow;
        while (DateTime.UtcNow - stableSince < TimeSpan.FromSeconds(settleSeconds))
        {
            Thread.Sleep(500);
            var next = WmiPresenceDetector.Snapshot();
            if (!next.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(current.Keys)) { current = next; stableSince = DateTime.UtcNow; }
        }
        Console.WriteLine($"(changed and settled: {before.Count} -> {current.Count} devices)");
        return current;
    }

    // ---- test / toggle ----------------------------------------------------------------------------------------

    private static AgentOptions LoadOrThrow(string? configPath, bool requireDevices = true)
    {
        var (options, path, tried) = AgentOptions.Load(configPath);
        if (options is null) throw new FileNotFoundException("No config found. Tried: " + string.Join("; ", tried));
        var problems = options.Validate().Where(p => requireDevices || !p.Contains("Devices", StringComparison.Ordinal)).ToList();
        if (problems.Count > 0) throw new InvalidOperationException($"{path}: {string.Join(" ", problems)}");
        Console.WriteLine($"config: {path}");
        return options;
    }

    private static async Task<int> Test(string? configPath)
    {
        var options = LoadOrThrow(configPath);
        var presence = await new WmiPresenceDetector(() => options.Devices).DetectAsync(CancellationToken.None);
        Console.WriteLine($"this PC: {options.MachineId}; KVM input {(presence.Any ? "PRESENT" : "absent")} ({string.Join(", ", presence.Matched)})");
        using var pi = new PiClient(options);
        var report = new KvmReport(options.MachineId, string.IsNullOrWhiteSpace(options.DisplayName) ? options.MachineId : options.DisplayName,
            presence.KeyboardPresent, presence.MousePresent, DisplayOn: true, DateTimeOffset.Now, ReportReason.Startup, AgentCore.Version);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (ok, status, state) = await pi.ReportAsync(report, CancellationToken.None);
        Console.WriteLine($"POST {options.DashboardUrl}{KvmRoutes.Report}: {status} in {sw.ElapsedMilliseconds} ms");
        if (state is not null)
        {
            Console.WriteLine($"Pi: selected {state.SelectedMachineId ?? "none"} ({state.Confidence})");
            foreach (var m in state.Machines)
                Console.WriteLine($"  {m.DisplayName,-8} {(m.Online ? "online " : "offline")} {m.Power,-10} input {(m.KeyboardPresent || m.MousePresent ? "yes" : "no")}");
        }
        return ok ? 0 : 3;
    }

    private static LauncherStore LauncherStoreFor(string? configPath)
    {
        var (_, path, tried) = AgentOptions.Load(configPath);
        var dir = path is null ? Path.GetDirectoryName(tried[0])! : Path.GetDirectoryName(path)!;
        return new LauncherStore(dir, watch: false);
    }

    private static int ListLaunchers(string? configPath, string? iconFolder)
    {
        using var store = LauncherStoreFor(configPath);
        Console.WriteLine($"{store.Path}: {store.Launchers.Count} launcher(s)");
        foreach (var l in store.Launchers)
        {
            var png = Sta.RunAsync(() => IconExtractor.Extract(l)).GetAwaiter().GetResult();
            if (png is not null && iconFolder is not null)
            {
                Directory.CreateDirectory(iconFolder);
                File.WriteAllBytes(Path.Combine(iconFolder, $"{l.Id}.png"), png);
            }
            Console.WriteLine($"  {l.Id,-14} {l.Name,-16} {(l.OnPanel ? "panel" : "more "),-6} icon {(png is null ? "none" : $"{png.Length / 1024.0:0.0} KB {IconExtractor.Key(l)}")}  {l.Target} {l.Arguments}");
        }
        return 0;
    }

    /// <summary>Light or dark like Windows (the editor). Experimental in WinForms, hence the pragma.</summary>
    private static void UseSystemTheme()
    {
#pragma warning disable WFO5001
        Application.SetColorMode(SystemColorMode.System);
#pragma warning restore WFO5001
    }

    private static int OpenEditorStandalone(string? configPath, bool panelsPage)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        UseSystemTheme();
        var (options, _, _) = AgentOptions.Load(configPath);
        using var store = LauncherStoreFor(configPath);
        using var panels = new PanelStore(Path.GetDirectoryName(store.Path)!);
        var shell = new ShellLauncher(store, new WindowsShellOps());
        var runner = new ActionRunner(shell, new InputSender(), shell, null);
        using var integrations = new IntegrationSettingsStore(Path.GetDirectoryName(store.Path)!);
        var form = new LauncherEditorForm(store, shell, options?.DisplayName ?? Environment.MachineName, panels, runner, integrations);
        if (panelsPage) form.ShowPanelsPage();
        Application.Run(form);
        return 0;
    }

    private static int LaunchOne(string? configPath, string? id)
    {
        if (id is null) { Console.WriteLine("Usage: KvmAgent launch <id>"); return 1; }
        using var store = LauncherStoreFor(configPath);
        var r = new ShellLauncher(store, new WindowsShellOps()).LaunchAsync(id, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"{r.Outcome}{(r.Message is { } m ? $": {m}" : "")}");
        return r.Ok ? 0 : 3;
    }

    private static int Panels(string? configPath, bool watch)
    {
        var (_, path, tried) = AgentOptions.Load(configPath);
        var dir = path is null ? Path.GetDirectoryName(tried[0])! : Path.GetDirectoryName(path)!;
        using var store = new PanelStore(dir, watch: watch);
        Console.WriteLine($"{store.Path}: {store.Profiles.Count} profile(s){(store.LastError is { } e ? $"; NOT LOADED: {e}" : "")}");
        foreach (var p in store.Profiles)
        {
            var m = p.Match;
            Console.WriteLine($"  {p.Id,-16} {p.Name,-22} {m.Process} {m.Mode}{(m.WindowTitle is { } t ? $" title /{t}/" : "")}{(m.MicInUse ? " +mic" : "")} priority {p.Priority}{(p.Game ? " game" : "")}, {p.AllGroups.Sum(g => g.Buttons.Count)} button(s)");
        }
        if (!watch) return 0;

        var windows = new Win32WindowSystem();
        var mic = new RegistryMicUsage();
        var runner = new ActionRunner(new NoLaunchers(), new InputSender(), new NoLaunchers(), null);
        using var service = new PanelService(store, windows, mic, runner, (method, payload) =>
        {
            if (payload is ActiveProfileDto a) Console.WriteLine($"{DateTime.Now:HH:mm:ss.f} -> Pi: {(a.Profile is { } p ? $"{p.Id} ({p.Name}, {p.AllButtons.Count()} buttons)" : "no profile")}");
            else if (payload is IconDto i) Console.WriteLine($"{DateTime.Now:HH:mm:ss.f} -> Pi: icon {i.Hash} ({i.Png.Length / 1024.0:0.0} KB)");
            return Task.CompletedTask;
        });
        Console.WriteLine("Watching (the foreground window and microphone users print when they change). Ctrl+C to stop.");
        service.Start();
        string? lastFg = null, lastMic = null;
        while (true)
        {
            var (_, fg) = windows.Scan();
            var fgText = fg is null ? "none" : $"{fg.Process} \"{fg.Title}\"{(fg.PackageFamily is { } pf ? $" [{pf}]" : "")}";
            if (fgText != lastFg) Console.WriteLine($"{DateTime.Now:HH:mm:ss.f}    foreground: {lastFg = fgText}");
            var m = mic.Read();
            var micText = m.Any ? string.Join(", ", m.Exes.Concat(m.Packages)) : "nobody";
            if (micText != lastMic) Console.WriteLine($"{DateTime.Now:HH:mm:ss.f}    microphone: {lastMic = micText}");
            Thread.Sleep(250);
        }
    }

    /// <summary>Reads the notification database like the collector does and prints counts only (never names or text).</summary>
    private static int SlackCheck()
    {
        var source = new WpnDatabaseSource();
        Console.WriteLine($"Notification database: {source.Path}");
        try
        {
            var latest = source.LatestOrder();
            var toasts = source.ReadAfter(Math.Max(0, latest - 100_000), 500);
            var parsed = toasts.Select(t => SlackToastParser.Parse(t.Xml)).ToList();
            Console.WriteLine($"Slack toasts stored: {toasts.Count}, readable: {parsed.Count(p => p is not null)}, with a deep link: {parsed.Count(p => p?.DeepLink is not null)}, with message text: {parsed.Count(p => p?.Text.Length > 0)}");
            if (parsed.Count > 0 && parsed.All(p => p is null || p.Text.Length == 0))
                Console.WriteLine("  None carry message text: Slack is probably set to hide it in notifications (Slack → Preferences → Notifications → \"Include a preview of the message in each notification\").");
            foreach (var g in parsed.Where(p => p is not null).GroupBy(p => p!.Kind)) Console.WriteLine($"  {g.Key}: {g.Count()}");
            Console.WriteLine($"Newest: {(toasts.Count > 0 ? toasts[^1].At.ToLocalTime().ToString("g") : "none")}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Can't read it: {ex.Message}");
            return 3;
        }
    }

    private static int ClaudeCheck(string? configPath)
    {
        var (_, path, tried) = AgentOptions.Load(configPath);
        var dir = path is null ? Path.GetDirectoryName(tried[0])! : Path.GetDirectoryName(path)!;
        using var store = new IntegrationSettingsStore(dir, watch: false);
        var connector = new ClaudeConnector();
        Console.WriteLine($"Claude Code: {ClaudeCliAuthProbe.FindClaude() ?? "not found"}");
        Console.WriteLine($"Sign-in (authMethod): {new ClaudeCliAuthProbe().AuthMethodAsync(CancellationToken.None).GetAwaiter().GetResult() ?? "unknown"}");
        Console.WriteLine($"Connected here: {store.Current.Claude.Connected}; managed settings set the status line: {connector.ManagedStatusLine}");
        Console.WriteLine($"Relay: {Path.Combine(AppContext.BaseDirectory, ClaudeConnector.RelayFileName)} {(File.Exists(Path.Combine(AppContext.BaseDirectory, ClaudeConnector.RelayFileName)) ? "present" : "MISSING")}");
        return 0;
    }

    /// <summary>The CLI's watch mode never runs buttons; launchers and URLs are refused.</summary>
    private sealed class NoLaunchers : ILauncherRunner, IUrlOpener
    {
        public Task<CommandResult> LaunchAsync(string launcherId, CancellationToken ct) => Task.FromResult(new CommandResult(CommandOutcome.Refused));
        public CommandResult Open(string url) => new(CommandOutcome.Refused);
    }

    private static int Volume(string? arg) => Task.Run(() =>
    {
        using var audio = new CoreAudio();
        if (arg is "mute" or "unmute") audio.SetMute(arg == "mute");
        else if (int.TryParse(arg, out var v)) audio.SetVolume(v);
        var s = audio.Read();
        Console.WriteLine($"{s.DeviceName ?? "no device"}: {s.Volume}%{(s.Muted ? " (muted)" : "")}");
        return 0;
    }).GetAwaiter().GetResult();

    private static int InstallInteractive() => SetupApp.Run(SetupMode.Install, Installer.PackageConfig());

    /// <summary>The message boxes the setup wizard (Phase 8.8) replaced; kept until WinForms goes (8.10).</summary>
    private static int InstallWithMessageBoxes()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var config = Installer.PackageConfig()!;
        var (options, _, _) = AgentOptions.Load(config);
        var who = options is null ? "this PC" : $"this PC as \"{(string.IsNullOrWhiteSpace(options.DisplayName) ? options.MachineId : options.DisplayName)}\", reporting to {options.DashboardUrl}";
        var answer = MessageBox.Show(
            $"Install the DeskDashboard KVM agent for {Environment.UserName}?\n\nIt runs {who}, starts when you sign in, and needs no admin rights. An installed agent is updated in place.",
            "DeskDashboard KVM agent", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK) return 1;
        try
        {
            var steps = Installer.Install(config).ToList();
            steps.Add(TestReport());
            Installer.StartInstalled();
            MessageBox.Show(string.Join("\n", steps.Select(s => "• " + s)) + "\n\nLook for the monitor icon in the tray (it may be under the ^ arrow). Ctrl+Alt+Win+K switches the KVM.",
                "DeskDashboard KVM agent installed", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"The install didn't finish: {ex.Message}", "DeskDashboard KVM agent", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 2;
        }
    }

    /// <summary>
    /// <c>install</c>; a self-update (Phase 8.9) runs it from the downloaded package with <c>--keep-config --after
    /// &lt;old agent&gt; --updated &lt;version&gt;</c>: wait for the old agent to exit (its exe is in use until then),
    /// install over it keeping the settings, leave a note for the new agent, and start it. If anything fails, the old
    /// agent is started again, so the PC is never left without one.
    /// </summary>
    private static int InstallCli(string? configPath, bool start, bool keepConfig = false, int? after = null, string? updated = null)
    {
        if (after is { } pid)
        {
            try { using var old = System.Diagnostics.Process.GetProcessById(pid); old.WaitForExit(30_000); }
            catch (ArgumentException) { } // already gone
        }
        try
        {
            foreach (var step in Installer.Install(configPath, keepConfig)) Console.WriteLine(step);
            Console.WriteLine(TestReport());
            if (updated is not null) Updates.UpdateResult.Write(true, updated);
        }
        catch (Exception ex) when (updated is not null)
        {
            Updates.UpdateResult.Write(false, ex.Message);
            Installer.StartInstalled(); // the previous agent, still in place
            return 2;
        }
        if (start) { Installer.StartInstalled(); Console.WriteLine("Started."); }
        return 0;
    }

    private static int UninstallCli(bool removeConfig)
    {
        foreach (var step in Installer.Uninstall(removeConfig)) Console.WriteLine(step);
        return 0;
    }

    private static string TestReport() => TestReportResult().Text;

    /// <summary>One report with the installed config, so the install says whether the Pi is reachable (the CLI and the setup wizard).</summary>
    internal static (bool Ok, string Text, TimeSpan Took) TestReportResult()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var text = TestReportText(out var ok);
        return (ok, text, watch.Elapsed);
    }

    private static string TestReportText(out bool ok)
    {
        ok = false;
        try
        {
            var (options, _, _) = AgentOptions.Load(Installer.InstalledConfig);
            if (options is null || options.Validate() is { Count: > 0 }) return "Test report: the settings aren't complete.";
            var presence = new WmiPresenceDetector(() => options.Devices).DetectAsync(CancellationToken.None).GetAwaiter().GetResult();
            using var pi = new PiClient(options);
            var report = new KvmReport(options.MachineId, string.IsNullOrWhiteSpace(options.DisplayName) ? options.MachineId : options.DisplayName,
                presence.KeyboardPresent, presence.MousePresent, DisplayOn: true, DateTimeOffset.Now, ReportReason.Startup, AgentCore.Version);
            var (sent, status, _) = pi.ReportAsync(report, CancellationToken.None).GetAwaiter().GetResult();
            ok = sent;
            return sent ? $"Test report reached the Pi ({status})" : $"Test report didn't get through ({status}); the agent keeps retrying";
        }
        catch (Exception ex)
        {
            return $"Test report failed ({ex.Message}); the agent keeps retrying";
        }
    }

    private static int ReleaseKeys()
    {
        var released = KeyboardState.ReleaseStuckModifiers();
        Console.WriteLine(released.Count == 0 ? "No keys were stuck." : $"Released: {string.Join(", ", released)}");
        return 0;
    }

    private static async Task<int> Toggle(string? configPath)
    {
        var options = LoadOrThrow(configPath, requireDevices: false);
        using var pi = new PiClient(options);
        var result = await pi.ToggleAsync(CancellationToken.None);
        Console.WriteLine(result is null ? "no answer" :
            $"{result.Outcome}: {result.MachineId ?? "-"}, {result.Pulses} press(es){(result.ConfirmMilliseconds is { } ms ? $", confirmed after {ms:0} ms" : "")}{(result.Message is { } msg ? $" ({msg})" : "")}");
        return result?.Outcome is SwitchOutcome.Confirmed or SwitchOutcome.AlreadySelected ? 0 : 3;
    }
}

/// <summary>A WinExe has no console: attach to the parent's for the CLI commands, unless output is already redirected.</summary>
internal static class ConsoleOutput
{
    private const int AttachParentProcess = -1;
    private const int StdOutputHandle = -11;

    public static void Attach()
    {
        var handle = GetStdHandle(StdOutputHandle);
        if (handle != 0 && handle != -1) return; // redirected (a pipe or file): Console already works
        if (AttachConsole(AttachParentProcess))
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
            Console.WriteLine();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int handle);
}
