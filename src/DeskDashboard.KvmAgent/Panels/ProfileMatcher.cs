namespace DeskDashboard.KvmAgent.Panels;

/// <summary>A visible top-level window: its handle, process (exe name) and title. The package family is set for packaged apps (new Teams).</summary>
public sealed record WindowInfo(nint Handle, int ProcessId, string Process, string Title, string? PackageFamily = null);

/// <summary>Apps using the microphone right now: exe names (desktop apps) and package family names (packaged apps).</summary>
public sealed record MicUsers(IReadOnlySet<string> Exes, IReadOnlySet<string> Packages)
{
    public static readonly MicUsers None = new(new HashSet<string>(), new HashSet<string>());

    public bool Any => Exes.Count > 0 || Packages.Count > 0;
}

/// <summary>What the matcher looks at: the windows, which one is in front, who uses the microphone, and when each window was last in front.</summary>
public sealed record WindowSnapshot(
    IReadOnlyList<WindowInfo> Windows,
    WindowInfo? Foreground,
    MicUsers Mic,
    IReadOnlyDictionary<nint, DateTimeOffset> LastForeground);

/// <summary>The winning profile and the window it's about (the one to focus, or that must stay in front).</summary>
public sealed record ProfileMatch(CompiledProfile Profile, WindowInfo Window);

/// <summary>
/// Picks the active profile (plan/11-context-panels.md § Match rules): the process (exe name, case-insensitive), an
/// optional title regex, <see cref="MatchMode.Foreground"/> or <see cref="MatchMode.WindowExists"/>, and optionally
/// "the app is using the microphone". The highest <see cref="PanelProfile.Priority"/> wins; a tie goes to the profile
/// whose window was most recently in front. Pure: the debounce is the caller's.
/// </summary>
public static class ProfileMatcher
{
    public static ProfileMatch? Match(IReadOnlyList<CompiledProfile> profiles, WindowSnapshot s)
    {
        ProfileMatch? best = null;
        DateTimeOffset bestSeen = default;
        foreach (var p in profiles)
        {
            if (Window(p, s) is not { } window) continue;
            var seen = Seen(window, s);
            if (best is null || p.Profile.Priority > best.Profile.Profile.Priority ||
                (p.Profile.Priority == best.Profile.Profile.Priority && seen > bestSeen))
            {
                best = new ProfileMatch(p, window);
                bestSeen = seen;
            }
        }
        return best;
    }

    /// <summary>The profile's window if the profile is active, else null.</summary>
    public static WindowInfo? Window(CompiledProfile p, WindowSnapshot s)
    {
        var m = p.Profile.Match;
        if (m.Mode == MatchMode.Foreground)
        {
            if (s.Foreground is not { } fg || !Matches(p, fg)) return null;
            return !m.MicInUse || UsesMic(p, s) ? fg : null;
        }
        var candidates = s.Windows.Where(w => Matches(p, w)).ToList();
        if (candidates.Count == 0) return null;
        if (m.MicInUse && !UsesMic(p, s)) return null;
        // The window to act on: the one in front, else the one most recently in front, else the first.
        return candidates.FirstOrDefault(w => w.Handle == s.Foreground?.Handle)
            ?? candidates.OrderByDescending(w => Seen(w, s)).First();
    }

    public static bool Matches(CompiledProfile p, WindowInfo w) =>
        string.Equals(w.Process, p.Profile.Match.Process, StringComparison.OrdinalIgnoreCase) &&
        (p.Title is null || SafeIsMatch(p, w.Title));

    private static bool SafeIsMatch(CompiledProfile p, string title)
    {
        try { return p.Title!.IsMatch(title); }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return false; }
    }

    /// <summary>The app uses the microphone: by exe name, or by the package family of any of its windows.</summary>
    public static bool UsesMic(CompiledProfile p, WindowSnapshot s)
    {
        var process = p.Profile.Match.Process;
        if (s.Mic.Exes.Contains(process, StringComparer.OrdinalIgnoreCase)) return true;
        return s.Windows.Any(w => w.PackageFamily is { } pf &&
            string.Equals(w.Process, process, StringComparison.OrdinalIgnoreCase) &&
            s.Mic.Packages.Contains(pf, StringComparer.OrdinalIgnoreCase));
    }

    private static DateTimeOffset Seen(WindowInfo w, WindowSnapshot s) =>
        w.Handle == s.Foreground?.Handle ? DateTimeOffset.MaxValue :
        s.LastForeground.TryGetValue(w.Handle, out var t) ? t : DateTimeOffset.MinValue;
}
