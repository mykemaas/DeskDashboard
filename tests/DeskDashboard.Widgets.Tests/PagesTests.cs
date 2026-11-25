using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DeskDashboard.Core.Layout;
using DeskDashboard.Core.Widgets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Widgets.Tests;

public sealed class PagesTests
{
    /// <summary>A dashboard with Home and a second page, both of placeholder widgets.</summary>
    private static async Task<DashboardViewModel> Dashboard(FakeTimeProvider time, int pages = 2)
    {
        var settings = new Dictionary<string, string?>();
        for (var p = 0; p < pages; p++)
        {
            settings[$"Dashboard:Pages:{p}:Id"] = p == 0 ? "home" : $"page{p}";
            settings[$"Dashboard:Pages:{p}:Widgets:0:Type"] = "placeholder";
            settings[$"Dashboard:Pages:{p}:Widgets:0:Id"] = $"w{p}";
            settings[$"Dashboard:Pages:{p}:Widgets:0:Width"] = "*";
        }
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection()
            .AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>))
            .AddBuiltInWidgets().BuildServiceProvider();
        var vm = new DashboardViewModel(config, services.GetRequiredService<WidgetFactory>(), NullLogger<DashboardViewModel>.Instance) { Time = time };
        await vm.LoadAsync();
        return vm;
    }

    [AvaloniaFact]
    public async Task Starts_on_home_and_navigates_with_clamping_and_wrapping()
    {
        var vm = await Dashboard(new FakeTimeProvider(), pages: 3);

        Assert.Equal(0, vm.CurrentIndex);
        vm.GoTo(5);
        Assert.Equal(2, vm.CurrentIndex);
        vm.NextPageWrapping();
        Assert.Equal(0, vm.CurrentIndex);
        vm.NextPageWrapping();
        Assert.Equal("page1", vm.CurrentPage!.Id);
        vm.GoHome();
        Assert.Equal("home", vm.CurrentPage!.Id);
    }

    [AvaloniaFact]
    public async Task Thirty_seconds_without_input_on_another_page_goes_home()
    {
        var time = new FakeTimeProvider();
        var vm = await Dashboard(time);
        vm.GoTo(1);

        time.Advance(TimeSpan.FromSeconds(20));
        vm.NoteActivity(); // a touch restarts the countdown
        time.Advance(TimeSpan.FromSeconds(20));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, vm.CurrentIndex);

        time.Advance(TimeSpan.FromSeconds(11));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, vm.CurrentIndex);
    }

    [AvaloniaFact]
    public async Task Home_never_times_out_anywhere()
    {
        var time = new FakeTimeProvider();
        var vm = await Dashboard(time);
        vm.GoTo(1);
        vm.GoHome();

        time.Advance(TimeSpan.FromMinutes(5));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, vm.CurrentIndex);
    }
}
