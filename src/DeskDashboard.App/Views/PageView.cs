using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using DeskDashboard.Core.Layout;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.App.Views;

/// <summary>
/// One page: a single row of cards (the design's "one row per page"). Each slot's width maps onto a Grid column,
/// fixed pixels or star sizing, with the 12 px gutter between cards.
/// </summary>
public sealed class PageView : Grid
{
    public const double Gutter = 12;

    public static readonly StyledProperty<PageViewModel?> PageProperty =
        AvaloniaProperty.Register<PageView, PageViewModel?>(nameof(Page));

    public PageViewModel? Page
    {
        get => GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PageProperty)
            Rebuild();
    }

    private void Rebuild()
    {
        Children.Clear();
        ColumnDefinitions.Clear();
        ColumnSpacing = Gutter;
        if (Page is null)
            return;

        for (int i = 0; i < Page.Slots.Count; i++)
        {
            var slot = Page.Slots[i];
            ColumnDefinitions.Add(new ColumnDefinition(
                new GridLength(slot.Width.Value, slot.Width.IsStar ? GridUnitType.Star : GridUnitType.Pixel))
            {
                MinWidth = slot.Width.IsStar ? slot.MinWidth : 0,
            });

            var host = new WidgetHost
            {
                Content = slot.ViewModel,
                Chrome = slot.Chrome,
                [!WidgetHost.StatusProperty] = new Binding(nameof(WidgetViewModel.Status)) { Source = slot.ViewModel },
                [!WidgetHost.ErrorMessageProperty] = new Binding(nameof(WidgetViewModel.ErrorMessage)) { Source = slot.ViewModel },
                [!WidgetHost.ErrorTitleProperty] = new Binding(nameof(WidgetViewModel.ErrorTitle)) { Source = slot.ViewModel },
                [!WidgetHost.LoadingCaptionProperty] = new Binding(nameof(WidgetViewModel.LoadingCaption)) { Source = slot.ViewModel },
                [!WidgetHost.LastUpdatedProperty] = new Binding(nameof(WidgetViewModel.LastUpdated)) { Source = slot.ViewModel },
            };
            SetColumn(host, i);
            Children.Add(host);
        }
    }
}
