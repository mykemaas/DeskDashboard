using DeskDashboard.Core.Widgets;
using DeskDashboard.Widgets.Calendar;
using DeskDashboard.Widgets.ClaudeUsage;
using DeskDashboard.Widgets.Clock;
using DeskDashboard.Widgets.Kvm;
using DeskDashboard.Widgets.PcControls;
using DeskDashboard.Widgets.Placeholder;
using DeskDashboard.Widgets.Slack;
using DeskDashboard.Widgets.Weather;
using Microsoft.Extensions.DependencyInjection;

namespace DeskDashboard.Widgets;

public static class WidgetsServiceCollectionExtensions
{
    /// <summary>Registers the built-in widget types.</summary>
    public static IServiceCollection AddBuiltInWidgets(this IServiceCollection services)
    {
        services.AddWidget<ClockWidgetViewModel, ClockWidgetOptions>("clock", "Clock", minWidth: 280, preferredWidth: 400);
        services.AddWidget<WeatherWidgetViewModel, WeatherWidgetOptions>("weather", "Weather", minWidth: 360);
        services.AddWidget<KvmWidgetViewModel, KvmWidgetOptions>("kvm", "KVM", minWidth: 300, preferredWidth: 360, chrome: WidgetChrome.None);
        services.AddWidget<PcControlsWidgetViewModel, PcControlsOptions>("pc-controls", "PC Controls", minWidth: 560);
        services.AddWidget<ClaudeUsageWidgetViewModel, ClaudeUsageOptions>("claude-usage", "Claude Code", minWidth: 520, preferredWidth: 620);
        services.AddWidget<SlackWidgetViewModel, SlackWidgetOptions>("slack", "Slack", minWidth: 360);
        services.AddWidget<CalendarWidgetViewModel, CalendarWidgetOptions>("calendar", "Calendar", minWidth: 380, preferredWidth: 420);
        services.AddWidget<PlaceholderWidgetViewModel, PlaceholderWidgetOptions>("placeholder", "Placeholder", minWidth: 120);
        return services;
    }
}
