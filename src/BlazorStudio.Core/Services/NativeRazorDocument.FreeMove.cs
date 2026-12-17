using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;

namespace BlazorStudio.Core.Services;

public sealed partial class NativeRazorDocument
{
    /// <summary>Where the offset of a freely moved control is written. The control's own Razor code is never rewritten.</summary>
    internal enum FreeMoveMode
    {
        /// <summary>In the control's literal style. Blazor's form components pass it on to the HTML they render.</summary>
        Style,
        /// <summary>After the Razor expression in the style attribute.</summary>
        Append,
        /// <summary>On a div around a component, because a component need not accept a style.</summary>
        Wrap
    }

    public sealed record Offset(string Id, double Left, double Top, bool Translate = false, bool Inline = false);

    static readonly HashSet<string> FormComponents = ["EditForm", "InputText", "InputNumber", "InputDate", "InputCheckbox", "InputRadio", "InputFile", "InputTextArea", "InputSelect"];
    // A div is valid inside these, and their content is plain markup. Other components can
    // require children of a certain type, such as grid columns or named templates.
    static readonly HashSet<string> WrapParents = new("div section article main header footer nav aside li td th form fieldset details dialog figure figcaption blockquote EditForm Authorized NotAuthorized Authorizing".Split(' '), StringComparer.Ordinal);
    static readonly Regex AppendedOffset = new(@";?(?<display>display:inline-block;)?(?<offset>translate:-?\d+(?:\.\d+)?px -?\d+(?:\.\d+)?px;)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    readonly Dictionary<int, (RazorSyntaxNode Node, FreeMoveMode Mode)> freeMoves = [];
    // Divs that hold only one component and its offset, by the component's position.
    readonly Dictionary<int, RazorSyntaxNode> wrappers = [];

    internal FreeMoveMode? FreeMove(RazorSyntaxNode node) => freeMoves.TryGetValue(node.Start, out var move) ? move.Mode : null;
    internal bool IsWrapper(RazorSyntaxNode node) => wrappers.ContainsValue(node);
    /// <summary>A component moves and is deleted together with the div that holds its offset.</summary>
    NativeRazorElement WithWrapper(NativeRazorElement element) =>
        wrappers.TryGetValue(element.Syntax.Start, out var wrapper) ? Elements.FirstOrDefault(e => e.Syntax == wrapper) ?? element : element;

    static RazorSyntaxNode? StartTagOf(RazorSyntaxNode node) => node.Children.FirstOrDefault(c => c.Kind == "MarkupStartTagSyntax");
    static bool HasCode(RazorSyntaxNode node) => node.Descendants().Any(n => n.Kind.StartsWith("CSharp", StringComparison.Ordinal));

    void IndexFreeMoves(RazorSyntaxNode node, RazorSyntaxNode? parent = null)
    {
        if (node.Kind == "MarkupElementSyntax" && StartTagOf(node) is { Name.Length: > 0 } start)
        {
            if (FreeMoveModeOf(node, start, parent) is { } mode) freeMoves[node.Start] = (node, mode);
            parent = node;
        }
        foreach (var child in node.Children) IndexFreeMoves(child, parent);
    }

    FreeMoveMode? FreeMoveModeOf(RazorSyntaxNode node, RazorSyntaxNode start, RazorSyntaxNode? parent)
    {
        var name = start.Name!;
        var component = Components.Resolve(name) is not null || char.IsUpper(name[0]);
        if (!component && !Tags.Contains(name)) return null;
        var styles = start.Children.Where(a => a.Name == "style").ToArray();
        var spread = start.Children.Any(a => a.Name == "@attributes");
        var literal = styles.Length == 0 || styles.Length == 1 && !HasCode(styles[0]);
        if (!component)
            return spread || styles.Length > 1 ? null : literal ? FreeMoveMode.Style
                : Text[styles[0].ValueStart - 1] is '"' or '\'' ? FreeMoveMode.Append : null;
        if (FormComponents.Contains(name) && Components.Resolve(name) is null && literal && !spread) return FreeMoveMode.Style;
        if (parent is not null && HoldsOnly(parent, node)) { wrappers[node.Start] = parent; return null; }
        if (name is "PageTitle" or "ChildContent" || start.Children.Any(a => a.Name == "@key")) return null;
        return parent is null || WrapParents.Contains(StartTagOf(parent)?.Name ?? "") ? FreeMoveMode.Wrap : null;
    }

    bool HoldsOnly(RazorSyntaxNode parent, RazorSyntaxNode node)
    {
        var start = StartTagOf(parent)!;
        if (start.Name != "div") return false;
        var attributes = start.Children.Where(a => a.Name is not null && a.Kind is "MarkupAttributeBlockSyntax" or "MarkupMinimizedAttributeBlockSyntax").ToArray();
        if (attributes is not [{ Name: "style" } style] || HasCode(style)
            || !Text.Substring(style.ValueStart, style.ValueLength).Contains("position:relative", StringComparison.Ordinal)) return false;
        var end = parent.Children.FirstOrDefault(c => c.Kind == "MarkupEndTagSyntax");
        return end is not null && node.Start >= start.End && node.End <= end.Start
            && string.IsNullOrWhiteSpace(Text[start.End..node.Start]) && string.IsNullOrWhiteSpace(Text[node.End..end.Start]);
    }

    /// <summary>The offset after a style expression. The expression itself is not evaluated in Design.</summary>
    internal string AppendedStyle(RazorSyntaxNode style)
    {
        var match = AppendedOffset.Match(Text.Substring(style.ValueStart, style.ValueLength));
        return match.Success ? match.Groups["display"].Value + match.Groups["offset"].Value : "";
    }

    /// <summary>
    /// Moves controls by an offset from their place in the page, as one undoable edit. Returns the new ids
    /// of <paramref name="selection"/>, because ids are source positions.
    /// </summary>
    public async Task<string[]> MoveFreelyAsync(IReadOnlyList<Offset> offsets, IEnumerable<string> selection)
    {
        if (offsets.Count is 0 or > 200 || offsets.Select(o => o.Id).Distinct().Count() != offsets.Count)
            throw new WorkspaceOperationException("Choose between 1 and 200 distinct controls.");
        var selected = selection.Select(Find).ToArray();
        var changes = offsets.SelectMany(OffsetChanges).ToArray();
        var ids = selected.Select(e => (e.Syntax.Start + changes.Where(c => c.Span.End <= e.Syntax.Start).Sum(c => (c.NewText?.Length ?? 0) - c.Span.Length))
            .ToString(CultureInfo.InvariantCulture)).ToArray();
        await ChangeAsync(changes);
        return ids;
    }

    IEnumerable<TextChange> OffsetChanges(Offset offset)
    {
        if (!int.TryParse(offset.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var position) || !freeMoves.TryGetValue(position, out var move))
            throw new WorkspaceOperationException("This control cannot move freely here. Hold Shift while dragging to reorder it.");
        var (node, mode) = move;
        string left = NativeRazorLayout.Pixels(offset.Left), top = NativeRazorLayout.Pixels(offset.Top);
        if (mode == FreeMoveMode.Wrap)
            return [new(new TextSpan(node.Start, 0), $"<div style=\"position:relative;left:{left};top:{top};\">"), new(new TextSpan(node.End, 0), "</div>")];
        var start = StartTagOf(node)!;
        var style = start.Children.FirstOrDefault(a => a.Name == "style");
        var raw = style is null ? "" : Text.Substring(style.ValueStart, style.ValueLength);
        if (mode == FreeMoveMode.Append)
        {
            // The expression can set any position at run time, so never override it here.
            var match = AppendedOffset.Match(raw);
            var code = match.Success ? raw[..match.Index] : raw.TrimEnd();
            var display = offset.Inline || match.Groups["display"].Success ? "display:inline-block;" : "";
            return [new(new TextSpan(style!.ValueStart, style.ValueLength), code + (code.EndsWith(';') ? "" : ";") + display + $"translate:{left} {top};")];
        }
        var values = offset.Translate
            ? new Dictionary<string, string> { ["translate"] = left + " " + top }
            : new Dictionary<string, string> { ["position"] = "relative", ["left"] = left, ["top"] = top };
        if (offset.Translate && offset.Inline) values["display"] = "inline-block";
        var value = " style=\"" + Encode(NativeRazorLayout.Apply(System.Net.WebUtility.HtmlDecode(raw), values)) + "\"";
        var insertion = start.End - (Slice(start).EndsWith("/>", StringComparison.Ordinal) ? 2 : 1);
        while (char.IsWhiteSpace(Text[insertion - 1])) insertion--;
        return [new(style is null ? new TextSpan(insertion, 0) : new TextSpan(style.Start, style.Length), value)];
    }
}
