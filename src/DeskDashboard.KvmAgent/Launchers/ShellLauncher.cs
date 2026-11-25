using System.Diagnostics;
using System.Runtime.InteropServices;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Launchers;

/// <summary>The Windows side of launching, behind an interface so <see cref="ShellLauncher"/>'s rules can be tested.</summary>
public interface IShellOps
{
    bool FileExists(string path);
    bool DirectoryExists(string path);

    /// <summary>The exe a .lnk points at, or null.</summary>
    string? ResolveShortcut(string lnkPath);

    /// <summary>Top-level windows of running processes with this exe name (no extension).</summary>
    IReadOnlyList<nint> WindowsOf(string exeName);

    /// <summary>Restores and brings a window to the front; false if Windows refused (focus-stealing rules, R29).</summary>
    bool Activate(nint window);

    void Start(ProcessStartInfo start);
}

/// <summary>
/// Runs the PC's own launchers by id (plan/05-kvm-agent.md § Program launchers) with <c>ShellExecute</c>: exe, .lnk,
/// URL or URI scheme, <c>shell:AppsFolder\&lt;AUMID&gt;</c>, folder. <see cref="IfRunning"/> applies when the target
/// resolves to an exe (directly or through a .lnk); otherwise it just launches. Unknown ids are refused: the Pi never
/// sends a path.
/// </summary>
public sealed class ShellLauncher(LauncherStore store, IShellOps shell, ILogger? logger = null) : ILauncherRunner, IUrlOpener
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public Task<CommandResult> LaunchAsync(string launcherId, CancellationToken ct) =>
        Sta.RunAsync(() => Launch(launcherId));

    internal CommandResult Launch(string launcherId)
    {
        if (store.Find(launcherId) is not { } launcher)
            return new CommandResult(CommandOutcome.NotFound, $"No launcher '{launcherId}' on this PC.");
        return Run(launcher);
    }

    /// <summary>Runs a launcher definition directly (the editor's Test button, before saving). Not reachable from the Pi.</summary>
    public CommandResult Run(Launcher launcher)
    {
        var target = Environment.ExpandEnvironmentVariables(launcher.Target.Trim());
        var isPath = Path.IsPathFullyQualified(target);
        if (isPath && !shell.FileExists(target) && !shell.DirectoryExists(target))
            return new CommandResult(CommandOutcome.Refused, $"{launcher.Name}: {target} isn't there any more.");

        if (launcher.IfRunning != IfRunning.Launch && ExeName(target) is { } exe && shell.WindowsOf(exe) is { Count: > 0 } windows)
        {
            if (launcher.IfRunning == IfRunning.Ignore)
                return new CommandResult(CommandOutcome.Ok, $"{launcher.Name} is already running.");
            if (shell.Activate(windows[0]))
                return new CommandResult(CommandOutcome.Ok, $"Brought {launcher.Name} to the front.");
            _logger.LogInformation("Windows didn't let {Name} come to the front; launching instead", launcher.Name);
        }

        try
        {
            shell.Start(new ProcessStartInfo(target)
            {
                UseShellExecute = true,
                Arguments = launcher.Arguments is { } args ? Environment.ExpandEnvironmentVariables(args) : "",
                WorkingDirectory = launcher.WorkingDirectory is { } wd ? Environment.ExpandEnvironmentVariables(wd)
                    : isPath && shell.FileExists(target) ? Path.GetDirectoryName(target) ?? "" : "",
            });
            _logger.LogInformation("Launched {Name} ({Id})", launcher.Name, launcher.Id);
            return CommandResult.Done;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return new CommandResult(CommandOutcome.Failed, $"{launcher.Name}: {ex.Message}");
        }
    }

    public CommandResult Open(string url)
    {
        try
        {
            shell.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return CommandResult.Done;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new CommandResult(CommandOutcome.Failed, ex.Message);
        }
    }

    /// <summary>The exe name (no extension) behind a target, for <see cref="IfRunning"/>; null when there's no exe to check.</summary>
    private string? ExeName(string target)
    {
        if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Path.GetFileNameWithoutExtension(target);
        if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && shell.ResolveShortcut(target) is { } exe
            && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Path.GetFileNameWithoutExtension(exe);
        return null;
    }
}

/// <summary>The real <see cref="IShellOps"/>.</summary>
public sealed class WindowsShellOps : IShellOps
{
    private const int SW_RESTORE = 9;
    private const byte VK_MENU = 0x12;
    private const uint KEYEVENTF_KEYUP = 0x2;

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public string? ResolveShortcut(string lnkPath)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                dynamic link = shell.CreateShortcut(lnkPath);
                string target = link.TargetPath;
                return string.IsNullOrWhiteSpace(target) ? null : target;
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
        catch (COMException)
        {
            return null;
        }
    }

    public IReadOnlyList<nint> WindowsOf(string exeName)
    {
        var windows = new List<nint>();
        foreach (var p in Process.GetProcessesByName(exeName))
        {
            using (p)
            {
                try { if (p.MainWindowHandle != 0) windows.Add(p.MainWindowHandle); }
                catch (InvalidOperationException) { }
            }
        }
        return windows;
    }

    public bool Activate(nint window)
    {
        if (IsIconic(window)) ShowWindow(window, SW_RESTORE);
        if (SetForegroundWindow(window)) return true;
        // Background processes may not steal focus. A synthetic Alt press counts as recent input and usually lets it through.
        keybd_event(VK_MENU, 0, 0, 0);
        keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, 0);
        return SetForegroundWindow(window);
    }

    public void Start(ProcessStartInfo start) => Process.Start(start)?.Dispose();

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hWnd);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
}

/// <summary>Runs work on a fresh STA thread: the shell (ShellExecute of Store apps, icon extraction) prefers STA.</summary>
public static class Sta
{
    public static Task<T> RunAsync<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Name = "DeskDashboard STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
