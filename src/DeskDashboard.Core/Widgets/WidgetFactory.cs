using DeskDashboard.Core.Layout;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeskDashboard.Core.Widgets;

/// <summary>
/// Creates widget view models from layout placements. A widget that fails to construct or initialise
/// becomes an <see cref="ErrorWidgetViewModel"/>, so one bad widget can't take down the dashboard.
/// </summary>
public sealed class WidgetFactory
{
    private readonly IServiceProvider _services;
    private readonly ILogger<WidgetFactory> _logger;
    private readonly Dictionary<string, IWidgetDescriptor> _descriptors;

    public WidgetFactory(IServiceProvider services, IEnumerable<IWidgetDescriptor> descriptors, ILogger<WidgetFactory> logger)
    {
        _services = services;
        _logger = logger;
        _descriptors = new(StringComparer.OrdinalIgnoreCase);
        foreach (var d in descriptors)
            _descriptors[d.TypeId] = d;
    }

    public IReadOnlyCollection<IWidgetDescriptor> Descriptors => _descriptors.Values;

    public IWidgetDescriptor? Find(string typeId) => _descriptors.GetValueOrDefault(typeId);

    /// <summary>Creates and initialises the view model for <paramref name="placement"/>. Never throws.</summary>
    public async Task<WidgetViewModel> CreateAsync(WidgetPlacement placement, CancellationToken ct = default)
    {
        if (Find(placement.Type) is not { } descriptor)
        {
            _logger.LogWarning("Layout refers to unknown widget type {Type} (instance {Id})", placement.Type, placement.Id);
            return Error(placement, $"Unknown widget type '{placement.Type}'. Check the layout settings.");
        }

        WidgetViewModel vm;
        try
        {
            vm = descriptor.OptionsType is { } optionsType
                ? (WidgetViewModel)ActivatorUtilities.CreateInstance(_services, descriptor.ViewModelType, BindOptions(placement.Options, optionsType))
                : (WidgetViewModel)ActivatorUtilities.CreateInstance(_services, descriptor.ViewModelType);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Couldn't create widget {Type} (instance {Id})", placement.Type, placement.Id);
            return Error(placement, $"{descriptor.DisplayName} couldn't start. Check its options; details are in the log.");
        }

        vm.InstanceId = placement.Id;
        try
        {
            await vm.InitializeAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Widget {Type} (instance {Id}) failed to initialise", placement.Type, placement.Id);
            vm.SetError($"{descriptor.DisplayName} failed to start. Details are in the log.");
        }
        return vm;
    }

    internal static object BindOptions(IConfigurationSection? section, Type optionsType)
    {
        var options = Activator.CreateInstance(optionsType)
            ?? throw new InvalidOperationException($"Can't create {optionsType.Name}");
        section?.Bind(options);
        return options;
    }

    private static ErrorWidgetViewModel Error(WidgetPlacement placement, string message)
    {
        var vm = new ErrorWidgetViewModel { InstanceId = placement.Id };
        vm.SetError(message);
        return vm;
    }
}

/// <summary>Stands in for a widget that couldn't be created. The host draws only its error state.</summary>
public sealed class ErrorWidgetViewModel : WidgetViewModel;
