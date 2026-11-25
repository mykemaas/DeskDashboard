using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DeskDashboard.Core.Widgets;

/// <summary>
/// Base class for every widget's view model. Services own data; widgets only display it
/// (plan/01-architecture.md § Data flow principles).
/// </summary>
public abstract partial class WidgetViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>The instance id from layout config, for example <c>"clock-main"</c>.</summary>
    public string InstanceId { get; internal set; } = "";

    [ObservableProperty]
    public partial WidgetStatus Status { get; set; } = WidgetStatus.Loading;

    [ObservableProperty]
    public partial DateTimeOffset? LastUpdated { get; set; }

    /// <summary>One line saying what's wrong and what to do. Shown when <see cref="Status"/> is <see cref="WidgetStatus.Error"/>.</summary>
    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    /// <summary>The error state's title, for example "Weather unavailable". Optional.</summary>
    [ObservableProperty]
    public partial string? ErrorTitle { get; set; }

    /// <summary>Caption while <see cref="Status"/> is <see cref="WidgetStatus.Loading"/>, for example "Loading weather…". Shown after 1 s.</summary>
    [ObservableProperty]
    public partial string? LoadingCaption { get; set; }

    /// <summary>Called once after construction. Exceptions are caught and shown on the card.</summary>
    public virtual Task InitializeAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Tap on the widget. Default: nothing.</summary>
    public virtual void OnTap(Point position) { }

    /// <summary>Long-press (600 ms) on the widget. Default: nothing.</summary>
    public virtual void OnLongPress(Point position) { }

    public virtual bool HasDetailView => false;

    public virtual WidgetViewModel? CreateDetailViewModel() => null;

    /// <summary>Puts the widget in the error state with a message.</summary>
    public void SetError(string message)
    {
        ErrorMessage = message;
        Status = WidgetStatus.Error;
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread: inline if already there, otherwise posted.</summary>
    protected static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}
