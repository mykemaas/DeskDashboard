namespace DeskDashboard.Core.Diagnostics;

/// <summary>App-level actions the panel and the admin site can trigger.</summary>
public interface IAppControl
{
    /// <summary>
    /// Exits the app. On the Pi, systemd (<c>Restart=always</c>) starts it again within seconds
    /// (plan/10-web-admin.md § System-level settings). On the dev PC it just closes.
    /// </summary>
    void RestartApp();
}
