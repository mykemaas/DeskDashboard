using MudBlazor;

namespace DeskDashboard.Admin.Components.Layout;

/// <summary>Dark theme close to the panel's palette (plan/design/01-design-system.md). No web fonts, so it works offline.</summary>
public static class AdminTheme
{
    public static readonly MudTheme Theme = new()
    {
        PaletteDark = new PaletteDark
        {
            Primary = "#4FC3F7",
            Background = "#0A0D12",
            Surface = "#12171F",
            AppbarBackground = "#12171F",
            DrawerBackground = "#0E1218",
            TextPrimary = "#E8EDF3",
            TextSecondary = "#9AA7B6",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = ["system-ui", "Segoe UI", "Roboto", "Helvetica", "Arial", "sans-serif"] },
        },
    };
}
