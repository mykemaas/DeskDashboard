namespace DeskDashboard.Contracts;

/// <summary>Agent build identity: "0.1.0+f3f8f3b" (version plus the short commit), shared by the agent and the Pi.</summary>
public static class AgentVersion
{
    /// <summary>"0.1.0+f3f8f3bb…" → "0.1.0+f3f8f3b"; null or empty → "0.0.0".</summary>
    public static string Short(string? informational)
    {
        if (string.IsNullOrWhiteSpace(informational)) return "0.0.0";
        var parts = informational.Trim().Split('+', 2);
        return parts.Length == 2 && parts[1].Length > 0 ? $"{parts[0]}+{parts[1][..Math.Min(7, parts[1].Length)]}" : parts[0];
    }

    /// <summary>True when <paramref name="installed"/> is known and differs from the package's build.</summary>
    public static bool IsOutdated(string? installed, string? package) =>
        !string.IsNullOrWhiteSpace(installed) && !string.IsNullOrWhiteSpace(package)
        && !string.Equals(Short(installed), Short(package), StringComparison.OrdinalIgnoreCase);
}
