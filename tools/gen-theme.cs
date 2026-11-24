#!/usr/bin/env dotnet
#:property PublishAot=false
// gen-theme: generates the app's Avalonia theme (Theme.axaml) from the design tokens (tokens.css).
//
// tokens.css is the source of truth (plan/design/01-design-system.md). Never edit Theme.axaml by hand:
// change tokens.css, then run this. It also writes ThemeVariants.g.cs (the custom Night variant) next to it.
//
//   dotnet run tools/gen-theme.cs                  write src/DeskDashboard.App/Resources/Theme.axaml
//   dotnet run tools/gen-theme.cs -- --check       exit 1 if either file is out of date (CI, pre-build)
//   dotnet run tools/gen-theme.cs -- --out <path>  write somewhere else
//   dotnet run tools/gen-theme.cs -- --in <path>   read another tokens.css
//
// Mapping (each rule is in Map() below; a token with no rule is an error, so new tokens get a deliberate name):
//   colour  --surface-2: #1B222C   ->  Color Surface2Color + SolidColorBrush Surface2Brush, in both theme dictionaries
//   --fs-display: 120px            ->  x:Double FontSizeDisplay
//   --s3: 12px                     ->  x:Double Space3
//   --gutter: 12px                 ->  Thickness Gutter + x:Double GutterSize
//   --r-card: 20px                 ->  CornerRadius CardRadius
//   --touch-min: 56px              ->  x:Double TouchMin
//   --t-slide: 250ms               ->  TimeSpan DurationSlide
//   --ease-out: cubic-bezier(...)  ->  SplineEasing EaseOut
//   --font: "Inter", ...           ->  FontFamily UiFont (Inter is the font embedded in the app)

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

const string EmbeddedInter = "avares://DeskDashboard.App/Assets/Fonts#Inter";
// Avalonia only accepts the built-in variants (Light, Dark, Default) as string keys. A custom variant
// must be an x:Static reference, so the generator also writes ThemeVariants.g.cs next to Theme.axaml.
const string VariantsNamespace = "DeskDashboard.App.Theming";
const string VariantsClass = "AppThemeVariants";
const string NightVariant = "Night";

