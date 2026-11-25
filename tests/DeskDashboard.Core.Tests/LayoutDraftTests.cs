using System.Text;
using System.Text.Json.Nodes;
using DeskDashboard.Core.Layout;
using DeskDashboard.Core.Widgets;
using Microsoft.Extensions.Configuration;

namespace DeskDashboard.Core.Tests;

public sealed class LayoutDraftTests
{
    private sealed class ClockOpts
    {
        public bool? Format24h { get; set; }
        public bool ShowDate { get; set; } = true;
        public int Count { get; set; } = 3;
        public string? Label { get; set; }
        public DayOfWeek Day { get; set; } = DayOfWeek.Monday;
        public List<string> Ignored { get; set; } = [];
    }

    private sealed class Dummy;

    private static readonly IWidgetDescriptor[] Types =
    [
        new WidgetDescriptor("clock", "Clock", typeof(Dummy), typeof(ClockOpts), new WidgetSizeHint(280, 400)),
        new WidgetDescriptor("weather", "Weather", typeof(Dummy), null, new WidgetSizeHint(360)),
        new WidgetDescriptor("kvm", "KVM", typeof(Dummy), null, new WidgetSizeHint(300, 360)),
    ];

    private static Dictionary<string, IWidgetDescriptor> TypeMap => Types.ToDictionary(t => t.TypeId, StringComparer.OrdinalIgnoreCase);

    private static IConfiguration Config(params string[] jsons)
    {
        var b = new ConfigurationBuilder();
        foreach (var j in jsons) b.AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(j)));
        return b.Build();
    }

    private const string Shipped = """
        { "Dashboard": { "Pages": [
            { "Id": "home", "Widgets": [
                { "Type": "clock", "Id": "clock", "Width": "400", "Options": { "ShowDate": true } },
                { "Type": "weather", "Id": "weather", "Width": "*" },
                { "Type": "kvm", "Id": "kvm", "Width": "360" } ] },
            { "Id": "two", "Widgets": [ { "Type": "kvm", "Id": "kvm2", "Width": "*" } ] },
            { "Id": "three", "Widgets": [ { "Type": "weather", "Id": "w3" } ] } ] } }
        """;

    [Fact]
    public void Reads_the_shipped_layout()
    {
        var d = LayoutDraft.FromConfiguration(Config(Shipped));
        Assert.Equal(["home", "two", "three"], d.Pages.Select(p => p.Id));
        Assert.Equal("true", d.Pages[0].Widgets[0].Options["ShowDate"]);
        Assert.Equal("*", d.Pages[2].Widgets[0].Width); // missing width = star
    }

    [Fact]
    public void A_saved_custom_layout_replaces_the_shipped_one_even_when_shorter()
    {
        var draft = LayoutDraft.FromConfiguration(Config(Shipped));
        draft.Pages.RemoveAt(2);
        draft.Pages.RemoveAt(1);
        var custom = new JsonObject { [DashboardLayout.CustomSectionName] = draft.ToJson(Types) }.ToJsonString();

        var config = Config(Shipped, custom);
        var layout = DashboardLayout.Read(config);
        Assert.Single(layout.Pages); // not three: arrays would merge by index if saved over "Dashboard"
        Assert.Equal(3, layout.Pages[0].Widgets.Count);
    }

    [Fact]
    public void Options_are_written_with_their_types_and_defaults_left_out()
    {
        var draft = new LayoutDraft { Pages = [new PageDraft { Id = "p", Widgets = [new WidgetDraft
        {
            Type = "clock", Id = "c", Width = "400",
            Options = new(StringComparer.OrdinalIgnoreCase) { ["format24h"] = "true", ["Count"] = "5", ["Label"] = "", ["Day"] = "Friday", ["Extra"] = "kept" },
        }] }] };
        var options = draft.ToJson(Types)["Pages"]![0]!["Widgets"]![0]!["Options"]!.AsObject();
        Assert.True(options["Format24h"]!.GetValue<bool>());
        Assert.Equal(5, options["Count"]!.GetValue<long>());
        Assert.False(options.ContainsKey("Label")); // empty nullable text = default
        Assert.Equal("Friday", options["Day"]!.GetValue<string>());
        Assert.Equal("kept", options["Extra"]!.GetValue<string>()); // unknown keys survive
    }

    [Fact]
    public void Option_fields_come_from_the_options_class()
    {
        var fields = OptionField.For(typeof(ClockOpts)).ToDictionary(f => f.Name);
        Assert.Equal(OptionKind.Bool, fields["Format24h"].Kind);
        Assert.True(fields["Format24h"].Nullable);
        Assert.Equal("true", fields["ShowDate"].Default);
        Assert.Equal(OptionKind.Number, fields["Count"].Kind);
        Assert.True(fields["Count"].Integer);
        Assert.Equal(OptionKind.Choice, fields["Day"].Kind);
        Assert.Contains("Friday", fields["Day"].Choices);
        Assert.False(fields.ContainsKey("Ignored"));
    }

    [Fact]
    public void Columns_match_the_panel_grid()
    {
        var page = LayoutDraft.FromConfiguration(Config(Shipped)).Pages[0];
        // 1480 − 4 gutters − 400 − 360 = 672 for the weather
        Assert.Equal([400, 672, 360], LayoutDraft.Columns(page, TypeMap));
    }

    [Fact]
    public void A_star_column_never_drops_below_its_minimum()
    {
        var page = new PageDraft { Id = "p", Widgets =
        [
            new WidgetDraft { Type = "weather", Id = "a", Width = "*" },
            new WidgetDraft { Type = "kvm", Id = "b", Width = "9*" },
        ] };
        var cols = LayoutDraft.Columns(page, TypeMap);
        Assert.Equal(360, cols[0]);
        Assert.Equal(1480 - 36 - 360, cols[1]);
    }

    [Fact]
    public void Check_finds_errors_and_warnings()
    {
        var draft = new LayoutDraft { Pages =
        [
            new PageDraft { Id = "home", Widgets =
            [
                new WidgetDraft { Type = "clock", Id = "x", Width = "900" },
                new WidgetDraft { Type = "nope", Id = "x", Width = "wide" },
                new WidgetDraft { Type = "kvm", Id = "k", Width = "700" },
            ] },
            new PageDraft { Id = "HOME" },
        ] };
        var check = draft.Check(Types);
        Assert.False(check.CanSave);
        Assert.Contains(check.Errors, e => e.Contains("unknown widget type 'nope'"));
        Assert.Contains(check.Errors, e => e.Contains("two widgets have this id"));
        Assert.Contains(check.Errors, e => e.Contains("width 'wide'"));
        Assert.Contains(check.Errors, e => e.Contains("two pages have this id"));
        Assert.Contains(check.Warnings, e => e.Contains("wider than the panel"));
        Assert.Contains(check.Warnings, e => e.Contains("has no widgets"));
    }

    [Fact]
    public void The_shipped_layout_checks_clean() =>
        Assert.True(LayoutDraft.FromConfiguration(Config(Shipped)).Check(Types) is { CanSave: true, Warnings.Count: 0 });

    [Fact]
    public void New_ids_are_unique()
    {
        var d = LayoutDraft.FromConfiguration(Config(Shipped));
        Assert.Equal("clock-2", d.NewWidgetId("clock"));
        Assert.Equal("slack", d.NewWidgetId("slack"));
        Assert.Equal("page-4", d.NewPageId());
    }
}
