using System.Windows.Forms;
using DeskDashboard.Contracts;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class HotkeyAndTrayTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Win+K", Hotkey.ModControl | Hotkey.ModAlt | Hotkey.ModWin, Keys.K)]
    [InlineData("ctrl + shift + F12", Hotkey.ModControl | Hotkey.ModShift, Keys.F12)]
    [InlineData("Alt+1", Hotkey.ModAlt, Keys.D1)]
    [InlineData("Control+Windows+Space", Hotkey.ModControl | Hotkey.ModWin, Keys.Space)]
    public void Parses_hotkeys(string text, uint mods, Keys key) =>
        Assert.Equal(new Hotkey(mods, key), Hotkey.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("K")]                 // no modifier: would steal K from every app
    [InlineData("Ctrl+Alt")]          // no key
    [InlineData("Ctrl+K+L")]          // two keys
    [InlineData("Ctrl+Banana")]
    public void Rejects_bad_hotkeys(string text) => Assert.Null(Hotkey.Parse(text));

    private static KvmStateDto State(string? selected, SelectionConfidence c) => new(selected, c, null,
    [
        new MachineStateDto("home", "Home", "", 1, true, MachinePowerState.Awake, selected == "home", selected == "home", null, null, null, AgentConnection.Hub),
        new MachineStateDto("work", "Work", "", 2, true, MachinePowerState.Awake, selected == "work", selected == "work", null, null, null, AgentConnection.Hub),
    ], DateTimeOffset.UtcNow);

    [Fact]
    public void Tray_shows_this_PC_selected()
    {
        var (state, tip) = TrayStatus.From("home", State("home", SelectionConfidence.Confirmed), reachable: true);
        Assert.Equal(TrayState.Selected, state);
        Assert.Contains("Home (this PC)", tip);
    }

    [Fact]
    public void Tray_shows_the_other_PC_selected_including_inferred()
    {
        Assert.Equal(TrayState.NotSelected, TrayStatus.From("home", State("work", SelectionConfidence.Inferred), true).State);
    }

    [Fact]
    public void Tray_shows_unknown_and_unreachable()
    {
        Assert.Equal(TrayState.Unknown, TrayStatus.From("home", State("home", SelectionConfidence.Unknown), true).State);
        Assert.Equal(TrayState.PiUnreachable, TrayStatus.From("home", State("home", SelectionConfidence.Confirmed), false).State);
        Assert.Equal(TrayState.PiUnreachable, TrayStatus.From("home", null, true).State);
    }
}
