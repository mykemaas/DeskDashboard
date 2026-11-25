using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using DeskDashboard.Core.Widgets;
using Microsoft.Extensions.Configuration;

namespace DeskDashboard.Core.Layout;

/// <summary>
/// An editable copy of the dashboard's pages, for the admin Layout page (plan/10-web-admin.md § Layout). Saved as the
/// <see cref="DashboardLayout.CustomSectionName"/> section of settings.json, never over <c>Dashboard</c>: configuration
/// merges arrays by index across files, so a shorter list saved over the shipped one would keep the shipped extras.
/// </summary>
public sealed class LayoutDraft
{
    public List<PageDraft> Pages { get; set; } = [];

    /// <summary>The layout the panel is using now (the custom one if saved, else the shipped one).</summary>
    public static LayoutDraft FromConfiguration(IConfiguration configuration)
    {
        var draft = new LayoutDraft();
        foreach (var page in DashboardLayout.ActiveSection(configuration).GetSection("Pages").GetChildren())
        {
            var p = new PageDraft { Id = page["Id"] ?? "" };
            foreach (var w in page.GetSection("Widgets").GetChildren())
            {
                var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, value) in w.GetSection("Options").AsEnumerable(makePathsRelative: true))
                    if (value is not null) options[key] = bool.TryParse(value, out var b) ? (b ? "true" : "false") : value; // config says "True"
                p.Widgets.Add(new WidgetDraft { Type = w["Type"] ?? "", Id = w["Id"] ?? "", Width = w["Width"] ?? "*", Options = options });
            }
            draft.Pages.Add(p);
        }
        return draft;
    }

    /// <summary>Problems that stop a save (errors) or are only worth a look (warnings).</summary>
    public LayoutCheck Check(IEnumerable<IWidgetDescriptor> descriptors, double panelWidth = 1480)
    {
        var types = descriptors.ToDictionary(d => d.TypeId, StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var warnings = new List<string>();
        if (Pages.Count == 0) errors.Add("There must be at least one page.");

        var pageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var widgetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Pages.Count; i++)
        {
            var page = Pages[i];
            var name = page.Id.Length > 0 ? $"Page '{page.Id}'" : $"Page {i + 1}";
            if (string.IsNullOrWhiteSpace(page.Id)) errors.Add($"{name} needs an id.");
            else if (!pageIds.Add(page.Id)) errors.Add($"{name}: two pages have this id.");
            if (page.Widgets.Count == 0) warnings.Add($"{name} has no widgets.");

            foreach (var w in page.Widgets)
            {
                var wname = $"{name}, {(w.Id.Length > 0 ? $"widget '{w.Id}'" : w.Type)}";
                if (!types.ContainsKey(w.Type)) errors.Add($"{wname}: unknown widget type '{w.Type}'.");
                if (string.IsNullOrWhiteSpace(w.Id)) errors.Add($"{wname} needs an id.");
                else if (!widgetIds.Add(w.Id)) errors.Add($"{wname}: two widgets have this id.");
                if (!WidgetWidth.TryParse(w.Width, out _)) errors.Add($"{wname}: width '{w.Width}' isn't pixels (400) or a share (*, 2*).");
            }

            var columns = Columns(page, types, panelWidth);
            for (int c = 0; c < columns.Count; c++)
            {
                var w = page.Widgets[c];
                if (types.TryGetValue(w.Type, out var d) && columns[c] + 0.5 < d.SizeHint.MinWidth)
                    warnings.Add($"{name}: {d.DisplayName} gets {columns[c]:0} px but needs {d.SizeHint.MinWidth:0} px.");
            }
            if (columns.Count > 0 && columns.Sum() + Gutter * (columns.Count + 1) > panelWidth + 0.5)
                warnings.Add($"{name} is wider than the panel; the right side will be cut off.");
        }
        return new LayoutCheck(errors, warnings);
    }

    public const double Gutter = 12;

    /// <summary>
    /// Each widget's width in px on the panel, as the page's Grid lays it out: fixed columns first, the rest shared by
    /// star weight, a star column never below its widget's minimum. 12 px gutters inside and around.
    /// </summary>
    public static List<double> Columns(PageDraft page, IReadOnlyDictionary<string, IWidgetDescriptor> types, double panelWidth = 1480)
    {
        var widths = page.Widgets.Select(w => WidgetWidth.TryParse(w.Width, out var ww) ? ww : WidgetWidth.Star).ToList();
        var mins = page.Widgets.Select(w => types.TryGetValue(w.Type, out var d) ? d.SizeHint.MinWidth : 0).ToList();
        var result = widths.Select(w => w.IsStar ? 0 : w.Value).ToList();
        var free = panelWidth - Gutter * (widths.Count + 1) - result.Sum();
        var stars = Enumerable.Range(0, widths.Count).Where(i => widths[i].IsStar).ToList();
        // Give minimums to star columns whose share falls short, then share the rest among the others.
        while (stars.Count > 0)
        {
            var weight = stars.Sum(i => widths[i].Value);
            var shortOnes = stars.Where(i => Math.Max(free, 0) * widths[i].Value / weight < mins[i]).ToList();
            if (shortOnes.Count == 0)
            {
                foreach (var i in stars) result[i] = Math.Max(free, 0) * widths[i].Value / weight;
                break;
            }
            foreach (var i in shortOnes)
            {
                result[i] = mins[i];
                free -= mins[i];
                stars.Remove(i);
            }
        }
        return result;
    }

    /// <summary>The <see cref="DashboardLayout.CustomSectionName"/> section's JSON. Option values are typed from the widget's options class.</summary>
    public JsonObject ToJson(IEnumerable<IWidgetDescriptor> descriptors)
    {
        var types = descriptors.ToDictionary(d => d.TypeId, StringComparer.OrdinalIgnoreCase);
        var pages = new JsonArray();
        foreach (var page in Pages)
        {
            var widgets = new JsonArray();
            foreach (var w in page.Widgets)
            {
                var widget = new JsonObject { ["Type"] = w.Type.Trim(), ["Id"] = w.Id.Trim(), ["Width"] = w.Width.Trim() };
                var fields = types.TryGetValue(w.Type, out var d) && d.OptionsType is { } t ? OptionField.For(t) : [];
                var options = new JsonObject();
                foreach (var (key, value) in w.Options)
                {
                    if (value is null) continue;
                    var field = fields.FirstOrDefault(f => string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase));
                    if (field is not null && value.Length == 0 && field.Kind != OptionKind.Text) continue; // "use the default"
                    if (field is { Kind: OptionKind.Text, Nullable: true } && value.Length == 0) continue;
                    options[field?.Name ?? key] = field?.ToJson(value) ?? JsonValue.Create(value);
                }
                if (options.Count > 0) widget["Options"] = options;
                widgets.Add(widget);
            }
            pages.Add(new JsonObject { ["Id"] = page.Id.Trim(), ["Widgets"] = widgets });
        }
        return new JsonObject { ["Pages"] = pages };
    }

    /// <summary>A unique id for a new widget of <paramref name="type"/>: "clock", "clock-2", …</summary>
    public string NewWidgetId(string type)
    {
        var used = Pages.SelectMany(p => p.Widgets).Select(w => w.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(type)) return type;
        for (int n = 2; ; n++)
            if (!used.Contains($"{type}-{n}")) return $"{type}-{n}";
    }

    public string NewPageId()
    {
        var used = Pages.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int n = Pages.Count + 1; ; n++)
            if (!used.Contains($"page-{n}")) return $"page-{n}";
    }
}

