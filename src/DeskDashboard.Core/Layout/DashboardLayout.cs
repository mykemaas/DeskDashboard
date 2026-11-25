using Microsoft.Extensions.Configuration;

namespace DeskDashboard.Core.Layout;

/// <summary>The dashboard's pages, read from the <c>Dashboard</c> config section (plan/03-dashboard-app.md § Layout configuration).</summary>
public sealed record DashboardLayout(IReadOnlyList<PageDefinition> Pages, IReadOnlyList<string> Problems)
{
    public const string SectionName = "Dashboard";

    /// <summary>The layout saved by the admin Layout page (settings.json only). When it has pages, it replaces <see cref="SectionName"/>.</summary>
    public const string CustomSectionName = "CustomLayout";

    /// <summary>The section the pages come from: the admin site's custom layout if saved, else the shipped one.</summary>
    public static IConfigurationSection ActiveSection(IConfiguration configuration)
    {
        var custom = configuration.GetSection(CustomSectionName);
        return custom.GetSection("Pages").Exists() ? custom : configuration.GetSection(SectionName);
    }

    /// <summary>Reads the layout. Never throws: bad entries are skipped and described in <see cref="Problems"/>.</summary>
    public static DashboardLayout Read(IConfiguration configuration)
    {
        var problems = new List<string>();
        var pages = new List<PageDefinition>();
        var pageSections = ActiveSection(configuration).GetSection("Pages").GetChildren().ToList();

        for (int p = 0; p < pageSections.Count; p++)
        {
            var page = pageSections[p];
            var pageId = page["Id"] is { Length: > 0 } id ? id : $"page-{p + 1}";
            var widgets = new List<WidgetPlacement>();
            var widgetSections = page.GetSection("Widgets").GetChildren().ToList();
            for (int w = 0; w < widgetSections.Count; w++)
            {
                var ws = widgetSections[w];
                var type = ws["Type"];
                if (string.IsNullOrWhiteSpace(type))
                {
                    problems.Add($"Page '{pageId}', widget {w + 1}: no Type, skipped.");
                    continue;
                }
                var instanceId = ws["Id"] is { Length: > 0 } wid ? wid : $"{pageId}-{type}-{w + 1}";
                if (!WidgetWidth.TryParse(ws["Width"], out var width))
                    problems.Add($"Widget '{instanceId}': Width '{ws["Width"]}' isn't pixels or star sizing; using '*'.");
                var options = ws.GetSection("Options");
                widgets.Add(new WidgetPlacement(type.Trim(), instanceId, width, options.Exists() ? options : null));
            }
            pages.Add(new PageDefinition(pageId, widgets));
        }

        if (pages.Count == 0)
            problems.Add("No pages in the Dashboard section.");
        return new DashboardLayout(pages, problems);
    }
}

public sealed record PageDefinition(string Id, IReadOnlyList<WidgetPlacement> Widgets);

/// <summary>One widget instance on a page.</summary>
public sealed record WidgetPlacement(string Type, string Id, WidgetWidth Width, IConfigurationSection? Options);
