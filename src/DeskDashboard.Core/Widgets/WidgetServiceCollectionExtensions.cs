using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DeskDashboard.Core.Widgets;

public static class WidgetServiceCollectionExtensions
{
    /// <summary>
    /// Registers a widget type whose view model takes a <typeparamref name="TOptions"/> constructor argument,
    /// bound from the instance's <c>Options</c> section in layout config.
    /// </summary>
    public static IServiceCollection AddWidget<TViewModel, TOptions>(
        this IServiceCollection services,
        string typeId,
        string displayName,
        double minWidth,
        double? preferredWidth = null,
        WidgetChrome chrome = WidgetChrome.Card)
        where TViewModel : WidgetViewModel
        where TOptions : class, new()
        => services.AddWidgetDescriptor(new WidgetDescriptor(
            typeId, displayName, typeof(TViewModel), typeof(TOptions), new WidgetSizeHint(minWidth, preferredWidth), chrome));

    /// <summary>Registers a widget type with no options.</summary>
    public static IServiceCollection AddWidget<TViewModel>(
        this IServiceCollection services,
        string typeId,
        string displayName,
        double minWidth,
        double? preferredWidth = null,
        WidgetChrome chrome = WidgetChrome.Card)
        where TViewModel : WidgetViewModel
        => services.AddWidgetDescriptor(new WidgetDescriptor(
            typeId, displayName, typeof(TViewModel), null, new WidgetSizeHint(minWidth, preferredWidth), chrome));

    private static IServiceCollection AddWidgetDescriptor(this IServiceCollection services, WidgetDescriptor descriptor)
    {
        services.AddSingleton<IWidgetDescriptor>(descriptor);
        services.TryAddSingleton<WidgetFactory>();
        return services;
    }
}
