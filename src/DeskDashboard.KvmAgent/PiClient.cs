using System.Net.Http.Headers;
using System.Net.Http.Json;
using DeskDashboard.Contracts;

namespace DeskDashboard.KvmAgent;

/// <summary>The Pi's HTTP API with the agent's token: reports (the fallback once the hub exists), toggle and state.</summary>
public sealed class PiClient : IReportSink, IDisposable
{
    private readonly HttpClient _http;

    public PiClient(AgentOptions options, HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri(options.DashboardUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(15);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"DeskDashboard-KvmAgent/{AgentCore.Version}");
    }

    /// <summary>The Pi's answer to the last report: its whole KVM state.</summary>
    public KvmStateDto? LastState { get; private set; }

    public async Task<bool> SendAsync(KvmReport report, CancellationToken ct)
    {
        var (ok, _, state) = await ReportAsync(report, ct);
        return ok;
    }

    /// <summary>Sends one report; returns the status line and the Pi's state on success (the CLI's <c>test</c>).</summary>
    public async Task<(bool Ok, string Status, KvmStateDto? State)> ReportAsync(KvmReport report, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync(KvmRoutes.Report.TrimStart('/'), report, ContractsJsonContext.Default.KvmReport, ct);
        var status = $"{(int)response.StatusCode} {response.ReasonPhrase}";
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            return (false, $"{status} {Detail(body)}".Trim(), null);
        }
        LastState = await response.Content.ReadFromJsonAsync(ContractsJsonContext.Default.KvmStateDto, ct);
        return (true, status, LastState);
    }

    /// <summary>Presses the KVM button through the Pi and waits for its confirmation (up to ~10 s).</summary>
    public async Task<SwitchResult?> ToggleAsync(CancellationToken ct)
    {
        using var response = await _http.PostAsync(KvmRoutes.Toggle.TrimStart('/'), null, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(ContractsJsonContext.Default.SwitchResult, ct);
    }

    /// <summary>The "detail" of a problem+json body, else the body itself (shortened).</summary>
    private static string Detail(string body)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("detail", out var d)) return d.GetString() ?? "";
        }
        catch (System.Text.Json.JsonException) { }
        return body.Length > 200 ? body[..200] : body;
    }

    public void Dispose() => _http.Dispose();
}
