namespace DeskDashboard.Core.Screen;

/// <summary>
/// Turns the panel dark and back (plan/04-widgets.md § Screen power). Implementations: DRM DPMS, a black overlay,
/// and none. Callable from any thread; implementations marshal to the UI thread themselves if they need it, and must
/// not block (the service may call them while holding its lock).
/// </summary>
public interface IScreenPower
{
    /// <summary>"DPMS", "Black overlay", "None": for the admin page and the health endpoint.</summary>
    string Name { get; }

    Task SetOnAsync(bool on);
}

/// <summary>Never darkens anything (<see cref="ScreenMethod.None"/>, and tests).</summary>
public sealed class NoScreenPower : IScreenPower
{
    public string Name => "None";

    public Task SetOnAsync(bool on) => Task.CompletedTask;
}