public sealed class PageDraft
{
    public string Id { get; set; } = "";
    public List<WidgetDraft> Widgets { get; set; } = [];
}

public sealed class WidgetDraft
{
    public string Type { get; set; } = "";
    public string Id { get; set; } = "";
    public string Width { get; set; } = "*";

    /// <summary>Option values as text, as configuration holds them; empty = the widget's default.</summary>
    public Dictionary<string, string?> Options { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record LayoutCheck(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool CanSave => Errors.Count == 0;
}

public enum OptionKind { Bool, Number, Text, Choice }

/// <summary>One editable option of a widget, from a public settable property of its options class.</summary>
public sealed record OptionField(string Name, OptionKind Kind, bool Nullable, bool Integer, string? Default, IReadOnlyList<string> Choices)
{
    public static IReadOnlyList<OptionField> For(Type optionsType)
    {
        object? defaults = null;
        try { defaults = Activator.CreateInstance(optionsType); } catch (MissingMethodException) { }
        var fields = new List<OptionField>();
        foreach (var p in optionsType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanWrite || p.GetIndexParameters().Length > 0) continue;
            var type = System.Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            var nullable = System.Nullable.GetUnderlyingType(p.PropertyType) is not null || !p.PropertyType.IsValueType;
            var value = defaults is null ? null : p.GetValue(defaults);
            var text = value switch
            {
                null => null,
                bool b => b ? "true" : "false",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString(),
            };
            OptionField? field = type switch
            {
                _ when type == typeof(bool) => new(p.Name, OptionKind.Bool, nullable, false, text, []),
                _ when type == typeof(int) || type == typeof(long) => new(p.Name, OptionKind.Number, nullable, true, text, []),
                _ when type == typeof(double) || type == typeof(float) || type == typeof(decimal) => new(p.Name, OptionKind.Number, nullable, false, text, []),
                _ when type == typeof(string) => new(p.Name, OptionKind.Text, nullable, false, text, []),
                _ when type.IsEnum => new(p.Name, OptionKind.Choice, nullable, false, text, Enum.GetNames(type)),
                _ => null, // nested objects and lists: not editable here (they stay as they are in the file)
            };
            if (field is not null) fields.Add(field);
        }
        return fields;
    }

    /// <summary>The value as JSON of the right type (true, 8, "text"); text that doesn't parse stays text.</summary>
    public JsonNode? ToJson(string value) => Kind switch
    {
        OptionKind.Bool when bool.TryParse(value, out var b) => JsonValue.Create(b),
        OptionKind.Number when Integer && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) => JsonValue.Create(l),
        OptionKind.Number when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => JsonValue.Create(d),
        _ => JsonValue.Create(value),
    };
}
