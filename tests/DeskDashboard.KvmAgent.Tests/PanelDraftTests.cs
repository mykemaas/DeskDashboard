using System.Text.Json.Nodes;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Panels;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class PanelDraftTests
{
    private static PanelButton B(string id, string keys = "Alt+A") => new() { Id = id, Label = id.ToUpperInvariant(), Action = new JsonObject { ["Keys"] = keys } };

    private static PanelProfile Zoom() => new()
    {
        Id = "zoom", Name = "Zoom", Match = new PanelMatch { Process = "Zoom.exe", Mode = MatchMode.WindowExists, MicInUse = true }, Priority = 80,
        Buttons = [B("mute"), B("video", "Alt+V"), B("leave", "Alt+Q")],
    };

    private static string Ids(PanelProfile p) => string.Join(" ", PanelDraft.Buttons(p).Select(x => (x.Group.Length > 0 ? x.Group + ":" : "") + x.Button.Id));

    [Fact]
    public void Editing_never_touches_the_saved_copy_and_dirty_follows_the_json()
    {
        var saved = Zoom();
        var d = new PanelDraft([saved]);
        Assert.False(d.Dirty);
        d.UpdateButton("zoom", "mute", (g, b) => (g, b with { Label = "Mic" }));
        Assert.True(d.Dirty);
        Assert.Equal("MUTE", saved.Buttons![0].Label);
        Assert.Equal(["Zoom › Mic"], d.Changes());
        d.UpdateButton("zoom", "mute", (g, b) => (g, b with { Label = "MUTE" }));
        Assert.False(d.Dirty); // back to what was saved
    }

    [Fact]
    public void Buttons_move_before_another_and_take_its_tab()
    {
        var d = new PanelDraft([Zoom()]);
        d.MoveButton("zoom", "leave", "mute");
        Assert.Equal("leave mute video", Ids(d.Items[0]));
        d.MoveButtonBy("zoom", "mute", 1);
        Assert.Equal("leave video mute", Ids(d.Items[0]));
        d.MoveButton("zoom", "leave", null);
        Assert.Equal("video mute leave", Ids(d.Items[0]));
        Assert.Contains("Zoom › button order", d.Changes());
    }

    [Fact]
    public void Giving_a_button_a_tab_makes_tabs_and_clearing_them_goes_back()
    {
        var d = new PanelDraft([Zoom()]);
        d.UpdateButton("zoom", "leave", (_, b) => ("Call", b));
        var p = d.Items[0];
        Assert.Null(p.Buttons);
        Assert.Equal(["Call"], PanelDraft.Tabs(p));
        Assert.Equal("Call:mute Call:video Call:leave", Ids(p)); // untabbed buttons join the first tab
        d.UpdateButton("zoom", "mute", (_, b) => ("Media", b));
        Assert.Equal(["Media", "Call"], PanelDraft.Tabs(d.Items[0])); // in the order the buttons come
        d.UpdateButton("zoom", "mute", (_, b) => ("", b));
        Assert.Equal("Call", PanelDraft.Buttons(d.Items[0])[0].Group); // no tab inside a tabbed panel: it joins the first
        d.ClearTabs("zoom");
        Assert.NotNull(d.Items[0].Buttons);
        Assert.Null(d.Items[0].Groups);
    }

    [Fact]
    public void Add_duplicate_and_remove_buttons_with_fresh_ids()
    {
        var d = new PanelDraft([Zoom()]);
        var added = d.AddButton("zoom");
        Assert.Equal("button", added.Id);
        var copy = d.DuplicateButton("zoom", "mute");
        Assert.Equal("mute-2", copy.Id);
        Assert.Equal("mute mute-2 video leave button", Ids(d.Items[0]));
        d.RemoveButton("zoom", "video");
        Assert.Equal(["Zoom › added MUTE", "Zoom › added New button", "Zoom › removed VIDEO"], d.Changes());
    }

    [Fact]
    public void Templates_are_copied_not_shared()
    {
        var template = Zoom();
        var d = new PanelDraft([]);
        var a = d.Add(template);
        var b = d.Add(template);
        Assert.Equal(["zoom", "zoom-2"], d.Items.Select(p => p.Id));
        d.UpdateButton(a.Id, "mute", (g, x) => (g, x with { Label = "Changed" }));
        Assert.Equal("MUTE", template.Buttons![0].Label);
        Assert.Equal("MUTE", PanelDraft.Buttons(d.Find(b.Id)!)[0].Button.Label);
        Assert.Equal(["Added Zoom", "Added Zoom"], d.Changes());
    }

    [Fact]
    public void Typing_is_one_undo_step_and_undo_restores_deeply()
    {
        var d = new PanelDraft([Zoom()]);
        foreach (var n in new[] { "Z", "Zo", "Zoom call" }) d.Update("zoom", p => p with { Name = n }, "name");
        d.Update("zoom", p => p with { Match = p.Match with { MicInUse = false } });
        Assert.Equal(["Zoom call › when it shows", "Renamed \"Zoom\" to \"Zoom call\""], d.Changes());
        d.Undo();
        Assert.True(d.Items[0].Match.MicInUse);
        d.Undo();
        Assert.Equal("Zoom", d.Items[0].Name);
        Assert.False(d.Dirty);
    }

    [Fact]
    public void A_reload_of_our_own_save_is_recognised()
    {
        var d = new PanelDraft([Zoom()]);
        d.Update("zoom", p => p with { Priority = 90 });
        d.MarkSaved();
        Assert.True(d.SameAsSaved([Zoom() with { Priority = 90 }]));
        Assert.False(d.SameAsSaved([Zoom()]));
    }

    [Fact]
    public void Words_for_when_it_shows()
    {
        Assert.Equal("Zoom.exe · while open, in a call", PanelDraft.When(Zoom()));
        Assert.Equal("Shows while Zoom.exe is open and using the microphone", PanelDraft.WhenSentence(Zoom()));
        Assert.Equal("SC2_x64.exe · while in front · game", PanelDraft.When(new PanelProfile { Match = new PanelMatch { Process = "SC2_x64.exe" }, Game = true }));
    }

    [Fact]
    public void Actions_round_trip_and_keep_unknown_options()
    {
        var json = new JsonObject { ["Keys"] = "Alt+A", ["Focus"] = "Profile", ["RestoreFocus"] = true, ["DelayMs"] = 50, ["UseScanCodes"] = true };
        var a = ButtonAction.From(json);
        Assert.Equal(ActionKind.Keys, a.Kind);
        Assert.True(a.Focus && a.RestoreFocus);
        Assert.Equal(50, a.DelayMs);
        Assert.Equal("Keys Alt+A · focus, then back", a.Describe());
        Assert.Equal(json.ToJsonString(), a.ToJson().ToJsonString());
        Assert.Null(a.Problem());
    }

    [Fact]
    public void Changing_the_type_keeps_focus_and_starts_the_value_over()
    {
        var a = ButtonAction.From(new JsonObject { ["Keys"] = "Alt+A", ["Focus"] = "Profile" }).WithKind(ActionKind.Volume);
        Assert.Equal("+5", a.Value);
        Assert.True(a.Focus);
        Assert.Equal("Volume up 5", a.Describe()); // focus only matters for typing
        Assert.Equal("+5", (string?)a.ToJson()["Volume"]);
        Assert.Equal("Profile", (string?)a.ToJson()["Focus"]);
        var set = a with { Value = "30" };
        Assert.Equal(30, (int)set.ToJson()["Volume"]!); // a number, as written by hand
        Assert.Contains("needs a value", ButtonAction.From(new JsonObject { ["Keys"] = "" }).Problem());
    }

    [Fact]
    public void Several_steps_round_trip()
    {
        var json = JsonNode.Parse("""{"Multi":[{"Keys":"Alt+A"},{"Keys":"Alt+V","DelayMs":300}]}""")!.AsObject();
        var a = ButtonAction.From(json);
        Assert.Equal(2, a.Steps.Count);
        Assert.Equal(300, a.Steps[1].DelayMs);
        Assert.Equal("2 steps", a.Describe());
        Assert.Equal(json.ToJsonString(), a.ToJson().ToJsonString());
        Assert.Null(a.Problem());
    }

    [Fact]
    public void A_sequence_ends_after_a_pause_a_single_chord_is_replaced()
    {
        var t = DateTimeOffset.UnixEpoch;
        var seq = new KeySequence(sequence: true);
        seq.Add("Ctrl+K", t);
        seq.Add("S", t.AddSeconds(1));
        Assert.Equal("Ctrl+K, S", seq.Text);
        seq.Tick(t.AddSeconds(3));
        Assert.True(seq.Finished);
        Assert.False(seq.Add("X", t.AddSeconds(4)));
        Assert.Equal("Ctrl+K, S", seq.Text);

        var one = new KeySequence(sequence: false);
        one.Add("Alt+A", t);
        one.Add("Win+Alt+K", t.AddSeconds(1));
        Assert.Equal("Win+Alt+K", one.Text);
        Assert.Equal("Ctrl+Enter", KeySequence.Normalize("Ctrl+Return"));
        Assert.NotNull(KeyChord.ParseSequence("Ctrl+K, S, Esc, Win+Alt+K"));
    }
}
