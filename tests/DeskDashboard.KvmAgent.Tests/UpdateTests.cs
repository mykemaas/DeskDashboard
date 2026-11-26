using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Ui;
using DeskDashboard.KvmAgent.Updates;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kvmagent-update-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static readonly AgentOptions Options = new() { MachineId = "home", DashboardUrl = "http://pi.test", Token = "t0k" };

    /// <summary>The Pi: package/info and package, as the test sets them.</summary>
    private sealed class FakePi : HttpMessageHandler
    {
        public AgentPackageInfo? Info { get; set; }
        public byte[]? Zip { get; set; }
        public bool Down { get; set; }
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add($"{request.RequestUri!.AbsolutePath} {request.Headers.Authorization}");
            if (Down) throw new HttpRequestException("No route to host");
            var path = "/" + request.RequestUri.AbsolutePath.TrimStart('/');
            if (path == KvmRoutes.PackageInfo)
                return Task.FromResult(Info is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(Info, ContractsJsonContext.Default.AgentPackageInfo), Encoding.UTF8, "application/json") });
            if (path == KvmRoutes.Package && Zip is not null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static byte[] Package(byte[] exe)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var s = zip.CreateEntry("KvmAgent.exe").Open()) s.Write(exe);
            using (var s = zip.CreateEntry("README.txt").Open()) s.Write("readme"u8);
            using (var s = zip.CreateEntry("appsettings.json").Open()) s.Write("""{ "Agent": { "Token": "pi's copy" } }"""u8);
        }
        return ms.ToArray();
    }

    private static UpdateService Service(FakePi pi, bool installed = true) =>
        new(Options, handler: () => pi, currentVersion: "0.1.0+aaaaaaa", installedCopy: installed) { CurrentBuildTime = null };

    [Fact]
    public void A_different_build_is_an_update()
    {
        var built = new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
        Assert.True(UpdateService.IsUpdate("0.1.0+aaaaaaa", built, new AgentPackageInfo("0.1.0+bbbbbbbcccc", "x", built.AddHours(1))));
        Assert.False(UpdateService.IsUpdate("0.1.0+aaaaaaa", built, new AgentPackageInfo("0.1.0+bbbbbbbcccc", "x", built.AddHours(-1)))); // older: never a downgrade
        Assert.False(UpdateService.IsUpdate("0.1.0+aaaaaaa", built, new AgentPackageInfo("0.1.0+bbbbbbbcccc", "x")));                  // a package from before build times: older
        Assert.False(UpdateService.IsUpdate("0.1.0+aaaaaaa", built, new AgentPackageInfo("0.1.0+aaaaaaa1234", "x", built.AddHours(1))));
        Assert.False(UpdateService.IsUpdate("0.1.0+aaaaaaa", built, null));
    }

    [Fact]
    public async Task Check_offers_the_pis_version_with_the_agent_token()
    {
        var pi = new FakePi { Info = new AgentPackageInfo("0.2.0+bbbbbbbcccc", "x", DateTimeOffset.UnixEpoch) };
        using var service = Service(pi);
        var states = new List<UpdateState>();
        service.Changed += (_, s) => states.Add(s.State);

        var s = await service.CheckAsync();

        Assert.Equal(UpdateState.Available, s.State);
        Assert.Equal("0.2.0+bbbbbbb", s.Version);
        Assert.True(s.Available);
        Assert.Equal([UpdateState.Checking, UpdateState.Available], states);
        Assert.Equal($"{KvmRoutes.PackageInfo} Bearer t0k", pi.Asked.Single());
    }

    [Fact]
    public async Task Up_to_date_no_package_and_a_failed_check()
    {
        var pi = new FakePi { Info = new AgentPackageInfo("0.1.0+aaaaaaa999", "x", DateTimeOffset.UnixEpoch) };
        using var service = Service(pi);
        Assert.Equal(UpdateState.Idle, (await service.CheckAsync()).State);
        pi.Info = null;
        Assert.Equal("The panel has no agent package.", (await service.CheckAsync()).Message);

        pi.Info = new AgentPackageInfo("0.2.0+bbbbbbb", "x", DateTimeOffset.UnixEpoch);
        await service.CheckAsync();
        pi.Down = true;
        var s = await service.CheckAsync();
        Assert.Equal(UpdateState.Available, s.State); // an offer isn't withdrawn because the Pi blinked
        Assert.StartsWith("Couldn't ask the panel", s.Message);
    }

    [Fact]
    public async Task A_download_that_doesnt_match_the_hash_installs_nothing()
    {
        var pi = new FakePi { Info = new AgentPackageInfo("0.2.0+bbbbbbb", Convert.ToHexStringLower(SHA256.HashData("the real one"u8)), DateTimeOffset.UnixEpoch), Zip = Package("something else"u8.ToArray()) };
        using var service = Service(pi);
        await service.CheckAsync();

        Assert.False(await service.InstallAsync());

        Assert.Equal(UpdateState.Failed, service.Status.State);
        Assert.Contains("SHA-256", service.Status.Message);
        Assert.Equal("0.2.0+bbbbbbb", service.Status.Version); // still offered: try again
    }

    [Fact]
    public async Task A_matching_download_goes_on_to_start_the_installer()
    {
        var exe = "not really a program"u8.ToArray();
        var pi = new FakePi { Info = new AgentPackageInfo("0.2.0+bbbbbbb", Convert.ToHexStringLower(SHA256.HashData(exe)), DateTimeOffset.UnixEpoch), Zip = Package(exe) };
        using var service = Service(pi);
        await service.CheckAsync();

        // The hash matches, so it starts the "exe", which Windows refuses (it's text): the failure is the start, not the check.
        Assert.False(await service.InstallAsync());
        Assert.DoesNotContain("SHA-256", service.Status.Message);
        Assert.Contains(pi.Asked, a => a.StartsWith(KvmRoutes.Package + " ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_development_build_never_installs_itself()
    {
        var pi = new FakePi { Info = new AgentPackageInfo("0.2.0+bbbbbbb", "x", DateTimeOffset.UnixEpoch), Zip = Package([1]) };
        using var service = Service(pi, installed: false);
        var s = await service.CheckAsync();
        Assert.Equal(UpdateState.Available, s.State);
        Assert.Contains("isn't the installed agent", s.Message);
        Assert.False(await service.InstallAsync());
        Assert.DoesNotContain(pi.Asked, a => a.StartsWith(KvmRoutes.Package + " ", StringComparison.Ordinal));
    }

    [Fact]
    public void Extracting_keeps_this_pcs_settings_out()
    {
        var zip = Path.Combine(_dir, "p.zip");
        File.WriteAllBytes(zip, Package([1, 2, 3]));
        var exe = UpdateService.Extract(zip, _dir);
        Assert.True(File.Exists(exe));
        Assert.True(File.Exists(Path.Combine(_dir, "README.txt")));
        Assert.False(File.Exists(Path.Combine(_dir, "appsettings.json")));
    }

    [Fact]
    public void The_installers_note_is_said_once()
    {
        var note = Path.Combine(_dir, "update-result.txt");
        UpdateResult.Write(true, "0.2.0+bbbbbbb", note);
        Assert.Equal((true, "0.2.0+bbbbbbb"), UpdateResult.Take(note));
        Assert.Null(UpdateResult.Take(note));
        UpdateResult.Write(false, "Access denied.", note);
        Assert.Equal((false, "Access denied."), UpdateResult.Take(note));
    }

    [Fact]
    public void A_notification_isnt_repeated_within_ten_minutes()
    {
        var time = new FakeTimeProvider();
        var gate = new NotificationGate(time);
        var unreachable = new Notice(NoticeKind.PanelUnreachable, "Can't reach the panel", "");
        Assert.True(gate.Allow(unreachable));
        Assert.False(gate.Allow(unreachable));
        Assert.True(gate.Allow(new Notice(NoticeKind.UpdateReady, "Update", "", Key: "0.2.0")));
        Assert.True(gate.Allow(new Notice(NoticeKind.UpdateReady, "Update", "", Key: "0.3.0"))); // another version is news
        time.Advance(TimeSpan.FromMinutes(10));
        Assert.True(gate.Allow(unreachable));
    }
}
