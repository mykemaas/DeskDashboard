namespace DeskDashboard.Core.Widgets;

/// <summary>Minimum and preferred width of a widget, in px at the 320 px panel height.</summary>
public readonly record struct WidgetSizeHint(double MinWidth, double? PreferredWidth = null);

/// <summary>A registered widget type, such as <c>clock</c>. Registered once with <see cref="WidgetServiceCollectionExtensions.AddWidget{TViewModel, TOptions}"/>.</summary>
public interface IWidgetDescriptor
{
    /// <summary>The id used in layout config, for example <c>"clock"</c>.</summary>
    string TypeId { get; }

    /// <summary>Human-readable name, for example <c>"Clock"</c>.</summary>
    string DisplayName { get; }

    /// <summary>The view model created for each instance. Its view is found by <see cref="UI.ViewLocator"/>.</summary>
    Type ViewModelType { get; }

    /// <summary>The options class bound from the instance's <c>Options</c> config section, or null.</summary>
    Type? OptionsType { get; }

    WidgetSizeHint SizeHint { get; }

    WidgetChrome Chrome { get; }
}

public sealed record WidgetDescriptor(
    string TypeId,
    string DisplayName,
    Type ViewModelType,
    Type? OptionsType,
    WidgetSizeHint SizeHint,
    WidgetChrome Chrome = WidgetChrome.Card) : IWidgetDescriptor;
