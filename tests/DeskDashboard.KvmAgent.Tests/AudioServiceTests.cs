using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Audio;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class AudioServiceTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 15, 0, 0, TimeSpan.Zero));
    private readonly FakeEndpoint _endpoint = new();
    private readonly List<AudioStateDto> _pushed = [];
    private readonly AudioService _audio;

    public AudioServiceTests() =>
        _audio = new AudioService(_endpoint, s => { lock (_pushed) _pushed.Add(s); return Task.CompletedTask; }, _time);

    public void Dispose() => _audio.Dispose();

    private List<AudioStateDto> Pushed { get { lock (_pushed) return [.. _pushed]; } }

    private async Task Settle()
    {
        for (var i = 0; i < 5; i++) { _time.Advance(TimeSpan.FromMilliseconds(50)); await Task.Delay(5); }
    }

    [Fact]
    public async Task Commands_set_step_clamp_and_toggle()
    {
        Assert.True((await _audio.SetVolumeAsync(42)).Ok);
        Assert.Equal(42, _endpoint.Volume);

        await _audio.StepVolumeAsync(5);
        Assert.Equal(47, _endpoint.Volume);
        await _audio.StepVolumeAsync(100);
        Assert.Equal(100, _endpoint.Volume);
        await _audio.SetVolumeAsync(-20);
        Assert.Equal(0, _endpoint.Volume);

        await _audio.ToggleMuteAsync();
        Assert.True(_endpoint.Muted);
        await _audio.SetMuteAsync(false);
        Assert.False(_endpoint.Muted);
    }

    [Fact]
    public async Task Endpoint_errors_become_failed_results()
    {
        _endpoint.Throw = true;
        var r = await _audio.SetVolumeAsync(10);

        Assert.Equal(CommandOutcome.Failed, r.Outcome);
        Assert.Contains("device", r.Message);
    }

    [Fact]
    public async Task A_burst_of_changes_is_pushed_at_most_every_100_ms_ending_with_the_latest()
    {
        await _audio.PushNowAsync(force: true); // the connect push
        for (var v = 1; v <= 20; v++) _endpoint.ChangeOnThePc(v); // a held volume key
        await Settle();

        var pushed = Pushed;
        Assert.InRange(pushed.Count, 2, 3);
        Assert.Equal(20, pushed[^1].Volume);
    }

    [Fact]
    public async Task Unchanged_state_is_not_pushed_again_unless_forced()
    {
        await _audio.PushNowAsync(force: true);
        await _audio.PushNowAsync();
        Assert.Single(Pushed);

        await _audio.PushNowAsync(force: true);
        Assert.Equal(2, Pushed.Count);
    }

    private sealed class FakeEndpoint : IAudioEndpoint
    {
        public int Volume { get; private set; } = 30;
        public bool Muted { get; private set; }
        public bool Throw { get; set; }
        public event EventHandler? Changed;

        public AudioStateDto Read() => new(Volume, Muted, "Speakers");

        public void SetVolume(int percent)
        {
            if (Throw) throw new InvalidOperationException("No audio output device.");
            Volume = percent;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void SetMute(bool muted)
        {
            Muted = muted;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void ChangeOnThePc(int volume)
        {
            Volume = volume;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
