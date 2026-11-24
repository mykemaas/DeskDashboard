using System.Collections.Concurrent;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Core.UI;

/// <summary>
/// Finds a widget's view by convention: <c>XxxWidgetViewModel</c> → <c>XxxWidgetView</c>, in the same namespace and assembly.
/// </summary>
public sealed class ViewLocator : IDataTemplate
{
    private static readonly ConcurrentDictionary<Type, Type?> ViewTypes = new();

    public bool Match(object? data) => data is WidgetViewModel;

    public Control? Build(object? data)
    {
        if (data is null or ErrorWidgetViewModel)
            return new Panel(); // the host draws the error state
        var viewType = ViewTypes.GetOrAdd(data.GetType(), FindViewType);
        if (viewType is null)
            return Message($"No view for {data.GetType().Name}");
        try
        {
            return (Control)Activator.CreateInstance(viewType)!;
        }
        catch (Exception ex)
        {
            return Message($"{viewType.Name} failed: {ex.GetBaseException().Message}");
        }
    }

    internal static Type? FindViewType(Type viewModelType)
    {
        var name = viewModelType.FullName;
        if (name is null || !name.EndsWith("ViewModel", StringComparison.Ordinal))
            return null;
        var viewName = name[..^"Model".Length];
        var type = viewModelType.Assembly.GetType(viewName);
        return type is not null && typeof(Control).IsAssignableFrom(type) ? type : null;
    }

    private static TextBlock Message(string text) => new()
    {
        Text = text,
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
}
