using DeskDashboard.KvmAgent.Launchers;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class LauncherDraftTests
{
    private static Launcher L(string id, bool onPanel = true, string? target = null) =>
        new() { Id = id, Name = id.ToUpperInvariant(), Target = target ?? $@"C:\{id}.exe", OnPanel = onPanel };

    private static string Order(LauncherDraft d) => string.Join(" ", d.Items.Select(l => (l.OnPanel ? "" : "~") + l.Id));

    [Fact]
    public void Panel_launchers_come_first_whatever_the_file_order()
    {
        var d = new LauncherDraft([L("a"), L("m", onPanel: false), L("b")]);
        Assert.Equal("a b ~m", Order(d));
        Assert.False(d.Dirty);
    }

    [Fact]
    public void Dragging_moves_within_and_between_groups()
    {
        var d = new LauncherDraft([L("a"), L("b"), L("c"), L("m", onPanel: false)]);
        d.Move("c", onPanel: true, 0);
        Assert.Equal("c a b ~m", Order(d));
        d.Move("a", onPanel: false, 0);
        Assert.Equal("c b ~a ~m", Order(d));
        d.Move("m", onPanel: true, 99);
        Assert.Equal("c b m ~a", Order(d));
        Assert.Equal(["Moved M onto the panel", "Moved A under More", "Changed the panel's order"], d.Changes());
    }

    [Fact]
    public void Up_and_down_stay_inside_the_group()
    {
        var d = new LauncherDraft([L("a"), L("b"), L("m", onPanel: false)]);
        d.MoveBy("a", -1);
        Assert.False(d.Dirty);
        d.MoveBy("b", 1); // already last on the panel
        Assert.False(d.Dirty);
        d.MoveBy("a", 1);
        Assert.Equal("b a ~m", Order(d));
    }

    [Fact]
    public void Typing_in_one_field_is_one_undo_step()
    {
        var d = new LauncherDraft([L("code")]);
        foreach (var name in new[] { "V", "VS", "VS C", "VS Code" }) d.Update("code", l => l with { Name = name }, "name");
        d.Update("code", l => l with { IfRunning = IfRunning.Activate });
        Assert.Equal(["Renamed \"CODE\" to \"VS Code\"", "Changed VS Code"], d.Changes());

        d.Undo();
        Assert.Equal("VS Code", d.Items[0].Name);
        Assert.Equal(IfRunning.Launch, d.Items[0].IfRunning);
        d.Undo();
        Assert.Equal("CODE", d.Items[0].Name);
        Assert.False(d.Dirty);
        Assert.False(d.CanUndo);
    }

    [Fact]
    public void Update_never_changes_the_id_or_the_group()
    {
        var d = new LauncherDraft([L("a")]);
        d.Update("a", l => l with { Id = "other", OnPanel = false, Name = "New" });
        Assert.Equal("a", d.Items[0].Id);
        Assert.True(d.Items[0].OnPanel);
    }

    [Fact]
    public void Adding_and_removing_say_so_and_saving_clears_them()
    {
        var d = new LauncherDraft([L("a"), L("m", onPanel: false)]);
        var added = d.Add("VS Code", @"C:\code.exe");
        Assert.Equal("vs-code", added.Id);
        Assert.Equal("a vs-code ~m", Order(d)); // after the panel's others, before More
        d.Remove("m");
        Assert.Equal(["Added VS Code", "Removed M"], d.Changes());
        d.MarkSaved();
        Assert.False(d.Dirty);
        Assert.Empty(d.Changes());
        Assert.False(d.CanUndo);
    }

    [Fact]
    public void The_preview_follows_the_panels_rule()
    {
        var eight = Enumerable.Range(1, 8).Select(i => L($"p{i}")).ToList();
        Assert.Equal((8, 0), Count(LauncherDraft.Preview(eight)));
        Assert.Equal((7, 2), Count(LauncherDraft.Preview([.. eight, L("x")])));             // nine on the panel: 7 + More
        Assert.Equal((7, 2), Count(LauncherDraft.Preview([.. eight, L("m", false)])));      // eight + one under More
        Assert.Equal((2, 1), Count(LauncherDraft.Preview([L("a"), L("b"), L("m", false)])));
        static (int, int) Count((IReadOnlyList<Launcher> Tiles, int More) p) => (p.Tiles.Count, p.More);
    }

    [Theory]
    [InlineData(@"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", LauncherKind.StoreApp)]
    [InlineData(@"C:\Program Files\Zoom\Zoom.exe", LauncherKind.Program)]
    [InlineData(@"C:\Users\me\Desktop\Thing.lnk", LauncherKind.Shortcut)]
    [InlineData("https://acme.atlassian.net/jira", LauncherKind.Link)]
    [InlineData("zoommtg://zoom.us/join?confno=1", LauncherKind.Link)]
    [InlineData(@"%WINDIR%", LauncherKind.Folder)]
    public void Kinds_read_from_the_target(string target, LauncherKind kind) => Assert.Equal(kind, LauncherDraft.Kind(target));

    [Fact]
    public void Links_are_checked_as_you_type()
    {
        Assert.Null(LauncherDraft.LinkProblem("https://example.com/x"));
        Assert.Null(LauncherDraft.LinkProblem("zoommtg://zoom.us/join"));
        Assert.Contains("https://", LauncherDraft.LinkProblem("example.com"));
        Assert.NotNull(LauncherDraft.LinkProblem(""));
        Assert.NotNull(LauncherDraft.LinkProblem(@"C:\Windows"));
        Assert.Equal("acme.atlassian.net", LauncherDraft.LinkName("https://acme.atlassian.net/jira"));
        Assert.Equal("example.com", LauncherDraft.LinkName("https://www.example.com"));
        Assert.Equal("zoommtg", LauncherDraft.LinkName("zoommtg:join"));
    }
}
