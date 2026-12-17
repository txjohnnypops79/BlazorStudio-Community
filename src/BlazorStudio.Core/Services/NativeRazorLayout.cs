using System.Globalization;
using System.Text.RegularExpressions;

namespace BlazorStudio.Core.Services;

/// <summary>Edits inline layout styles without rewriting unrelated declarations.</summary>
public static class NativeRazorLayout
{
    public static string Get(NativeRazorDocument document, NativeRazorElement element, string name)
    {
        var style = document.Attribute(element, "style");
        var declaration = Declarations(style).LastOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return declaration is null ? "" : style[declaration.ValueStart..declaration.End].Trim();
    }

    public static Task SetAsync(NativeRazorDocument document, string id, string name, string value) =>
        SetAsync(document, id, new Dictionary<string, string> { [name] = value });

    public static Task SetAsync(NativeRazorDocument document, string id, IReadOnlyDictionary<string, string> values)
        => document.SetAttributeAsync(id, "style", BuildStyle(document, id, values));

    static string BuildStyle(NativeRazorDocument document, string id, IReadOnlyDictionary<string, string> values)
    {
        var element = document.Find(id);
        if (NativeElementProperties.IsReadOnly(element, "style"))
            throw new WorkspaceOperationException("This layout is controlled by Razor code. Edit its style in Code.");
        return Apply(document.Attribute(element, "style"), values);
    }

    internal static string Apply(string style, IReadOnlyDictionary<string, string> values)
    {
        foreach (var (name, raw) in values)
        {
            var value = raw.Trim();
            if (name is "left" or "top" or "right" or "bottom" or "width" or "height" &&
                double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pixels)) value = Pixels(pixels);
            Validate(name, value);
            // Quotes, comments, functions, and data URLs can contain semicolons.
            // Scan declaration boundaries instead of splitting the CSS string.
            var matches = Declarations(style).Where(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var item in matches.Reverse())
                style = style.Remove(item.Start, item.End - item.Start + (item.End < style.Length ? 1 : 0));
            if (value.Length > 0)
                style += (style.Length > 0 && !style.TrimEnd().EndsWith(';') ? ";" : "") + name + ":" + value + ";";
        }
        return style;
    }

    public sealed record Placement(string Id, double Left, double Top, double? Right = null, double? Bottom = null);

    public static Task<string[]> PlaceManyAsync(NativeRazorDocument document, IReadOnlyList<Placement> placements)
    {
        if (placements.Count is 0 or > 200 || placements.Select(p => p.Id).Distinct().Count() != placements.Count)
            throw new WorkspaceOperationException("Choose between 1 and 200 distinct controls.");
        var styles = placements.ToDictionary(p => p.Id, p => BuildStyle(document, p.Id, new Dictionary<string, string>
        {
            ["left"] = Pixels(p.Left), ["top"] = Pixels(p.Top),
            ["right"] = p.Right.HasValue ? Pixels(p.Right.Value) : "auto", ["bottom"] = p.Bottom.HasValue ? Pixels(p.Bottom.Value) : "auto"
        }));
        return document.SetStylesAsync(styles);
    }

    public static Task PositionAsync(NativeRazorDocument document, string id, double left, double top, double? right = null, double? bottom = null) =>
        SetAsync(document, id, new Dictionary<string, string>
        { ["left"] = Pixels(left), ["top"] = Pixels(top), ["right"] = right.HasValue ? Pixels(right.Value) : "auto", ["bottom"] = bottom.HasValue ? Pixels(bottom.Value) : "auto" });

    public static Task ResizeAsync(NativeRazorDocument document, string id, double width, double height, double? left, double? top, bool inline = false)
    {
        var values = new Dictionary<string, string> { ["width"] = Pixels(Math.Max(1, width)), ["height"] = Pixels(Math.Max(1, height)) };
        if (left.HasValue && top.HasValue)
        { values["left"] = Pixels(left.Value); values["top"] = Pixels(top.Value); values["right"] = "auto"; values["bottom"] = "auto"; }
        if (inline) values["display"] = "inline-block";
        return SetAsync(document, id, values);
    }

    internal static string Pixels(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > 100000)
            throw new WorkspaceOperationException("Choose a position or size within 100,000 pixels.");
        return Math.Round(value, 2).ToString(CultureInfo.InvariantCulture) + "px";
    }

    static void Validate(string name, string value)
    {
        if (name is not ("position" or "left" or "top" or "right" or "bottom" or "width" or "height" or "z-index" or "display" or "translate"))
            throw new WorkspaceOperationException("Unsupported layout property.");
        if (value.Length == 0) return;
        var valid = name switch
        {
            "position" => value is "static" or "relative" or "absolute" or "fixed" or "sticky",
            "display" => value == "inline-block",
            "translate" => Regex.IsMatch(value, @"^-?\d+(?:\.\d+)?px -?\d+(?:\.\d+)?px$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)),
            "z-index" => value == "auto" || int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            _ => value is "auto" or "min-content" or "max-content" or "fit-content" ||
                value.Length <= 64 && Regex.IsMatch(value, @"^-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|%|rem|em|vw|vh|dvw|dvh)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))
        };
        if (!valid) throw new WorkspaceOperationException("Use a simple layout value such as 24px, 50%, or auto. Complex CSS remains editable in Style or Code.");
        if (name is "width" or "height" && value.StartsWith('-')) throw new WorkspaceOperationException("Sizes cannot be negative.");
    }

    sealed record Declaration(int Start, int ValueStart, int End, string Name);
    static IEnumerable<Declaration> Declarations(string style)
    {
        int start = 0, colon = -1, depth = 0;
        char quote = '\0';
        bool comment = false, leadingComment = false;
        for (var i = 0; i <= style.Length; i++)
        {
            var c = i < style.Length ? style[i] : ';';
            if (comment)
            {
                if (c == '*' && i + 1 < style.Length && style[i + 1] == '/')
                { comment = false; i++; if (leadingComment) start = i + 1; }
                continue;
            }
            if (quote != '\0')
            {
                if (c == '\\') i++;
                else if (c == quote) quote = '\0';
                continue;
            }
            if (c == '/' && i + 1 < style.Length && style[i + 1] == '*')
            { leadingComment = colon < 0 && string.IsNullOrWhiteSpace(style[start..i]); comment = true; i++; continue; }
            if (c is '\'' or '"') { quote = c; continue; }
            if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (c == ':' && depth == 0 && colon < 0) colon = i;
            else if (c == ';' && depth == 0)
            {
                if (colon >= start) yield return new(start, colon + 1, i, style[start..colon].Trim());
                start = i + 1; colon = -1;
            }
        }
    }
}