string repo, input, output, xaml, csharp;
bool check = false;
int colourCount, nightOverrides, otherCount;
try
{
    repo = FindRepoRoot();
    input = Path.Combine(repo, "plan", "design", "mockups", "assets", "tokens.css");
    output = Path.Combine(repo, "src", "DeskDashboard.App", "Resources", "Theme.axaml");
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--in": input = Path.GetFullPath(NextArg(ref i)); break;
            case "--out": output = Path.GetFullPath(NextArg(ref i)); break;
            case "--check": check = true; break;
            case "-h" or "--help":
                Console.WriteLine("Usage: dotnet run tools/gen-theme.cs [-- [--check] [--in tokens.css] [--out Theme.axaml]]");
                return 0;
            default:
                return Fail($"Unknown argument '{args[i]}'. Try --help.");
        }
    }

    var css = File.ReadAllText(input);
    var day = ReadBlock(css, ":root");
    var night = ReadBlock(css, ".night");

    var dayColours = day.Where(t => IsColour(t.Value)).ToList();
    var others = day.Where(t => !IsColour(t.Value)).ToList();

    foreach (var t in night)
    {
        var d = day.FirstOrDefault(x => x.Name == t.Name)
            ?? throw new GenException($".night sets --{t.Name}, which :root doesn't define. Add it to :root first.");
        if (!IsColour(d.Value) || !IsColour(t.Value))
            throw new GenException($".night sets --{t.Name}, but only colours can change at night.");
    }

    var sb = new StringBuilder();
    var rel = Path.GetRelativePath(repo, input).Replace('\\', '/');
    sb.AppendLine("<!--");
    sb.AppendLine("  GENERATED FILE. DO NOT EDIT.");
    sb.AppendLine($"  Source: {rel}");
    sb.AppendLine("  Regenerate: dotnet run tools/gen-theme.cs");
    sb.AppendLine();
    sb.AppendLine("  Colours live in two theme dictionaries: Dark (the day palette) and Night. Set the app's");
    sb.AppendLine($"  RequestedThemeVariant to {VariantsClass}.Day or {VariantsClass}.Night (ThemeVariants.g.cs),");
    sb.AppendLine("  and use the brushes with DynamicResource so the switch repaints without rebuilding views.");
    sb.AppendLine("-->");
    sb.AppendLine("<ResourceDictionary xmlns=\"https://github.com/avaloniaui\"");
    sb.AppendLine("                    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"");
    sb.AppendLine("                    xmlns:sys=\"using:System\"");
    sb.AppendLine($"                    xmlns:theme=\"using:{VariantsNamespace}\">");
    sb.AppendLine("  <ResourceDictionary.ThemeDictionaries>");

    sb.AppendLine("    <!-- Day palette (tokens.css :root) -->");
    sb.AppendLine("    <ResourceDictionary x:Key=\"Dark\">");
    foreach (var t in dayColours) AppendColour(sb, t, ParseColour(t.Value), t.Comment);
    sb.AppendLine("    </ResourceDictionary>");
    sb.AppendLine();

    sb.AppendLine("    <!-- Night palette (tokens.css .night). Tokens night mode doesn't change keep their day value. -->");
    sb.AppendLine($"    <ResourceDictionary x:Key=\"{{x:Static theme:{VariantsClass}.{NightVariant}}}\">");
    foreach (var t in dayColours)
    {
        var n = night.FirstOrDefault(x => x.Name == t.Name);
        AppendColour(sb, t, ParseColour((n ?? t).Value), n is null ? "same as day" : n.Comment);
    }
    sb.AppendLine("    </ResourceDictionary>");
    sb.AppendLine("  </ResourceDictionary.ThemeDictionaries>");

    string? group = null;
    otherCount = 0;
    foreach (var t in others)
    {
        foreach (var r in Map(t))
        {
            if (r.Group != group) { sb.AppendLine(); sb.AppendLine($"  <!-- {r.Group} -->"); group = r.Group; }
            var comment = t.Comment is null ? "" : $"  <!-- {XmlComment(t.Comment)} -->";
            sb.AppendLine($"  {r.Element}{comment}");
            otherCount++;
        }
    }
    sb.AppendLine("</ResourceDictionary>");

    xaml = sb.ToString().Replace("\r\n", "\n");
    csharp = $$"""
        // <auto-generated>
        // Generated by tools/gen-theme.cs from {{rel}}. Do not edit.
        // </auto-generated>
        using Avalonia.Styling;

        namespace {{VariantsNamespace}};

        /// <summary>The app's theme variants. Theme.axaml keys its night dictionary on <see cref="{{NightVariant}}"/>.</summary>
        public static class {{VariantsClass}}
        {
            /// <summary>The day palette (tokens.css <c>:root</c>).</summary>
            public static ThemeVariant Day => ThemeVariant.Dark;

            /// <summary>The night palette (tokens.css <c>.night</c>). Anything it doesn't define falls back to Dark.</summary>
            public static readonly ThemeVariant {{NightVariant}} = new("{{NightVariant}}", ThemeVariant.Dark);
        }

        """.Replace("\r\n", "\n");
    colourCount = dayColours.Count;
    nightOverrides = night.Count;
}
catch (GenException e) { return Fail(e.Message); }
catch (FileNotFoundException e) { return Fail($"Can't find {e.FileName}"); }

var files = new (string Path, string Text)[]
{
    (output, xaml),
    (Path.Combine(Path.GetDirectoryName(output)!, "ThemeVariants.g.cs"), csharp),
};
string Show(string p)
{
    var r = Path.GetRelativePath(repo, p);
    return (r.StartsWith("..") ? p : r).Replace('\\', '/');
}
var stale = files.Where(f => !File.Exists(f.Path) || File.ReadAllText(f.Path).Replace("\r\n", "\n") != f.Text).ToList();

if (check)
{
    if (stale.Count == 0) { Console.WriteLine($"{Show(output)} is up to date."); return 0; }
    foreach (var f in stale)
        Console.Error.WriteLine(File.Exists(f.Path)
            ? $"{Show(f.Path)} is out of date with tokens.css."
            : $"{Show(f.Path)} doesn't exist.");
    Console.Error.WriteLine("Run: dotnet run tools/gen-theme.cs");
    return 1;
}

if (stale.Count == 0)
{
    Console.WriteLine($"{Show(output)} is already up to date.");
    return 0;
}
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
foreach (var f in stale) File.WriteAllText(f.Path, f.Text, new UTF8Encoding(false));
Console.WriteLine($"Wrote {string.Join(" and ", stale.Select(f => Show(f.Path)))}: " +
    $"{colourCount} colours ({nightOverrides} changed at night), {otherCount} other resources.");
return 0;

// ---------------------------------------------------------------------------------------------

string NextArg(ref int i) =>
    ++i < args.Length ? args[i] : throw new GenException($"{args[i - 1]} needs a value.");

static int Fail(string message)
{
    Console.Error.WriteLine($"gen-theme: {message}");
    return 2;
}

