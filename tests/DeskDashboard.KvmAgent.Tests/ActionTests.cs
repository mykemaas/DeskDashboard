using System.Text.Json;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Audio;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class ActionTests
{
    private static (AgentAction? Action, string? Error) Parse(string json) => AgentAction.Parse(JsonDocument.Parse(json).RootElement);

    [Theory]
    [InlineData("""{ "Keys": "Alt+A" }""", ActionKind.Keys, "Alt+A")]
    [InlineData("""{ "Text": "gg wp" }""", ActionKind.Text, "gg wp")]
    [InlineData("""{ "Chat": "TerribleTerribleDamage" }""", ActionKind.Chat, "TerribleTerribleDamage")]
    [InlineData("""{ "Launch": "vscode" }""", ActionKind.Launch, "vscode")]
    [InlineData("""{ "Url": "https://example.com" }""", ActionKind.Url, "https://example.com")]
    [InlineData("""{ "Volume": 40 }""", ActionKind.Volume, "40")]
    [InlineData("""{ "Volume": "+5" }""", ActionKind.Volume, "+5")]
    [InlineData("""{ "mute": "toggle" }""", ActionKind.Mute, "toggle")]
    public void Parses_each_type(string json, ActionKind kind, string value)
    {
        var (action, error) = Parse(json);
        Assert.Null(error);
        Assert.Equal(kind, action!.Kind);
        Assert.Equal(value, action.Value);
    }

    [Fact]
    public void Parses_options_and_multi()
    {
        var (action, _) = Parse("""{ "Multi": [ { "Keys": "4, V", "DelayMs": 50, "UseScanCodes": true }, { "Chat": "x", "CharDelayMs": 20 } ], "DelayMs": 100 }""");

        Assert.Equal(ActionKind.Multi, action!.Kind);
        Assert.Equal(100, action.Options.DelayMs);
        Assert.Equal(50, action.Steps[0].Options.DelayMs);
        Assert.True(action.Steps[0].Options.UseScanCodes);
        Assert.Equal(20, action.Steps[1].Options.CharDelayMs);
    }

    [Theory]
    [InlineData("""{ "DelayMs": 5 }""", "No action type")]
    [InlineData("""{ "Keys": "A", "Text": "b" }""", "one type")]
    [InlineData("""{ "Keys": "Ctrl+Banana" }""", "Can't read the keys")]
    [InlineData("""{ "Volume": 140 }""", "Volume is")]
    [InlineData("""{ "Mute": "loud" }""", "Mute is")]
    [InlineData("""{ "Url": "not a url" }""", "absolute")]
    [InlineData("""{ "Multi": [] }""", "Multi takes")]
    [InlineData("""{ "Multi": [ { "Multi": [ { "Keys": "A" } ] } ] }""", "another Multi")]
    [InlineData("""[ "Keys" ]""", "must be an object")]
    public void Explains_bad_actions(string json, string expected)
    {
        var (action, error) = Parse(json);
        Assert.Null(action);
        Assert.Contains(expected, error);
    }

    [Fact]
    public void Key_chords_and_sequences()
    {
        var chord = KeyChord.Parse("Ctrl+Shift+M")!;
        Assert.Equal([(ushort)0x11, (ushort)0x10], chord.Modifiers);
        Assert.Equal((ushort)Keys.M, chord.Key);
        Assert.Equal((ushort)Keys.D4, KeyChord.Parse("4")!.Key);
        Assert.Equal((ushort)Keys.Return, KeyChord.Parse("Enter")!.Key);
        Assert.Equal(3, KeyChord.ParseSequence("4, V, Ctrl+S")!.Count);
        Assert.Null(KeyChord.ParseSequence("4, , Nope"));
    }

    // ---- Runner ---------------------------------------------------------------------------------------------

    private sealed class Fakes : ILauncherRunner, IInputSender, IUrlOpener
    {
        public List<string> Log { get; } = [];
        public CommandResult LaunchResult { get; set; } = CommandResult.Done;

        public Task<CommandResult> LaunchAsync(string launcherId, CancellationToken ct) { Log.Add($"launch {launcherId}"); return Task.FromResult(LaunchResult); }
        public void SendChord(KeyChord chord, bool scanCodes) => Log.Add($"chord {string.Join("+", chord.Modifiers.Select(m => $"{m:X2}"))}{(chord.Modifiers.Count > 0 ? "+" : "")}{chord.Key:X2}{(scanCodes ? " sc" : "")}");
        public Task TypeAsync(string text, int charDelayMs, bool scanCodes, CancellationToken ct) { Log.Add($"type {text} {charDelayMs}"); return Task.CompletedTask; }
        public CommandResult Open(string url) { Log.Add($"url {url}"); return CommandResult.Done; }
    }

    private static (ActionRunner Runner, Fakes Fakes) Runner(AudioService? audio = null)
    {
        var f = new Fakes();
        return (new ActionRunner(f, f, f, audio), f);
    }

    [Fact]
    public async Task Keys_send_each_chord_in_order()
    {
        var (runner, f) = Runner();
        var r = await runner.RunAsync(Parse("""{ "Keys": "4, Ctrl+S", "UseScanCodes": true }""").Action!);

        Assert.True(r.Ok);
        Assert.Equal(["chord 34 sc", "chord 11+53 sc"], f.Log);
    }

    [Fact]
    public async Task Chat_is_enter_text_enter()
    {
        var (runner, f) = Runner();
        await runner.RunAsync(Parse("""{ "Chat": "HanShotFirst", "OpenDelayMs": 0 }""").Action!);

        Assert.Equal(["chord 0D", "type HanShotFirst 10", "chord 0D"], f.Log);
    }

    [Fact]
    public async Task Multi_runs_in_order_and_stops_at_the_first_failure()
    {
        var (runner, f) = Runner();
        f.LaunchResult = new CommandResult(CommandOutcome.NotFound, "nope");
        var r = await runner.RunAsync(Parse("""{ "Multi": [ { "Url": "https://a.example" }, { "Launch": "x" }, { "Text": "never" } ] }""").Action!);

        Assert.Equal(CommandOutcome.NotFound, r.Outcome);
        Assert.Equal(["url https://a.example", "launch x"], f.Log);
    }

    [Fact]
    public async Task Volume_and_mute_without_audio_fail_clearly()
    {
        var (runner, _) = Runner(audio: null);
        var r = await runner.RunAsync(Parse("""{ "Mute": "toggle" }""").Action!);

        Assert.Equal(CommandOutcome.Failed, r.Outcome);
        Assert.Contains("audio", r.Message);
    }
}
