using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Integrations;

/// <summary>One <c>claude_code.api_request</c> event: its cost, session and time. Nothing else is kept.</summary>
public sealed record ApiRequestCost(decimal CostUsd, string? SessionKey, string? Model, DateTimeOffset At);

/// <summary>
/// Reads OTLP/HTTP JSON log exports (plan/13-claude-code-usage.md § OpenTelemetry) for Claude Code's
/// <c>claude_code.api_request</c> events. Only cost, session (hashed), model and time are taken; attributes such as
/// <c>user.email</c> and any prompt text are ignored.
/// </summary>
public static class OtlpLogs
{
    public static IReadOnlyList<ApiRequestCost> Parse(ReadOnlySpan<byte> json)
    {
        var list = new List<ApiRequestCost>();
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            foreach (var rl in Array(doc.RootElement, "resourceLogs"))
            foreach (var sl in Array(rl, "scopeLogs"))
            foreach (var rec in Array(sl, "logRecords"))
            {
                var attrs = new Dictionary<string, JsonElement>();
                foreach (var a in Array(rec, "attributes"))
                    if (a.TryGetProperty("key", out var k) && a.TryGetProperty("value", out var v)) attrs[k.GetString() ?? ""] = v;
                var body = rec.TryGetProperty("body", out var b) ? Value(b) : null;
                var name = attrs.TryGetValue("event.name", out var en) ? Value(en) : null;
                if (body != "claude_code.api_request" && name is not ("api_request" or "claude_code.api_request")) continue;
                if (!attrs.TryGetValue("cost_usd", out var c) || !decimal.TryParse(Value(c), NumberStyles.Float, CultureInfo.InvariantCulture, out var cost)) continue;
                var session = attrs.TryGetValue("session.id", out var s) && Value(s) is { Length: > 0 } sid ? StatusReading.Key(sid) : null;
                var model = attrs.TryGetValue("model", out var m) ? Value(m) : null;
                var at = rec.TryGetProperty("timeUnixNano", out var t) && long.TryParse(Value(t), out var ns) && ns > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ns / 1_000_000) : DateTimeOffset.UtcNow;
                list.Add(new ApiRequestCost(cost, session, model, at));
            }
        }
        catch (JsonException) { }
        return list;
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    /// <summary>An OTLP AnyValue (stringValue, doubleValue, intValue as a string, boolValue) as text.</summary>
    private static string? Value(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
        foreach (var p in v.EnumerateObject())
            return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText();
        return null;
    }
}

/// <summary>
/// A minimal OTLP/HTTP receiver on 127.0.0.1:4318 (localhost only): answers every POST with 200 and hands
/// <c>/v1/logs</c> bodies to <see cref="OtlpLogs"/>. Handles Content-Length, chunked and gzip bodies.
/// </summary>
public sealed class OtlpReceiver(Action<IReadOnlyList<ApiRequestCost>> received, int port = 4318, ILogger? logger = null) : IDisposable
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;

    /// <summary>Why it isn't listening (the port is taken), or null.</summary>
    public string? Problem { get; private set; }

    public int Port => (_listener?.LocalEndpoint as IPEndPoint)?.Port ?? port;

    public void Start()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            _ = Task.Run(AcceptLoopAsync);
        }
        catch (SocketException ex)
        {
            Problem = $"Can't listen on 127.0.0.1:{port} ({ex.SocketErrorCode}); another OpenTelemetry collector may be using it.";
            _logger.LogWarning("{Problem}", Problem);
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception) { return; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            client.ReceiveTimeout = 5000;
            var stream = client.GetStream();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var (path, headers, body) = await ReadRequestAsync(stream, cts.Token);
            var reply = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
            await stream.WriteAsync(reply, cts.Token);
            if (path.StartsWith("/v1/logs", StringComparison.Ordinal) && body.Length > 0)
            {
                if (headers.TryGetValue("content-encoding", out var enc) && enc.Contains("gzip", StringComparison.OrdinalIgnoreCase))
                {
                    using var gz = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
                    using var ms = new MemoryStream();
                    await gz.CopyToAsync(ms, cts.Token);
                    body = ms.ToArray();
                }
                var costs = OtlpLogs.Parse(body);
                if (costs.Count > 0) received(costs);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug("OTLP request: {Error}", ex.Message);
        }
    }

    internal static async Task<(string Path, Dictionary<string, string> Headers, byte[] Body)> ReadRequestAsync(Stream s, CancellationToken ct)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (!(head.Count >= 4 && head[^4] == '\r' && head[^3] == '\n' && head[^2] == '\r' && head[^1] == '\n'))
        {
            if (await s.ReadAsync(one, ct) == 0 || head.Count > 64 * 1024) throw new IOException("Bad request head.");
            head.Add(one[0]);
        }
        var lines = Encoding.ASCII.GetString([.. head]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var path = lines[0].Split(' ') is { Length: >= 2 } parts ? parts[1] : "/";
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines.Skip(1))
            if (l.IndexOf(':') is var i and > 0) headers[l[..i].Trim()] = l[(i + 1)..].Trim();

        using var body = new MemoryStream();
        if (headers.TryGetValue("transfer-encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            while (true)
            {
                var size = Convert.ToInt32((await ReadLineAsync(s, ct)).Split(';')[0].Trim(), 16);
                if (size == 0) { await ReadLineAsync(s, ct); break; }
                await CopyExactlyAsync(s, body, size, ct);
                await ReadLineAsync(s, ct);
            }
        }
        else if (headers.TryGetValue("content-length", out var cl) && int.TryParse(cl, out var len) && len is > 0 and <= 16 * 1024 * 1024)
        {
            await CopyExactlyAsync(s, body, len, ct);
        }
        return (path, headers, body.ToArray());
    }

    private static async Task<string> ReadLineAsync(Stream s, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var one = new byte[1];
        while (await s.ReadAsync(one, ct) > 0)
        {
            if (one[0] == '\n') break;
            if (one[0] != '\r') sb.Append((char)one[0]);
        }
        return sb.ToString();
    }

    private static async Task CopyExactlyAsync(Stream from, Stream to, int count, CancellationToken ct)
    {
        var buf = new byte[Math.Min(count, 81920)];
        while (count > 0)
        {
            var n = await from.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, count)), ct);
            if (n == 0) throw new IOException("The body ended early.");
            await to.WriteAsync(buf.AsMemory(0, n), ct);
            count -= n;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Stop();
    }
}