static string FindRepoRoot([CallerFilePath] string thisFile = "")
{
    // .NET 10 file-based apps record the script's path; fall back to the compile-time path, then the working directory.
    var script = AppContext.GetData("EntryPointFilePath") as string;
    if (string.IsNullOrEmpty(script) || !File.Exists(script)) script = thisFile;
    var dir = File.Exists(script) ? Path.GetDirectoryName(script) : Directory.GetCurrentDirectory();
    for (var d = new DirectoryInfo(dir!); d is not null; d = d.Parent)
        if (Directory.Exists(Path.Combine(d.FullName, "plan", "design"))) return d.FullName;
    throw new GenException("Can't find the repo root (a folder containing plan/design).");
}

// Reads `--name: value;` declarations from a block such as `:root { ... }`, keeping a comment
// that follows a declaration on the same line.
static List<Token> ReadBlock(string css, string selector)
{
    var block = Regex.Match(css, $@"(?m)^\s*{Regex.Escape(selector)}\s*\{{(?<body>[^}}]*)\}}");
    if (!block.Success) throw new GenException($"tokens.css has no '{selector} {{ }}' block.");

    // Drop comments that sit on their own line (section headers, notes), so a commented-out
    // declaration isn't read as a token. A comment after a declaration on the same line is kept.
    var body = Regex.Replace(block.Groups["body"].Value, @"(?m)^[ \t]*/\*[\s\S]*?\*/", "");
    var tokens = new List<Token>();
    foreach (Match m in Regex.Matches(body,
        @"--(?<name>[a-z0-9-]+)\s*:\s*(?<value>[^;]+?)\s*;(?:[ \t]*/\*(?<comment>.*?)\*/)?"))
    {
        var name = m.Groups["name"].Value;
        if (tokens.Any(t => t.Name == name)) throw new GenException($"--{name} is defined twice in {selector}.");
        var comment = m.Groups["comment"].Success ? m.Groups["comment"].Value.Trim() : null;
        tokens.Add(new Token(name, m.Groups["value"].Value.Trim(), string.IsNullOrEmpty(comment) ? null : comment));
    }
    if (tokens.Count == 0) throw new GenException($"'{selector}' in tokens.css defines no tokens.");
    return tokens;
}

static bool IsColour(string v) => v.StartsWith('#') || v.StartsWith("rgb", StringComparison.OrdinalIgnoreCase);

// Returns #RRGGBB, or #AARRGGBB when not fully opaque (Avalonia's order).
static string ParseColour(string v)
{
    int r, g, b; double a = 1;
    var hex = Regex.Match(v, @"^#(?<h>[0-9a-fA-F]{3,8})$");
    var rgb = Regex.Match(v, @"^rgba?\(\s*(?<r>\d+)\s*,\s*(?<g>\d+)\s*,\s*(?<b>\d+)\s*(?:,\s*(?<a>[\d.]+%?)\s*)?\)$");
    if (hex.Success)
    {
        var h = hex.Groups["h"].Value;
        if (h.Length is 3 or 4) h = string.Concat(h.Select(c => $"{c}{c}"));
        if (h.Length is not (6 or 8)) throw new GenException($"Can't read colour '{v}'.");
        r = Convert.ToInt32(h[0..2], 16); g = Convert.ToInt32(h[2..4], 16); b = Convert.ToInt32(h[4..6], 16);
        if (h.Length == 8) a = Convert.ToInt32(h[6..8], 16) / 255.0; // CSS puts alpha last
    }
    else if (rgb.Success)
    {
        r = int.Parse(rgb.Groups["r"].Value); g = int.Parse(rgb.Groups["g"].Value); b = int.Parse(rgb.Groups["b"].Value);
        if (rgb.Groups["a"].Success)
        {
            var s = rgb.Groups["a"].Value;
            a = s.EndsWith('%') ? double.Parse(s[..^1], CultureInfo.InvariantCulture) / 100
                                : double.Parse(s, CultureInfo.InvariantCulture);
        }
        if (r > 255 || g > 255 || b > 255 || a is < 0 or > 1) throw new GenException($"Colour '{v}' is out of range.");
    }
    else throw new GenException($"Can't read colour '{v}'. Use #RRGGBB, #RRGGBBAA, rgb() or rgba().");

    var alpha = (int)Math.Round(a * 255);
    return alpha == 255 ? $"#{r:X2}{g:X2}{b:X2}" : $"#{alpha:X2}{r:X2}{g:X2}{b:X2}";
}

