using System.Diagnostics;
using System.Runtime.InteropServices;
using DeskDashboard.KvmAgent.Integrations;

namespace DeskDashboard.KvmAgent;

/// <summary>
/// The agent installs itself (no script): copies its own exe to %LOCALAPPDATA%\Programs\DeskDashboard\KvmAgent, the
/// PC's config to %LOCALAPPDATA%\DeskDashboard\KvmAgent\appsettings.json, registers a per-user Task Scheduler task through
/// the Task Scheduler COM API (at logon; runs on battery; no time limit; restarts every minute) or, if that's refused,
/// a Startup-folder shortcut, and starts the installed copy. No admin rights, no PowerShell, no batch file.
/// </summary>
public static class Installer
{
    public const string TaskName = "DeskDashboard KVM agent";

    public static string InstallDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DeskDashboard", "KvmAgent");
    public static string ConfigDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskDashboard", "KvmAgent");
    public static string InstalledExe => Path.Combine(InstallDir, "KvmAgent.exe");
    public static string InstalledConfig => Path.Combine(ConfigDir, "appsettings.json");
    private static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "DeskDashboard KVM agent.lnk");

    /// <summary>The Start menu entry: opens the agent's window (a second launch signals the running agent), the way back when the tray icon is hidden.</summary>
    public static string StartMenuShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DeskDashboard Agent.lnk");

    /// <summary>True when this process is the installed copy.</summary>
    public static bool IsInstalledCopy =>
        Environment.ProcessPath is { } p && string.Equals(Path.GetFullPath(p), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    /// <summary>A config file next to this exe (the downloaded package), or null.</summary>
    public static string? PackageConfig()
    {
        var dir = AppContext.BaseDirectory;
        var exact = Path.Combine(dir, "appsettings.json");
        if (File.Exists(exact)) return exact;
        return Directory.EnumerateFiles(dir, "*appsettings.json").FirstOrDefault();
    }

    /// <summary>Installs or updates. <paramref name="keepConfig"/>: a self-update, which never replaces this PC's settings.</summary>
    /// <remarks>Each step is also reported as it's done (the setup wizard ticks them off).</remarks>
    public static IReadOnlyList<string> Install(string? configPath, bool keepConfig = false, Action<string>? step = null)
    {
        var steps = new List<string>();
        void Add(string s) { steps.Add(s); step?.Invoke(s); }
        var source = Environment.ProcessPath ?? throw new InvalidOperationException("Can't tell where this program is.");
        if (!keepConfig) configPath ??= PackageConfig();
        else configPath = null;
        if (configPath is null && !File.Exists(InstalledConfig))
            throw new InvalidOperationException("No config: download this PC's agent package from the admin site's KVM page.");

        StopRunning();
        Directory.CreateDirectory(InstallDir);
        Directory.CreateDirectory(ConfigDir);
        if (!IsInstalledCopy)
        {
            File.Copy(source, InstalledExe, overwrite: true);
            Add($"Copied the agent to {InstalledExe}");
            // The Claude Code status line relay (Phase 5B), when the package has it. Claude Code may be running it right
            // now, so retry briefly; an old copy keeps working if it can't be replaced.
            var relay = Path.Combine(Path.GetDirectoryName(source)!, ClaudeConnector.RelayFileName);
            if (File.Exists(relay))
            {
                for (var attempt = 0; ; attempt++)
                {
                    try { File.Copy(relay, Path.Combine(InstallDir, ClaudeConnector.RelayFileName), overwrite: true); break; }
                    catch (IOException) when (attempt < 10) { Thread.Sleep(100); }
                    catch (IOException) { Add("Couldn't update ddstatus.exe (in use); the old one keeps working"); break; }
                }
            }
        }
        if (configPath is not null && !string.Equals(Path.GetFullPath(configPath), Path.GetFullPath(InstalledConfig), StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(InstalledConfig)) File.Copy(InstalledConfig, InstalledConfig + ".bak", overwrite: true);
            File.Copy(configPath, InstalledConfig, overwrite: true);
            Add($"Saved this PC's settings to {InstalledConfig}");
        }

        try
        {
            RegisterTask();
            if (File.Exists(Shortcut)) File.Delete(Shortcut);
            Add($"Starts at sign-in (Task Scheduler: \"{TaskName}\")");
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            CreateShortcut(Shortcut);
            Add($"Starts at sign-in (Startup-folder shortcut; Task Scheduler said: {ex.Message})");
        }
        try { CreateShortcut(StartMenuShortcut); Add("Added \"DeskDashboard Agent\" to the Start menu"); }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException) { }
        try { RegisterUninstall(); Add("Listed in Windows' Installed apps"); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        return steps;
    }

    /// <summary>Starts the installed copy (through the task when there is one).</summary>
    public static void StartInstalled()
    {
        try
        {
            dynamic? task = FindTask();
            if (task is not null) { task.Run(null); return; }
        }
        catch (Exception ex) when (IsComMiss(ex)) { }
        Process.Start(new ProcessStartInfo(InstalledExe) { WorkingDirectory = InstallDir, UseShellExecute = true })?.Dispose();
    }

    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskDashboardAgent";

    /// <summary>"Installed apps" (per user, no admin): its Uninstall opens the agent's uninstall dialog.</summary>
    private static void RegisterUninstall()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "DeskDashboard Agent");
        key.SetValue("DisplayVersion", AgentCore.Version);
        key.SetValue("Publisher", "DeskDashboard");
        key.SetValue("DisplayIcon", InstalledExe);
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("UninstallString", $"\"{InstalledExe}\" uninstall --ui");
        key.SetValue("QuietUninstallString", $"\"{InstalledExe}\" uninstall");
        key.SetValue("NoModify", 1, Microsoft.Win32.RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, Microsoft.Win32.RegistryValueKind.DWord);
        if (File.Exists(InstalledExe)) key.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), Microsoft.Win32.RegistryValueKind.DWord);
    }

    /// <summary>Claude Code's settings back as they were before Connect (status line, cost events, project relays).</summary>
    private static string? RestoreClaudeCode()
    {
        try
        {
            using var store = new IntegrationSettingsStore(ConfigDir, watch: false);
            if (!store.Current.Claude.Connected) return null;
            var r = new ClaudeConnector().Disconnect(store.Current.Claude);
            if (r.Ok) store.Update(s => s with { Claude = r.Settings });
            return r.Ok ? "Put Claude Code's settings back as they were" : r.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Removes the task, the shortcut and (unless it's this process) the installed exe. Keeps the config unless asked.</summary>
    public static IReadOnlyList<string> Uninstall(bool removeConfig, bool fromRunningAgent = false)
    {
        var steps = new List<string>();
        if (!fromRunningAgent) StopRunning(); // stopping the task would end the agent asking for this
        if (RestoreClaudeCode() is { } claude) steps.Add(claude);
        try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }

        try
        {
            dynamic service = Service();
            service.GetFolder("\\").DeleteTask(TaskName, 0);
            steps.Add("Removed the sign-in task");
        }
        catch (Exception ex) when (IsComMiss(ex)) { }
        if (File.Exists(Shortcut)) { File.Delete(Shortcut); steps.Add("Removed the Startup shortcut"); }
        if (File.Exists(StartMenuShortcut)) { File.Delete(StartMenuShortcut); steps.Add("Removed the Start menu entry"); }
        if (IsInstalledCopy)
        {
            DeleteAfterExit(InstallDir);
            steps.Add($"{InstallDir} is removed a few seconds after the agent exits");
        }
        else if (Directory.Exists(InstallDir))
        {
            steps.Add(DeleteWithRetry(InstallDir) ? $"Removed {InstallDir}" : $"Couldn't remove {InstallDir} yet (in use); delete it later");
        }
        if (removeConfig && Directory.Exists(ConfigDir) && IsInstalledCopy)
        {
            DeleteAfterExit(ConfigDir); // the running agent's log is in it
            steps.Add($"{ConfigDir} is removed a few seconds after the agent exits");
        }
        else if (removeConfig && Directory.Exists(ConfigDir))
            steps.Add(DeleteWithRetry(ConfigDir) ? $"Removed {ConfigDir}" : $"Couldn't remove {ConfigDir} yet (in use)");
        return steps;
    }

    /// <summary>
    /// Whether the agent starts at sign-in: its task is enabled (or the Startup shortcut exists). Null when neither
    /// exists (not installed, or installed by hand).
    /// </summary>
    public static bool? StartsAtSignIn
    {
        get
        {
            try { if (FindTask() is { } task) return (bool)task.Enabled; }
            catch (Exception ex) when (IsComMiss(ex) || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            return File.Exists(Shortcut) ? true : null;
        }
    }

    /// <summary>Turns starting at sign-in on or off: enables or disables the task (registering it if it's missing).</summary>
    public static void SetStartsAtSignIn(bool on)
    {
        dynamic? task = FindTask();
        if (task is not null) task.Enabled = on;
        else if (on) RegisterTask();
        if (!on && File.Exists(Shortcut)) File.Delete(Shortcut);
    }

    /// <summary>The running exe can't delete its own folder: a hidden cmd waits a few seconds, then removes it.</summary>
    private static void DeleteAfterExit(string dir) =>
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 4 127.0.0.1 > nul & rmdir /s /q \"{dir}\"")
        { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden })?.Dispose();

    /// <summary>A just-stopped agent can hold its folder for a moment: try for about two seconds.</summary>
    private static bool DeleteWithRetry(string dir)
    {
        for (var i = 0; i < 10; i++)
        {
            try { Directory.Delete(dir, recursive: true); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
        }
        return false;
    }

    /// <summary>
    /// Asks the running agent to exit cleanly (it sends a goodbye report) and waits for every other agent process in this
    /// session to end. True when none is left.
    /// </summary>
    public static bool AskToStop(TimeSpan wait)
    {
        if (EventWaitHandle.TryOpenExisting(Program.StopEventName, out var stop)) using (stop) stop.Set();
        var deadline = DateTime.UtcNow + wait;
        var self = Environment.ProcessId;
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName("KvmAgent"))
        {
            using (p)
            {
                if (p.Id == self || p.SessionId != session) continue;
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !p.WaitForExit(left)) return false;
            }
        }
        return true;
    }

    /// <summary>Stops the task and any other agent in this session, so the exe can be replaced: politely first, then by force.</summary>
    private static void StopRunning()
    {
        AskToStop(TimeSpan.FromSeconds(5));
        try
        {
            dynamic? task = FindTask();
            task?.Stop(0);
        }
        catch (Exception ex) when (IsComMiss(ex)) { }
        var self = Environment.ProcessId;
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName("KvmAgent"))
        {
            using (p)
            {
                if (p.Id == self || p.SessionId != session) continue;
                try { p.Kill(); p.WaitForExit(3000); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
    }

    private static dynamic Service()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new COMException("Task Scheduler isn't available.");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service;
    }

    private static dynamic? FindTask()
    {
        try { return Service().GetFolder("\\").GetTask(TaskName); }
        catch (Exception ex) when (IsComMiss(ex)) { return null; }
    }

    /// <summary>Task Scheduler reports "no such task" as FileNotFoundException (0x80070002), not COMException.</summary>
    private static bool IsComMiss(Exception ex) => ex is COMException or IOException or UnauthorizedAccessException;

    /// <summary>The same task install-agent.ps1 used to register, through the Task Scheduler 2.0 COM API.</summary>
    private static void RegisterTask()
    {
        const int TASK_TRIGGER_LOGON = 9, TASK_ACTION_EXEC = 0, TASK_CREATE_OR_UPDATE = 6, TASK_LOGON_INTERACTIVE_TOKEN = 3;
        const int TASK_RUNLEVEL_LUA = 0, TASK_INSTANCES_IGNORE_NEW = 2;
        var user = string.IsNullOrEmpty(Environment.UserDomainName) ? Environment.UserName : $@"{Environment.UserDomainName}\{Environment.UserName}";

        dynamic service = Service();
        dynamic definition = service.NewTask(0);
        definition.RegistrationInfo.Description = "Reports this PC's KVM and power state to the DeskDashboard Pi; Ctrl+Alt+Win+K switches the KVM.";
        definition.Principal.UserId = user;
        definition.Principal.LogonType = TASK_LOGON_INTERACTIVE_TOKEN;
        definition.Principal.RunLevel = TASK_RUNLEVEL_LUA;
        definition.Settings.DisallowStartIfOnBatteries = false; // a laptop: keep running on battery
        definition.Settings.StopIfGoingOnBatteries = false;
        definition.Settings.ExecutionTimeLimit = "PT0S";         // no 72 h limit
        definition.Settings.StartWhenAvailable = true;
        definition.Settings.MultipleInstances = TASK_INSTANCES_IGNORE_NEW;
        definition.Settings.RestartInterval = "PT1M";
        definition.Settings.RestartCount = 999;
        definition.Settings.Enabled = true;
        dynamic trigger = definition.Triggers.Create(TASK_TRIGGER_LOGON);
        trigger.UserId = user;
        dynamic action = definition.Actions.Create(TASK_ACTION_EXEC);
        action.Path = InstalledExe;
        action.WorkingDirectory = InstallDir;
        service.GetFolder("\\").RegisterTaskDefinition(TaskName, definition, TASK_CREATE_OR_UPDATE, null, null, TASK_LOGON_INTERACTIVE_TOKEN);
    }

    private static void CreateShortcut(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new COMException("Can't create a shortcut.");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = InstalledExe;
        link.WorkingDirectory = InstallDir;
        link.Description = "DeskDashboard Agent: the KVM switch, launchers and context panels";
        link.Save();
    }
}
