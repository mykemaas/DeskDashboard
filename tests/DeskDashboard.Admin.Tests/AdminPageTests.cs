using System.Text.Json.Nodes;
using Bunit;
using DeskDashboard.Admin.Components.Pages;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.Layout;
using DeskDashboard.Core.Screen;
using DeskDashboard.Core.Settings;
using DeskDashboard.Core.Weather;
using DeskDashboard.Core.Widgets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MudBlazor.Services;

namespace DeskDashboard.Admin.Tests;

/// <summary>The admin Screen and Layout pages (Phase 6), rendered with bUnit against a real SettingsStore in a temp folder.</summary>
public sealed class AdminPageTests : BunitContext
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "dd-admin-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;

    private const string ShippedLayout = """
        { "Dashboard": { "Pages": [
            { "Id": "home", "Widgets": [ { "Type": "clock", "Id": "clock", "Width": "400" }, { "Type": "kvm", "Id": "kvm", "Width": "*" } ] },
            { "Id": "two", "Widgets": [ { "Type": "kvm", "Id": "kvm-2", "Width": "*" } ] } ] },
          "Display": { "Rotation": 270 } }
        """;

    public AdminPageTests()
    {
        Directory.CreateDirectory(_dataDir);
        _store = new SettingsStore(Options.Create(new StorageOptions { DataDir = _dataDir }), NullLogger<SettingsStore>.Instance);
        var config = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ShippedLayout))).Build();

        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<IConfiguration>(config);
        Services.AddSingleton(_store);
        Services.AddSingleton<IAppControl, NoAppControl>();
        Services.AddSingleton<IWidgetDescriptor>(new WidgetDescriptor("clock", "Clock", typeof(object), typeof(ClockOptions), new WidgetSizeHint(280, 400)));
        Services.AddSingleton<IWidgetDescriptor>(new WidgetDescriptor("kvm", "KVM", typeof(object), null, new WidgetSizeHint(300, 360)));
        Services.AddSingleton(sp => new WidgetFactory(sp, sp.GetServices<IWidgetDescriptor>(), NullLogger<WidgetFactory>.Instance));

        var kvm = new FixedKvm();
        Services.AddSingleton(Monitor(new ScreenOptions()));
        Services.AddSingleton(Monitor(new NightOptions { Mode = NightMode.Schedule }));
        Services.AddSingleton(Monitor(new WeatherOptions()));
        Services.AddSingleton(sp => new ScreenPowerService(kvm, new NoScreenPower(), sp.GetRequiredService<IOptionsMonitor<ScreenOptions>>()));
        Services.AddSingleton(sp => new NightModeService(sp.GetRequiredService<IOptionsMonitor<NightOptions>>()));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (Directory.Exists(_dataDir)) Directory.Delete(_dataDir, recursive: true);
    }

    /// <summary>settings.json as written (read directly: blocking on the store's async read inside bUnit deadlocks).</summary>
    private JsonObject Saved() => File.Exists(Path.Combine(_dataDir, StorageOptions.SettingsFileName))
        ? JsonNode.Parse(File.ReadAllText(Path.Combine(_dataDir, StorageOptions.SettingsFileName)))!.AsObject()
        : new JsonObject();

    // ---- Screen page ------------------------------------------------------------------------------------------

    [Fact]
    public void Screen_page_shows_the_live_state()
    {
        var page = Render<ScreenPage>();
        Assert.Contains("Right now", page.Markup);
        Assert.Contains("Home is awake", page.Markup);
        Assert.Contains("Scheduled 21:00", page.Markup);
    }

    [Fact]
    public void Screen_page_saves_screen_and_night_settings()
    {
        var page = Render<ScreenPage>();
        page.FindAll("button").Single(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => { Assert.NotNull(Saved()["Screen"]); Assert.NotNull(Saved()["Night"]); }, TimeSpan.FromSeconds(5));
        var saved = Saved();
        Assert.Equal(60, (int)saved["Screen"]!["OffGraceSeconds"]!);
        Assert.Equal("21:00", (string)saved["Night"]!["Start"]!);
        Assert.Null(saved["Display"]); // rotation unchanged: not written
    }

    [Fact]
    public void Screen_page_buttons_drive_the_service()
    {
        var page = Render<ScreenPage>();
        page.FindAll("button").Single(b => b.TextContent.Contains("Screen off now")).Click();
        Assert.Equal(ScreenState.Off, Services.GetRequiredService<ScreenPowerService>().Current.State);
    }

    // ---- Layout page ------------------------------------------------------------------------------------------

    [Fact]
    public void Layout_page_renders_the_shipped_layout_with_its_preview()
    {
        var page = Render<LayoutPage>();
        Assert.Contains("Page 1 (Home)", page.Markup);
        Assert.Contains("Page 2", page.Markup);
        Assert.Contains("This is the shipped layout", page.Markup);
        Assert.Contains("1044 px", page.Markup); // KVM's share: 1480 − 3 gutters of 12 − 400
    }

    [Fact]
    public void Layout_page_saves_a_custom_layout_after_adding_a_page()
    {
        var page = Render<LayoutPage>();
        page.FindAll("button").Single(b => b.TextContent.Contains("Add page")).Click();
        Assert.Contains("Page 3", page.Markup);
        Assert.Contains("has no widgets", page.Markup); // a warning, not an error: Save stays enabled
        page.FindAll("button").Single(b => b.TextContent.Trim() == "Save").Click();
        page.WaitForAssertion(() => Assert.NotNull(Saved()[DashboardLayout.CustomSectionName]), TimeSpan.FromSeconds(5));
        var pages = Saved()[DashboardLayout.CustomSectionName]!["Pages"]!.AsArray();
        Assert.Equal(["home", "two", "page-3"], pages.Select(p => (string)p!["Id"]!));
        Assert.Null(Saved()["Dashboard"]); // never written over the shipped section
    }

    [Fact]
    public void Layout_page_blocks_save_on_errors()
    {
        var page = Render<LayoutPage>();
        var idField = page.FindAll("input").First(); // page 1's id
        idField.Input("");
        Assert.Contains("needs an id", page.Markup);
        Assert.True(page.FindAll("button").Single(b => b.TextContent.Trim() == "Save").HasAttribute("disabled"));
    }

    private sealed class ClockOptions
    {
        public bool ShowSeconds { get; set; }
        public string? Label { get; set; }
    }

    private static IOptionsMonitor<T> Monitor<T>(T value) => new StaticMonitor<T>(value);

    private sealed class StaticMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class NoAppControl : IAppControl
    {
        public void RestartApp() { }
    }

    private sealed class FixedKvm : IKvmState
    {
        public KvmStateDto Current { get; } = new("home", SelectionConfidence.Confirmed, null,
            [new MachineStateDto("home", "Home", "#4FC3F7", 1, true, MachinePowerState.Awake, true, true, null, null, null, AgentConnection.Hub)],
            DateTimeOffset.UnixEpoch);
        public event EventHandler<KvmStateDto>? Changed { add { } remove { } }
    }
}
