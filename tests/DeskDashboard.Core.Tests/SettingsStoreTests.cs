using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using DeskDashboard.Core.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.Tests;

public sealed class LocationSettings
{
    [Required]
    public string Name { get; set; } = "";

    [Range(-90, 90)]
    public double Latitude { get; set; }

    [Range(-180, 180)]
    public double Longitude { get; set; }
}

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dd-settings-" + Guid.NewGuid().ToString("N"));

    private SettingsStore Store() =>
        new(Options.Create(new StorageOptions { DataDir = _dir }), NullLogger<SettingsStore>.Instance);

    [Fact]
    public async Task Import_replaces_everything_but_keeps_a_section_the_file_lacks()
    {
        var store = Store();
        await store.SaveSectionAsync("Admin", new Dictionary<string, string> { ["PasswordHash"] = "hash" });
        await store.SaveSectionAsync("Weather:Units", "imperial");

        await store.ReplaceAllAsync(new JsonObject { ["Weather"] = new JsonObject { ["Units"] = "metric" } }, keepSection: "Admin");

        var json = await store.ReadAsync();
        Assert.Equal("metric", (string?)json["Weather"]?["Units"]);
        Assert.Equal("hash", (string?)json["Admin"]?["PasswordHash"]); // not locked out
        Assert.True(File.Exists(store.BackupPath));
    }

    [Fact]
    public async Task Import_with_its_own_section_uses_it()
    {
        var store = Store();
        await store.SaveSectionAsync("Admin", new Dictionary<string, string> { ["PasswordHash"] = "old" });
        await store.ReplaceAllAsync(new JsonObject { ["Admin"] = new JsonObject { ["PasswordHash"] = "restored" } }, keepSection: "Admin");
        Assert.Equal("restored", (string?)(await store.ReadAsync())["Admin"]?["PasswordHash"]);
    }

    [Fact]
    public async Task Creates_the_file_and_nested_sections()
    {
        var store = Store();
        var result = await store.SaveSectionAsync("Weather:Locations:desk", new LocationSettings { Name = "Home", Latitude = 40.1, Longitude = -75.2 });

        Assert.True(result.Saved);
        var json = await store.ReadAsync();
        Assert.Equal("Home", (string?)json["Weather"]?["Locations"]?["desk"]?["Name"]);
        Assert.False(File.Exists(store.BackupPath)); // nothing to back up the first time
    }

    [Fact]
    public async Task Keeps_other_sections_and_backs_up_the_previous_file()
    {
        var store = Store();
        await store.SaveSectionAsync("Clock", new { Format24h = true });
        await store.SaveSectionAsync("Weather:Locations:desk", new LocationSettings { Name = "Home" });

        var json = await store.ReadAsync();
        Assert.True((bool?)json["Clock"]?["Format24h"]);
        Assert.NotNull(json["Weather"]);
        var backup = JsonNode.Parse(await File.ReadAllTextAsync(store.BackupPath))!;
        Assert.Null(backup["Weather"]); // the copy from before the second save
        Assert.True((bool?)backup["Clock"]?["Format24h"]);
    }

    [Fact]
    public async Task Invalid_settings_write_nothing()
    {
        var store = Store();
        var result = await store.SaveSectionAsync("Weather:Locations:desk", new LocationSettings { Name = "", Latitude = 123 });

        Assert.False(result.Saved);
        Assert.Equal(2, result.Errors.Count);
        Assert.False(File.Exists(store.Path));
    }

    [Fact]
    public async Task Leaves_no_temp_files_behind()
    {
        var store = Store();
        for (int i = 0; i < 5; i++)
            await store.SaveSectionAsync("Counter", new { Value = i });
        Assert.Equal(["settings.json", "settings.json.bak"], Directory.GetFiles(_dir).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Concurrent_saves_are_all_applied()
    {
        var store = Store();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => store.SaveSectionAsync($"S{i}", new { Value = i })));
        var json = await store.ReadAsync();
        Assert.All(Enumerable.Range(0, 10), i => Assert.Equal(i, (int?)json[$"S{i}"]?["Value"]));
    }

    [Fact]
    public async Task Configuration_reloads_after_a_save()
    {
        var store = Store();
        await store.SaveSectionAsync("Clock", new { Format24h = false });

        using var provider = new PhysicalFileProvider(_dir);
        var config = new ConfigurationBuilder()
            .AddJsonFile(provider, StorageOptions.SettingsFileName, optional: true, reloadOnChange: true)
            .Build();
        Assert.Equal("False", config["Clock:Format24h"]);

        var reloaded = new TaskCompletionSource();
        using var _ = Microsoft.Extensions.Primitives.ChangeToken.OnChange(config.GetReloadToken, () => reloaded.TrySetResult());
        await store.SaveSectionAsync("Clock", new { Format24h = true });

        await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        // The reload runs after a short debounce; give it a moment to finish reading the file.
        for (int i = 0; i < 50 && config["Clock:Format24h"] != "True"; i++)
            await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal("True", config["Clock:Format24h"]);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}