static void AppendColour(StringBuilder sb, Token t, string colour, string? comment)
{
    var key = Pascal(t.Name);
    var c = comment is null ? "" : $"  <!-- {XmlComment(comment)} -->";
    sb.AppendLine($"      <Color x:Key=\"{key}Color\">{colour}</Color>{c}");
    sb.AppendLine($"      <SolidColorBrush x:Key=\"{key}Brush\" Color=\"{colour}\" />");
}

// One rule per kind of non-colour token. Add a rule here when tokens.css gains a new kind.
static IEnumerable<Res> Map(Token t)
{
    var n = t.Name;
    if (n.StartsWith("fs-"))
        yield return new("Type", $"<x:Double x:Key=\"FontSize{Pascal(n[3..])}\">{Px(t)}</x:Double>");
    else if (Regex.IsMatch(n, @"^s\d+$"))
        yield return new("Spacing (4 px base)", $"<x:Double x:Key=\"Space{n[1..]}\">{Px(t)}</x:Double>");
    else if (n == "gutter")
    {
        yield return new("Spacing (4 px base)", $"<Thickness x:Key=\"Gutter\">{Px(t)}</Thickness>");
        yield return new("Spacing (4 px base)", $"<x:Double x:Key=\"GutterSize\">{Px(t)}</x:Double>");
    }
    else if (n.StartsWith("r-"))
        yield return new("Shape", $"<CornerRadius x:Key=\"{Pascal(n[2..])}Radius\">{Px(t)}</CornerRadius>");
    else if (n.StartsWith("touch-"))
        yield return new("Touch", $"<x:Double x:Key=\"Touch{Pascal(n[6..])}\">{Px(t)}</x:Double>");
    else if (n.StartsWith("t-"))
        yield return new("Motion", $"<sys:TimeSpan x:Key=\"Duration{Pascal(n[2..])}\">{Duration(t)}</sys:TimeSpan>");
    else if (n.StartsWith("ease-"))
    {
        var m = Regex.Match(t.Value, @"^cubic-bezier\(\s*([\d.]+)\s*,\s*([\d.-]+)\s*,\s*([\d.]+)\s*,\s*([\d.-]+)\s*\)$");
        if (!m.Success) throw new GenException($"--{n}: only cubic-bezier() easings are supported, got '{t.Value}'.");
        yield return new("Motion", $"<SplineEasing x:Key=\"Ease{Pascal(n[5..])}\" X1=\"{m.Groups[1]}\" Y1=\"{m.Groups[2]}\" X2=\"{m.Groups[3]}\" Y2=\"{m.Groups[4]}\" />");
    }
    else if (n == "font")
        yield return new("Type", $"<FontFamily x:Key=\"UiFont\">{SecurityElement.Escape(FontFamilies(t.Value))}</FontFamily>");
    else
        throw new GenException($"No Avalonia mapping for --{n}: {t.Value}. Add a rule to Map() in tools/gen-theme.cs.");
}

static string Px(Token t)
{
    var m = Regex.Match(t.Value, @"^(\d+(?:\.\d+)?)px$");
    if (!m.Success) throw new GenException($"--{t.Name}: expected a px value, got '{t.Value}'.");
    return m.Groups[1].Value;
}

static string Duration(Token t)
{
    var m = Regex.Match(t.Value, @"^(\d+(?:\.\d+)?)(ms|s)$");
    if (!m.Success) throw new GenException($"--{t.Name}: expected a duration in ms or s, got '{t.Value}'.");
    var ms = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * (m.Groups[2].Value == "s" ? 1000 : 1);
    return TimeSpan.FromMilliseconds(ms).ToString("c", CultureInfo.InvariantCulture);
}

// "Inter", "Segoe UI", system-ui, sans-serif  ->  avares://…#Inter
// The fallbacks after the first family are for browsers showing the mockups. The app embeds Inter, the Pi has
// none of the fallbacks, and Avalonia already falls back to a system font for missing glyphs, so only the
// first family is used. CSS generic families have no Avalonia equivalent.
static string FontFamilies(string v)
{
    string[] generic = ["system-ui", "sans-serif", "serif", "monospace", "ui-sans-serif", "ui-monospace"];
    var first = v.Split(',').Select(s => s.Trim().Trim('"', '\'')).FirstOrDefault(s => s.Length > 0 && !generic.Contains(s))
        ?? throw new GenException($"--font has no usable family: '{v}'.");
    return first == "Inter" ? EmbeddedInter : first;
}

static string Pascal(string kebab) =>
    string.Concat(kebab.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));

// XML comments can't contain "--".
static string XmlComment(string s) => s.Replace("--", "–");

record Token(string Name, string Value, string? Comment);
record Res(string Group, string Element);
class GenException(string message) : Exception(message);
