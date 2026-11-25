using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Integrations;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.Slack;

public sealed class SlackWidgetOptions
{
    /// <summary>Three 50 px items fit under the header in the 296 px card.</summary>
    public int MaxItems { get; set; } = 3;
}

/// <summary>One Slack item (plan/design/02-components.md § Slack item and banner).</summary>
public sealed partial class SlackItemViewModel(SlackItem item, string machineName, bool homeAccent, string age) : ObservableObject
{
    public SlackItem Item { get; } = item;
    public string MachineId => Item.MachineId;
    public string Id => Item.Notification.Id;
    public string MachineName { get; } = machineName;
    public bool HomeAccent { get; } = homeAccent;
    public string Sender => Item.Notification.Sender.Length > 0 ? Item.Notification.Sender : Item.Notification.Conversation;
    public string Conversation => Item.Notification.Sender.Length > 0 ? Item.Notification.Conversation : Item.Notification.Workspace;
    public bool HasPreview => Item.Notification.Preview is { Length: > 0 };

    /// <summary>The text; or why there's none: previews are off on that PC, or Slack's own notification had no text.</summary>
    public string PreviewText => Item.Notification.Preview switch
    {
        null => $"Preview off on {MachineName}",
        "" => "No message text in Slack's notification",
        var p => p,
    };
    public string Age { get; } = age;
    public bool Seen => Item.Seen;

    public string KindIcon => Item.Notification.Kind switch
    {
        SlackKind.DirectMessage => "IconChat",
        SlackKind.Mention => "IconAt",
        SlackKind.Thread => "IconHash",
        _ => "IconBell",
    };

    /// <summary>"Opened on Work" or why not, after a tap.</summary>
    [ObservableProperty] public partial string? Result { get; set; }

    [ObservableProperty] public partial bool Failed { get; set; }
}

internal static class SlackText
{
    /// <summary>"now", "4 m", "2 h", "Mon", "Nov 3".</summary>
    public static string Age(DateTimeOffset at, DateTimeOffset now)
    {
        var d = now - at;
        if (d < TimeSpan.FromMinutes(1)) return "now";
        if (d < TimeSpan.FromHours(1)) return $"{(int)d.TotalMinutes} m";
        if (d < TimeSpan.FromHours(24)) return $"{(int)d.TotalHours} h";
        var local = at.ToLocalTime();
        return d < TimeSpan.FromDays(6) ? local.ToString("ddd", CultureInfo.InvariantCulture) : local.ToString("MMM d", CultureInfo.InvariantCulture);
    }

    public static (string Name, bool Home) Machine(IKvmState kvm, string id)
    {
        var m = kvm.Current.Machines.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        var home = m is null ? !id.Equals("work", StringComparison.OrdinalIgnoreCase) : m.Port != 2 && !m.Id.Equals("work", StringComparison.OrdinalIgnoreCase);
        return (m?.DisplayName ?? id, home);
    }

    public static IReadOnlyList<SlackItemViewModel> Items(SlackState slack, IKvmState kvm, DateTimeOffset now, int max) =>
        [.. slack.Feed().Take(max).Select(i =>
        {
            var (name, home) = Machine(kvm, i.MachineId);
            return new SlackItemViewModel(i, name, home, Age(i.Notification.At, now));
        })];
}

/// <summary>
/// The Slack feed overlay (plan/12-slack.md § On the panel): every PC's recent notifications, newest first. Opening it
/// marks everything seen, here and on the PCs. Tap an item: open that conversation in Slack on its PC.
/// </summary>
public sealed partial class SlackFeedViewModel : WidgetViewModel
{
    private readonly SlackState _slack;
    private readonly IPcControl _pc;

    public SlackFeedViewModel(SlackState slack, IKvmState kvm, IPcControl pc, TimeProvider? time = null)
    {
        _slack = slack;
        _pc = pc;
        Items = SlackText.Items(slack, kvm, (time ?? TimeProvider.System).GetUtcNow(), SlackState.MaxPerMachine * 2);
        Status = WidgetStatus.Ok;
        _slack.MarkAllSeen();
        _ = _pc.SlackSeenAsync();
    }

    public IReadOnlyList<SlackItemViewModel> Items { get; }
    public bool IsEmpty => Items.Count == 0;

    public async Task OpenAsync(SlackItemViewModel item)
    {
        item.Result = "Opening…";
        item.Failed = false;
        var r = await _pc.OpenSlackAsync(item.MachineId, item.Id);
        item.Failed = !r.Ok;
        item.Result = r.Ok ? $"Opened on {item.MachineName}" : r.Message ?? r.Outcome.ToString();
    }
}

/// <summary>
/// The Slack widget (plan/12-slack.md § On the panel, Work page): the newest notifications from both PCs with each
/// PC's tag; a header with the unseen count. Tap: the feed overlay.
/// </summary>
public sealed partial class SlackWidgetViewModel : WidgetViewModel
{
    private readonly SlackWidgetOptions _options;
    private readonly SlackState _slack;
    private readonly IKvmState _kvm;
    private readonly IPcControl _pc;
    private readonly IOverlayService? _overlay;
    private readonly TimeProvider _time;
    private readonly ITimer _ages;

    public SlackWidgetViewModel(SlackWidgetOptions options, SlackState slack, IKvmState kvm, IPcControl pc, IOverlayService? overlay = null, TimeProvider? time = null)
    {
        _options = options;
        _slack = slack;
        _kvm = kvm;
        _pc = pc;
        _overlay = overlay;
        _time = time ?? TimeProvider.System;
        _slack.Changed += OnChanged;
        _ages = _time.CreateTimer(_ => OnUi(Refresh), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        Refresh();
    }

    [ObservableProperty] public partial IReadOnlyList<SlackItemViewModel> Items { get; private set; } = [];
    [ObservableProperty] public partial string Header { get; private set; } = "Slack";
    [ObservableProperty] public partial bool IsEmpty { get; private set; } = true;

    private void OnChanged(object? sender, string machineId) => OnUi(Refresh);

    internal void Refresh()
    {
        Items = SlackText.Items(_slack, _kvm, _time.GetUtcNow(), Math.Clamp(_options.MaxItems, 1, 8));
        IsEmpty = Items.Count == 0;
        var unseen = _kvm.Current.Machines.Sum(m => _slack.Summary(m.Id).Unseen);
        Header = unseen > 0 ? $"Slack · {unseen} new" : "Slack";
        Status = WidgetStatus.Ok;
    }

    public override void OnTap(Avalonia.Point position) => OpenFeed();

    public void OpenFeed() => _overlay?.Show(new SlackFeedViewModel(_slack, _kvm, _pc, _time));

    public override ValueTask DisposeAsync()
    {
        _slack.Changed -= OnChanged;
        _ages.Dispose();
        return base.DisposeAsync();
    }
}
