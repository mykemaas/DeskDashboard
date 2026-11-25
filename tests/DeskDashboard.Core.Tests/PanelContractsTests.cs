using System.Text.Json;
using DeskDashboard.Contracts;

namespace DeskDashboard.Core.Tests;

public sealed class PanelContractsTests
{
    internal static PanelProfileDto Zoom() => new("zoom-meeting", "Zoom",
    [
        new PanelGroupDto("",
        [
            new PanelButtonDto("mute", "Mute", "mic-off"),
            new PanelButtonDto("leave", "Leave", "phone-off", Confirm: true, Style: PanelButtonStyle.Danger),
        ]),
    ]);

    [Fact]
    public void Active_profile_round_trips_with_string_enums()
    {
        var json = JsonSerializer.Serialize(new ActiveProfileDto(Zoom()), ContractsJsonContext.Default.ActiveProfileDto);
        var back = JsonSerializer.Deserialize(json, ContractsJsonContext.Default.ActiveProfileDto)!;

        Assert.Contains("\"style\":\"Danger\"", json);
        Assert.Equal("zoom-meeting", back.Profile!.Id);
        Assert.Equal(Zoom().AllButtons, back.Profile.AllButtons);
        Assert.Null(back.Validate());
    }

    [Fact]
    public void No_profile_round_trips()
    {
        var json = JsonSerializer.Serialize(ActiveProfileDto.None, ContractsJsonContext.Default.ActiveProfileDto);
        Assert.Null(JsonSerializer.Deserialize(json, ContractsJsonContext.Default.ActiveProfileDto)!.Profile);
    }

    [Fact]
    public void New_outcomes_serialise_by_name()
    {
        var json = JsonSerializer.Serialize(new CommandResult(CommandOutcome.NotForeground, "Zoom isn't in front."), ContractsJsonContext.Default.CommandResult);
        Assert.Contains("\"outcome\":\"NotForeground\"", json);
    }

    [Theory]
    [InlineData("bad id", "Mute", null, "id")]
    [InlineData("mute", "", null, "label")]
    [InlineData("mute", "Mute", "png:nothex", "icon")]
    public void Bad_buttons_are_rejected(string id, string label, string? icon, string expected)
    {
        var profile = new PanelProfileDto("p", "P", [new PanelGroupDto("", [new PanelButtonDto(id, label, icon)])]);
        Assert.Contains(expected, profile.Validate(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Duplicate_button_ids_across_groups_are_rejected()
    {
        var profile = new PanelProfileDto("p", "P",
        [
            new PanelGroupDto("A", [new PanelButtonDto("x", "X", null)]),
            new PanelGroupDto("B", [new PanelButtonDto("X", "X again", null)]),
        ]);
        Assert.Contains("Duplicate", profile.Validate());
    }

    [Fact]
    public void Several_groups_need_names()
    {
        var profile = new PanelProfileDto("p", "P",
        [
            new PanelGroupDto("A", [new PanelButtonDto("x", "X", null)]),
            new PanelGroupDto("", [new PanelButtonDto("y", "Y", "png:0123456789abcdef")]),
        ]);
        Assert.Contains("name", profile.Validate());
    }
}
