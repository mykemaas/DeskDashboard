using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DeskDashboard.App.Kvm;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Kvm;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeskDashboard.App.Tests;

/// <summary>The agent package endpoints for self-update (Phase 8.1): agent token only; each PC gets its own config.</summary>
public sealed class AgentPackageApiTests : IAsyncLifetime
{
    private const string HomeToken = "home-token-0123456789", WorkToken = "work-token-0123456789";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dd-pkg-" + Guid.NewGuid().ToString("N"));
    private WebApplication _app = null!;

    public async ValueTask InitializeAsync()
    {
        var agent = Directory.CreateDirectory(Path.Combine(_root, "agent")).FullName;
        await File.WriteAllTextAsync(Path.Combine(agent, "KvmAgent.exe"), "pretend exe");
        await File.WriteAllTextAsync(Path.Combine(agent, "README.txt"), "readme");
        await File.WriteAllTextAsync(Path.Combine(agent, "ddstatus.exe"), "relay");
        await File.WriteAllTextAsync(Path.Combine(agent, "version.txt"), "0.2.0+abc1234\n2026-11-25 17:00");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = _root });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kvm:Machines:0:Id"] = "home", ["Kvm:Machines:0:DisplayName"] = "Home", ["Kvm:Machines:0:Port"] = "1", ["Kvm:Machines:0:Token"] = HomeToken,
            ["Kvm:Machines:1:Id"] = "work", ["Kvm:Machines:1:DisplayName"] = "Work", ["Kvm:Machines:1:Port"] = "2", ["Kvm:Machines:1:Token"] = WorkToken,
        });
        builder.Services.AddOptions<KvmOptions>().Bind(builder.Configuration.GetSection(KvmOptions.SectionName));
        builder.Services.AddSingleton<DeskDashboard.Admin.Kvm.AgentPackage>();
        builder.Services.AddSingleton<ISystemStatus, FixedStatus>();
        // What MapKvmApi's other endpoints need (as in KvmApiTests).
        builder.Services.AddSingleton<KvmStateService>();
        builder.Services.AddSingleton<IKvmState>(sp => sp.GetRequiredService<KvmStateService>());
        builder.Services.AddSingleton<IKvmSwitchDriver>(_ => new FakeKvmSwitchDriver());
        builder.Services.AddSingleton<IKvmSwitch, KvmSwitchService>();
        builder.Services.AddSingleton<DeskDashboard.Core.PcControl.PcControlState>();
        builder.Services.AddSingleton<AgentConnections>();
        builder.Services.AddSingleton<DeskDashboard.Core.ContextPanels.ContextPanelState>();
        builder.Services.AddSingleton<DeskDashboard.Core.Integrations.SlackState>();
        builder.Services.AddSingleton<DeskDashboard.Core.Integrations.ClaudeUsageState>();
        builder.Services.AddSingleton<DeskDashboard.Core.PcControl.IPcControl>(sp => new PcControlService(
            sp.GetRequiredService<Microsoft.AspNetCore.SignalR.IHubContext<AgentHub, IAgentClient>>(), sp.GetRequiredService<AgentConnections>(),
            sp.GetRequiredService<IKvmState>(), sp.GetRequiredService<DeskDashboard.Core.PcControl.PcControlState>(),
            sp.GetRequiredService<ILogger<PcControlService>>()));
        builder.Services.AddAuthentication(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        builder.Services.AddAuthorization();
        builder.Services.AddKvmApi();
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapKvmApi();
        await _app.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private HttpClient Client(string? token)
    {
        var c = _app.GetTestClient();
        if (token is not null) c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    [Fact]
    public async Task Info_gives_the_version_and_the_exe_hash()
    {
        var info = await Client(WorkToken).GetFromJsonAsync<AgentPackageInfo>(KvmRoutes.PackageInfo);
        Assert.Equal("0.2.0+abc1234", info!.Version);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("pretend exe"u8.ToArray())), info.ExeSha256);
    }

    [Fact]
    public async Task Each_PC_downloads_its_own_package()
    {
        using var response = await Client(WorkToken).GetAsync(KvmRoutes.Package);
        response.EnsureSuccessStatusCode();
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync());
        Assert.Contains(zip.Entries, e => e.Name == "KvmAgent.exe");
        using var config = new StreamReader(zip.GetEntry("appsettings.json")!.Open());
        var text = await config.ReadToEndAsync();
        Assert.Contains("\"work\"", text);
        Assert.Contains(WorkToken, text);
        Assert.DoesNotContain(HomeToken, text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    public async Task Without_an_agent_token_both_are_refused(string? token)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(token).GetAsync(KvmRoutes.PackageInfo)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(token).GetAsync(KvmRoutes.Package)).StatusCode);
    }

    private sealed class FixedStatus : ISystemStatus
    {
        public SystemSnapshot Read() => new("deskdash", "192.168.1.132", "1.0", TimeSpan.Zero, null, null, null, null, true);
    }
}
