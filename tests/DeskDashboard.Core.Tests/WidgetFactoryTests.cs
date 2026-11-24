using DeskDashboard.Core.Layout;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.Core.Tests;

public sealed class GreetingOptions
{
    public string Name { get; set; } = "world";
    public int Count { get; set; } = 1;
}

public sealed class GreetingWidgetViewModel(GreetingOptions options) : WidgetViewModel
{
    public GreetingOptions Options { get; } = options;
}

public sealed class GreetingWidgetView : Avalonia.Controls.Control;

public sealed class ThrowingWidgetViewModel : WidgetViewModel
{
    public ThrowingWidgetViewModel() => throw new InvalidOperationException("boom");
}

public sealed class FailingInitWidgetViewModel : WidgetViewModel
{
    public override Task InitializeAsync(CancellationToken ct) => throw new InvalidOperationException("init boom");
}

public class WidgetFactoryTests
{
    private static WidgetFactory Factory()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddWidget<GreetingWidgetViewModel, GreetingOptions>("greeting", "Greeting", minWidth: 100);
        services.AddWidget<ThrowingWidgetViewModel>("throws", "Thrower", minWidth: 100);
        services.AddWidget<FailingInitWidgetViewModel>("failinit", "Failer", minWidth: 100);
        return services.BuildServiceProvider().GetRequiredService<WidgetFactory>();
    }

    private static WidgetPlacement Placement(string type, string optionsJson = "{}")
    {
        var config = DashboardLayoutTests.Json($$"""{ "Options": {{optionsJson}} }""");
        var options = config.GetSection("Options");
        return new WidgetPlacement(type, $"{type}-1", WidgetWidth.Star, options.Exists() ? options : null);
    }

    [Fact]
    public async Task Binds_options_from_the_placement()
    {
        var vm = Assert.IsType<GreetingWidgetViewModel>(await Factory().CreateAsync(Placement("greeting", """{ "Name": "desk", "Count": 3 }""")));
        Assert.Equal(("desk", 3), (vm.Options.Name, vm.Options.Count));
        Assert.Equal("greeting-1", vm.InstanceId);
    }

    [Fact]
    public async Task Missing_options_use_defaults()
    {
        var vm = Assert.IsType<GreetingWidgetViewModel>(await Factory().CreateAsync(Placement("greeting")));
        Assert.Equal("world", vm.Options.Name);
    }

    [Fact]
    public async Task Type_ids_are_case_insensitive()
    {
        Assert.IsType<GreetingWidgetViewModel>(await Factory().CreateAsync(Placement("Greeting")));
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("throws")]
    public async Task Unknown_or_broken_widgets_become_error_cards(string type)
    {
        var vm = await Factory().CreateAsync(Placement(type));
        Assert.IsType<ErrorWidgetViewModel>(vm);
        Assert.Equal(WidgetStatus.Error, vm.Status);
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));
    }

    [Fact]
    public async Task A_failed_initialise_keeps_the_widget_but_shows_an_error()
    {
        var vm = await Factory().CreateAsync(Placement("failinit"));
        Assert.IsType<FailingInitWidgetViewModel>(vm);
        Assert.Equal(WidgetStatus.Error, vm.Status);
    }

    [Fact]
    public void View_locator_maps_ViewModel_to_View_by_name()
    {
        Assert.Equal(typeof(GreetingWidgetView), ViewLocator.FindViewType(typeof(GreetingWidgetViewModel)));
        Assert.Null(ViewLocator.FindViewType(typeof(ThrowingWidgetViewModel)));
        Assert.Null(ViewLocator.FindViewType(typeof(GreetingOptions)));
    }
}
