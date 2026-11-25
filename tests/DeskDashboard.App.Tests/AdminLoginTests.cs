using System.Net;
using DeskDashboard.Admin;
using DeskDashboard.Core.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeskDashboard.App.Tests;

/// <summary>The admin login is rate-limited: 5 attempts per minute per address (plan/10 § Security; Phase 7.5).</summary>
public sealed class AdminLoginTests : IAsyncLifetime
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "dd-login-" + Guid.NewGuid().ToString("N"));
    private WebApplication _app = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.Configure<StorageOptions>(o => o.DataDir = _dataDir);
        builder.Services.AddSingleton<SettingsStore>();
        builder.Services.AddDeskDashAdmin();
        _app = builder.Build();
        _app.UseDeskDashAdmin();
        // Only the account endpoints: MapDeskDashAdmin also maps static assets, which need the build manifest.
        _app.MapAdminAccount();
        await _app.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        if (Directory.Exists(_dataDir)) Directory.Delete(_dataDir, recursive: true);
    }

    [Fact]
    public async Task The_sixth_login_attempt_in_a_minute_is_refused()
    {
        var client = _app.GetTestClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++)
        {
            using var form = new FormUrlEncodedContent([new("password", "wrong-password")]);
            using var response = await client.PostAsync("/account/login", form);
            statuses.Add(response.StatusCode);
        }
        Assert.All(statuses.Take(5), s => Assert.NotEqual(HttpStatusCode.TooManyRequests, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[5]);
    }
}
