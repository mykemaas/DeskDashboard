using System.IO.Pipes;

namespace DeskDashboard.StatusRelay;

/// <summary>
/// <c>ddstatus.exe</c> (plan/13-claude-code-usage.md § Statusline relay). Claude Code runs it on every status line
/// update with the session's JSON on stdin. It passes the JSON to the agent's named pipe (50 ms at most; a missing
/// agent costs nothing) and, with <c>--tee</c>, writes the same JSON to stdout so the user's own status line command,
/// piped after it, still gets it: <c>ddstatus.exe --tee | (their command)</c>. Without <c>--tee</c> it prints nothing.
/// </summary>
public static class Program
{
    /// <summary>Per user: the agent creates it with CurrentUserOnly, so another account can't listen in.</summary>
    public static string PipeName => "DeskDashboard.ClaudeStatus." + Environment.UserName;

    public static int Main(string[] args)
    {
        byte[] input;
        using (var stdin = Console.OpenStandardInput())
        using (var ms = new MemoryStream())
        {
            stdin.CopyTo(ms);
            input = ms.ToArray();
        }
        if (args.Contains("--tee"))
        {
            using var stdout = Console.OpenStandardOutput();
            stdout.Write(input);
        }
        Send(input, TimeSpan.FromMilliseconds(50));
        return 0;
    }

    internal static bool Send(byte[] json, TimeSpan timeout, string? pipeName = null)
    {
        var name = pipeName ?? PipeName;
        if (json.Length is 0 or > 1024 * 1024) return false;
        try
        {
            // No agent at all: don't spend the timeout waiting for a pipe that doesn't exist.
            if (OperatingSystem.IsWindows() && !File.Exists(@"\\.\pipe\" + name)) return false;
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect((int)timeout.TotalMilliseconds);
            pipe.Write(json);
            pipe.Flush();
            return true;
        }
        catch (Exception)
        {
            return false; // no agent, or it's busy: the status line must never wait for us
        }
    }
}
