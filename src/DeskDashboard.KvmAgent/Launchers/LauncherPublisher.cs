using DeskDashboard.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Launchers;

/// <summary>
/// Sends the launcher list (ids, names, icon hashes; never targets) and the icons to the Pi: on every hub (re)connect
/// and whenever launchers.json changes. Icons are extracted once per launcher definition and cached here.
/// </summary>
public sealed class LauncherPublisher(LauncherStore store, Func<string, object, Task> push, Func<Launcher, byte[]?>? extract = null, ILogger? logger = null)
{
    private readonly Func<Launcher, byte[]?> _extract = extract ?? IconExtractor.Extract;
    private readonly ILogger _logger = logger ?? NullLogger.Instance;
    private readonly Dictionary<Launcher, (string? Hash, byte[]? Png)> _icons = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Pushes the list, and the icons (all of them after a connect; only new ones after a change).</summary>
    public async Task PublishAsync(bool allIcons)
    {
        await _gate.WaitAsync();
        try
        {
            var launchers = store.Launchers;
            var fresh = new List<IconDto>();
            var dtos = new List<LauncherDto>();
            foreach (var l in launchers)
            {
                if (!_icons.TryGetValue(l, out var icon))
                {
                    var png = await Sta.RunAsync(() => _extract(l));
                    icon = png is null ? (null, null) : (IconExtractor.Key(l), png);
                    _icons[l] = icon;
                    if (icon.Png is not null) fresh.Add(new IconDto(icon.Hash!, icon.Png));
                }
                else if (allIcons && icon.Png is not null)
                {
                    fresh.Add(new IconDto(icon.Hash!, icon.Png));
                }
                dtos.Add(new LauncherDto(l.Id, l.Name, icon.Hash, l.OnPanel));
            }
            // Forget icons of launchers that were removed or edited.
            foreach (var gone in _icons.Keys.Except(launchers).ToList()) _icons.Remove(gone);

            // Icons first, so the Pi has them when the list arrives.
            foreach (var icon in fresh.DistinctBy(i => i.Hash)) await push(nameof(IAgentHub.Icon), icon);
            await push(nameof(IAgentHub.Launchers), new LauncherListDto(dtos));
            _logger.LogInformation("Published {Count} launcher(s) and {Icons} icon(s)", dtos.Count, fresh.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Publishing launchers failed: {Error}", ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }
}
