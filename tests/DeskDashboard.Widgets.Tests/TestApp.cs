using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(DeskDashboard.Widgets.Tests.TestApp))]

namespace DeskDashboard.Widgets.Tests;

/// <summary>Headless Avalonia, so view models that marshal to the UI thread can be tested.</summary>
public sealed class TestApp : Application
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
