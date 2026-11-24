using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskDashboard.Core.Widgets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace DeskDashboard.Core.Layout;

/// <summary>One widget in a page's row: its column width and its view model.</summary>
public sealed record WidgetSlot(WidgetWidth Width, double MinWidth, WidgetChrome Chrome, WidgetViewModel ViewModel);

public sealed class PageViewModel(string id, IReadOnlyList<WidgetSlot> slots)
{
    public string Id { get; } = id;
    public IReadOnlyList<WidgetSlot> Slots { get; } = slots;
}

/// <summary>
/// The dashboard's pages. Built from the <c>Dashboard</c> config section, and rebuilt when that section changes
/// (settings.json saved by the admin site, or a hand edit), with no restart.
/// </summary>
public sealed partial class DashboardViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IConfiguration _configuration;
    private readonly WidgetFactory _factory;
    private readonly ILogger<DashboardViewModel> _logger;
    private readonly IDisposable _changeSubscription;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private string? _layoutSignature;

    public DashboardViewModel(IConfiguration configuration, WidgetFactory factory, ILogger<DashboardViewModel> logger)
    {
        _configuration = configuration;
        _factory = factory;
        _logger = logger;
        _changeSubscription = ChangeToken.OnChange(configuration.GetReloadToken, OnConfigurationChanged);
    }

    public ObservableCollection<PageViewModel> Pages { get; } = new();

    [ObservableProperty]
    public partial PageViewModel? CurrentPage { get; set; }

    /// <summary>Builds the pages if the layout changed since the last load. Call on the UI thread.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _reloadGate.WaitAsync(ct);
        try
        {
            var signature = Signature(_configuration.GetSection(DashboardLayout.SectionName));
            if (signature == _layoutSignature)
                return;
            _layoutSignature = signature;

            var layout = DashboardLayout.Read(_configuration);
            foreach (var problem in layout.Problems)
                _logger.LogWarning("Layout: {Problem}", problem);

            var pages = new List<PageViewModel>();
            foreach (var page in layout.Pages)
            {
                var slots = new List<WidgetSlot>();
                foreach (var placement in page.Widgets)
                {
                    var vm = await _factory.CreateAsync(placement, ct);
                    var descriptor = _factory.Find(placement.Type);
                    slots.Add(new WidgetSlot(
                        placement.Width,
                        descriptor?.SizeHint.MinWidth ?? 0,
                        descriptor?.Chrome ?? WidgetChrome.Card,
                        vm));
                }
                pages.Add(new PageViewModel(page.Id, slots));
            }

            var currentId = CurrentPage?.Id;
            var old = Pages.ToList();
            Pages.Clear();
            foreach (var p in pages)
                Pages.Add(p);
            CurrentPage = pages.FirstOrDefault(p => p.Id == currentId) ?? pages.FirstOrDefault();
            _logger.LogInformation("Layout loaded: {Pages} page(s), {Widgets} widget(s)", pages.Count, pages.Sum(p => p.Slots.Count));

            foreach (var slot in old.SelectMany(p => p.Slots))
                await DisposeQuietly(slot.ViewModel);
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    private void OnConfigurationChanged()
    {
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await LoadAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Reloading the layout failed");
            }
        });
    }

    /// <summary>A flat dump of the section, so unrelated config changes don't rebuild every widget.</summary>
    internal static string Signature(IConfigurationSection section) =>
        string.Join('\n', section.AsEnumerable().OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));

    private async Task DisposeQuietly(WidgetViewModel vm)
    {
        try
        {
            await vm.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Disposing widget {Id} failed", vm.InstanceId);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _changeSubscription.Dispose();
        foreach (var slot in Pages.SelectMany(p => p.Slots))
            await DisposeQuietly(slot.ViewModel);
        Pages.Clear();
    }
}
