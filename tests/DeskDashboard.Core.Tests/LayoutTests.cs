using System.Text;
using DeskDashboard.Core.Layout;
using Microsoft.Extensions.Configuration;

namespace DeskDashboard.Core.Tests;

public class WidgetWidthTests
{
    [Theory]
    [InlineData("400", 400, false)]
    [InlineData(" 360 ", 360, false)]
    [InlineData("300px", 300, false)]
    [InlineData("*", 1, true)]
    [InlineData("2*", 2, true)]
    [InlineData("1.5*", 1.5, true)]
    [InlineData(null, 1, true)]
    [InlineData("", 1, true)]
    public void Parses_pixels_and_stars(string? text, double value, bool isStar)
    {
        Assert.True(WidgetWidth.TryParse(text, out var width));
        Assert.Equal(new WidgetWidth(value, isStar), width);
    }

    [Theory]
    [InlineData("wide")]
    [InlineData("-5")]
    [InlineData("0")]
    [InlineData("x*")]
    [InlineData("0*")]
    public void Rejects_nonsense_and_falls_back_to_star(string text)
    {
        Assert.False(WidgetWidth.TryParse(text, out var width));
        Assert.Equal(WidgetWidth.Star, width);
    }

    [Fact]
    public void Round_trips_through_ToString()
    {
        Assert.Equal("*", WidgetWidth.Star.ToString());
        Assert.Equal("2*", new WidgetWidth(2, true).ToString());
        Assert.Equal("400", WidgetWidth.Pixels(400).ToString());
    }
}

public class DashboardLayoutTests
{
    internal static IConfiguration Json(string json) =>
        new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();

    [Fact]
    public void Reads_pages_widgets_widths_and_options()
    {
        var layout = DashboardLayout.Read(Json("""
            { "Dashboard": { "Pages": [
              { "Id": "home", "Widgets": [
                { "Type": "clock", "Id": "clock-main", "Width": "400", "Options": { "Format24h": true } },
                { "Type": "weather", "Id": "wx", "Width": "*" }
              ] },
              { "Id": "controls", "Widgets": [ { "Type": "kvm", "Width": "300" } ] }
            ] } }
            """));

        Assert.Empty(layout.Problems);
        Assert.Equal(["home", "controls"], layout.Pages.Select(p => p.Id));
        var clock = layout.Pages[0].Widgets[0];
        Assert.Equal(("clock", "clock-main", WidgetWidth.Pixels(400)), (clock.Type, clock.Id, clock.Width));
        Assert.Equal("True", clock.Options?["Format24h"]);
        Assert.Null(layout.Pages[0].Widgets[1].Options);
        Assert.Equal("controls-kvm-1", layout.Pages[1].Widgets[0].Id); // generated when missing
    }

    [Fact]
    public void Skips_widgets_without_a_type_and_reports_bad_widths()
    {
        var layout = DashboardLayout.Read(Json("""
            { "Dashboard": { "Pages": [ { "Widgets": [
                { "Id": "nothing" },
                { "Type": "clock", "Width": "huge" }
            ] } ] } }
            """));

        var page = Assert.Single(layout.Pages);
        Assert.Equal("page-1", page.Id);
        var widget = Assert.Single(page.Widgets);
        Assert.Equal(WidgetWidth.Star, widget.Width);
        Assert.Equal(2, layout.Problems.Count);
    }

    [Fact]
    public void No_pages_is_a_problem_not_an_exception()
    {
        var layout = DashboardLayout.Read(Json("{}"));
        Assert.Empty(layout.Pages);
        Assert.Single(layout.Problems);
    }

    [Fact]
    public void Signature_ignores_other_sections_but_sees_layout_changes()
    {
        var a = DashboardViewModel.Signature(Json("""{ "Dashboard": { "Pages": [ { "Id": "home" } ] }, "Weather": { "Units": "metric" } }""").GetSection("Dashboard"));
        var b = DashboardViewModel.Signature(Json("""{ "Dashboard": { "Pages": [ { "Id": "home" } ] }, "Weather": { "Units": "imperial" } }""").GetSection("Dashboard"));
        var c = DashboardViewModel.Signature(Json("""{ "Dashboard": { "Pages": [ { "Id": "work" } ] } }""").GetSection("Dashboard"));
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }
}
