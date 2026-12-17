using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using BlazorStudio.Core.Runtime;
using Microsoft.CodeAnalysis.CSharp;

namespace BlazorStudio.Core.Services;

/// <summary>The outcome of reading an edited page .razor back into the designer model.</summary>
public sealed record RazorImportResult(PageDocument? Page, IReadOnlyList<CompileError> Errors, string Summary)
{
    public bool Succeeded => Page is not null && Errors.Count == 0;
}

/// <summary>
/// Reads the page markup that <see cref="CodeGenerator.Razor"/> produces, after the user edits it, and maps the
/// edits back onto the designer model. Controls are matched by their id attribute. The importer always works from
/// the page as it was before the edit session, so a control cut and pasted back keeps every property that the
/// markup does not show. It never runs code, and it reports anything it cannot represent instead of dropping it.
/// </summary>
public static partial class GeneratedRazorImporter
{
    private const string ErrorId = "BSRAZOR";

    public static RazorImportResult Apply(PageDocument basePage, string razor, IReadOnlySet<string>? memberNames = null)
    {
        var importer = new Importer(basePage, razor ?? "", memberNames ?? new HashSet<string>(StringComparer.Ordinal));
        return importer.Run();
    }

    // ---- Markup tree ------------------------------------------------------------------------------------------

    private abstract class Part { public int Offset; }
    private sealed class TextPart : Part { public string Text = ""; }
    private sealed class ExprPart : Part { public string Text = ""; }
    private sealed class Element : Part
    {
        public string Tag = "";
        public readonly List<Attr> Attrs = [];
        public readonly List<Part> Content = [];
        public Attr? Find(string name) => Attrs.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
        public string? Value(string name) => Find(name)?.Value;
        public IEnumerable<Element> Elements() => Content.OfType<Element>();
        public IEnumerable<Element> Descendants() => Elements().SelectMany(e => new[] { e }.Concat(e.Descendants()));
        public IEnumerable<string> ClassTokens() => (Value("class") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        public bool HasClass(string token) => ClassTokens().Contains(token, StringComparer.Ordinal);
    }
    private sealed record Attr(string Name, string? Value, int Offset);
    private sealed record Directive(string Name, string Value, int Offset);

    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
        { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr" };
    private static readonly HashSet<string> RazorKeywords = new(StringComparer.Ordinal)
        { "foreach", "for", "if", "else", "while", "do", "switch", "using", "lock", "try", "catch", "finally" };
    private static readonly HashSet<string> GeneratedUsings = new(StringComparer.Ordinal)
        { "Microsoft.AspNetCore.Components.Web", "BlazorStudio.Core.Runtime" };

    [GeneratedRegex(@"\bFire\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*\)")]
    private static partial Regex FireCall();
    [GeneratedRegex(@"^@?\(?\s*([A-Za-z_][A-Za-z0-9_]*)\s*\)?$")]
    private static partial Regex BareHandler();
    [GeneratedRegex(@"\b([A-Za-z_][A-Za-z0-9_]*)\s*\.")]
    private static partial Regex MemberAccess();

    private sealed class Importer(PageDocument basePage, string text, IReadOnlySet<string> memberNames)
    {
        private readonly List<CompileError> errors = [];
        private readonly List<Directive> directives = [];
        private readonly Element root = new() { Tag = "#root" };
        private int[] lineStarts = [0];

        // Mapping state
        private readonly PageDocument page = basePage.Clone();
        private Dictionary<string, FsControl> baseByName = new(StringComparer.Ordinal);
        private readonly HashSet<string> claimed = new(StringComparer.Ordinal);
        private readonly HashSet<string> idsInMarkup = new(StringComparer.Ordinal);
        private readonly HashSet<string> usedNames = new(StringComparer.Ordinal);
        private readonly List<FsControl> output = [];
        private readonly Dictionary<string, string> originalNames = new(StringComparer.Ordinal);
        private int added, renamed;
        private bool Responsive => page.Layout == PageLayout.Responsive;

        public RazorImportResult Run()
        {
            lineStarts = [0, .. text.Select((c, i) => (c, i)).Where(x => x.c == '\n').Select(x => x.i + 1)];
            try
            {
                Parse();
                if (errors.Count == 0) ReadDirectives();
                if (errors.Count == 0) Map();
            }
            catch (FormatException ex) { Error(text.Length, ex.Message); }
            if (errors.Count > 0) return new(null, errors, "");
            try
            {
                ControlRegistry.Validate(page);
            }
            catch (InvalidDataException ex)
            {
                Error(0, ex.Message);
                return new(null, errors, "");
            }
            var removed = basePage.Controls.Count(c => page.Controls.All(o => o.Id != c.Id));
            var parts = new List<string>();
            if (added > 0) parts.Add($"{added} added");
            if (removed > 0) parts.Add($"{removed} removed");
            if (renamed > 0) parts.Add($"{renamed} renamed");
            return new(page, errors, parts.Count == 0 ? "markup updated" : string.Join(", ", parts));
        }

        private void Error(int offset, string message)
        {
            var line = Array.BinarySearch(lineStarts, Math.Clamp(offset, 0, text.Length));
            if (line < 0) line = ~line - 1;
            errors.Add(new(line + 1, offset - lineStarts[line] + 1, ErrorId, message, true));
        }

        // ---- Tokenizer ------------------------------------------------------------------------------------------

        private void Parse()
        {
            var stack = new Stack<Element>();
            stack.Push(root);
            var i = 0;
            var n = text.Length;
            while (i < n)
            {
                var current = stack.Peek();
                if (At(i, "@*"))
                {
                    var end = text.IndexOf("*@", i + 2, StringComparison.Ordinal);
                    if (end < 0) { Error(i, "This Razor comment is never closed. End it with *@."); return; }
                    i = end + 2;
                }
                else if (At(i, "<!--"))
                {
                    var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    if (end < 0) { Error(i, "This HTML comment is never closed. End it with -->."); return; }
                    i = end + 3;
                }
                else if (At(i, "</"))
                {
                    var start = i;
                    i += 2;
                    var name = ReadName(ref i);
                    while (i < n && text[i] != '>') i++;
                    if (i >= n) { Error(start, $"</{name}> is missing its closing >."); return; }
                    i++;
                    if (!stack.Any(e => e != root && string.Equals(e.Tag, name, StringComparison.OrdinalIgnoreCase)))
                    {
                        Error(start, $"</{name}> has no matching <{name}>.");
                        continue;
                    }
                    while (stack.Peek() is var top && !string.Equals(top.Tag, name, StringComparison.OrdinalIgnoreCase))
                    {
                        Error(top.Offset, $"<{top.Tag}> is never closed.");
                        stack.Pop();
                    }
                    stack.Pop();
                }
                else if (text[i] == '<' && i + 1 < n && char.IsLetter(text[i + 1]))
                {
                    var element = ReadTag(ref i, out var selfClosing);
                    if (element is null) return;
                    current.Content.Add(element);
                    if (!selfClosing && !VoidTags.Contains(element.Tag)) stack.Push(element);
                }
                else if (text[i] == '@')
                {
                    if (current == root && LineStartsAt(i)) ReadDirective(ref i);
                    else current.Content.Add(ReadExpression(ref i));
                }
                else
                {
                    var start = i++;
                    while (i < n && text[i] != '<' && text[i] != '@') i++;
                    current.Content.Add(new TextPart { Offset = start, Text = text[start..i] });
                }
            }
            while (stack.Peek() != root) Error(stack.Pop().Offset, "This element is never closed.");
        }

        private bool At(int i, string token) => string.CompareOrdinal(text, i, token, 0, token.Length) == 0;
        private bool LineStartsAt(int i)
        {
            var j = i - 1;
            while (j >= 0 && text[j] is ' ' or '\t') j--;
            return j < 0 || text[j] == '\n';
        }

        private string ReadName(ref int i)
        {
            var start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is ':' or '-' or '_' or '.')) i++;
            return text[start..i];
        }

        private Element? ReadTag(ref int i, out bool selfClosing)
        {
            var start = i;
            selfClosing = false;
            i++;
            var element = new Element { Offset = start, Tag = ReadName(ref i) };
            while (true)
            {
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i >= text.Length) { Error(start, $"<{element.Tag}> is missing its closing >."); return null; }
                if (text[i] == '>') { i++; return element; }
                if (At(i, "/>")) { i += 2; selfClosing = true; return element; }
                var attrStart = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('=' or '>') && !At(i, "/>")) i++;
                var name = text[attrStart..i];
                if (name.Length == 0) { Error(i, $"Unexpected character in <{element.Tag}>."); return null; }
                var save = i;
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                string? value = null;
                if (i < text.Length && text[i] == '=')
                {
                    i++;
                    while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                    if (i < text.Length && text[i] is '"' or '\'')
                    {
                        var quote = text[i++];
                        var valueStart = i;
                        while (i < text.Length && text[i] != quote)
                        {
                            if (At(i, "@(")) i = SkipBalanced(i + 1);
                            else i++;
                        }
                        if (i >= text.Length) { Error(attrStart, $"The value of {name} is never closed."); return null; }
                        value = text[valueStart..i];
                        i++;
                    }
                    else
                    {
                        var valueStart = i;
                        while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '>') i++;
                        value = text[valueStart..i];
                    }
                }
                else i = save;
                element.Attrs.Add(new(name, value, attrStart));
            }
        }

        /// <summary>Skips a bracketed C# region starting at an opening ( { or [, ignoring brackets inside strings.</summary>
        private int SkipBalanced(int i)
        {
            var start = i;
            var depth = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (c is '(' or '{' or '[') depth++;
                else if (c is ')' or '}' or ']')
                {
                    depth--;
                    if (depth == 0) return i + 1;
                }
                else if (c == '"' || c == '\'')
                {
                    var verbatim = i > 0 && text[i - 1] == '@';
                    i++;
                    while (i < text.Length && text[i] != c)
                    {
                        if (!verbatim && text[i] == '\\') i++;
                        i++;
                    }
                }
                i++;
            }
            throw new FormatException($"A bracket opened on line {LineOf(start)} is never closed.");
        }

        private int LineOf(int offset)
        {
            var line = Array.BinarySearch(lineStarts, offset);
            return (line < 0 ? ~line - 1 : line) + 1;
        }

        private ExprPart ReadExpression(ref int i)
        {
            var start = i;
            i++;
            if (i < text.Length && text[i] == '@') { i++; return new() { Offset = start, Text = "@@" }; }
            if (i < text.Length && text[i] is '(' or '{') { i = SkipBalanced(i); return new() { Offset = start, Text = text[start..i] }; }
            var name = ReadIdentifier(ref i);
            if (RazorKeywords.Contains(name))
            {
                // The block's braces hold markup, so only its condition is skipped. The braces remain plain text.
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i < text.Length && text[i] == '(') i = SkipBalanced(i);
                return new() { Offset = start, Text = text[start..i] };
            }
            while (i < text.Length)
            {
                if (text[i] is '(' or '[') i = SkipBalanced(i);
                else if (text[i] == '.' && i + 1 < text.Length && (char.IsLetter(text[i + 1]) || text[i + 1] == '_')) { i++; ReadIdentifier(ref i); }
                else if (At(i, "?.") && i + 2 < text.Length && char.IsLetter(text[i + 2])) { i += 2; ReadIdentifier(ref i); }
                else break;
            }
            return new() { Offset = start, Text = text[start..i] };
        }

        private string ReadIdentifier(ref int i)
        {
            var start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
            return text[start..i];
        }

        private void ReadDirective(ref int i)
        {
            var start = i;
            i++;
            if (i < text.Length && text[i] == '{')
            {
                i = SkipBalanced(i);
                directives.Add(new("{", text[(start + 2)..(i - 1)].Trim(), start));
                return;
            }
            var name = ReadIdentifier(ref i);
            var valueStart = i;
            if (name is "code" or "functions")
            {
                Error(start, "C# members belong in the Code tab. Remove this @" + name + " block.");
                while (i < text.Length && text[i] != '{' && text[i] != '\n') i++;
                if (i < text.Length && text[i] == '{') i = SkipBalanced(i);
                return;
            }
            while (i < text.Length && text[i] != '\n') i++;
            directives.Add(new(name, text[valueStart..i].Trim(), start));
        }

        // ---- Directives -----------------------------------------------------------------------------------------

        private void ReadDirectives()
        {
            var sawPage = false;
            foreach (var d in directives)
            {
                switch (d.Name)
                {
                    case "page":
                        sawPage = true;
                        var route = ReadStringLiteral(d.Value);
                        if (route is null) { Error(d.Offset, "Write the route as a quoted string, for example @page \"/inventory\"."); break; }
                        if (!Responsive) { Error(d.Offset, "Fixed-position pages have no route. Switch the page to responsive layout in Page settings first."); break; }
                        if (!route.StartsWith('/')) { Error(d.Offset, "A page route must start with /."); break; }
                        page.Route = route;
                        break;
                    case "namespace":
                        if (d.Value.Length == 0 || d.Value.Split('.').Any(part => !SyntaxFacts.IsValidIdentifier(part)))
                            Error(d.Offset, "Enter a valid C# namespace after @namespace.");
                        else page.Namespace = d.Value;
                        break;
                    case "using":
                        if (!GeneratedUsings.Contains(d.Value.TrimEnd(';')))
                            Error(d.Offset, "Extra @using lines are not kept in a designer page. Add the using at the top of the Code tab instead.");
                        break;
                    case "inherits":
                        if (d.Value is not ("PageBase" or "BlazorStudio.Core.Runtime.PageBase"))
                            Error(d.Offset, "Designer pages must inherit PageBase.");
                        break;
                    case "{":
                        if (d.Value.Replace(" ", "") is not ("RefreshBindings();" or ""))
                            Error(d.Offset, "C# code belongs in the Code tab. Only @{ RefreshBindings(); } is kept here.");
                        break;
                    default:
                        Error(d.Offset, $"@{d.Name} is not supported in a designer page. Put C# in the Code tab and markup in elements.");
                        break;
                }
            }
            if (Responsive && !sawPage && !string.IsNullOrWhiteSpace(basePage.Route))
                Error(0, "A responsive page needs its @page route. Add it back, for example @page \"/\".");
        }

        private static string? ReadStringLiteral(string value)
        {
            value = value.Trim();
            if (value.Length < 2 || value[0] != '"' || value[^1] != '"') return null;
            var body = value[1..^1];
            var sb = new StringBuilder();
            for (var i = 0; i < body.Length; i++)
            {
                if (body[i] == '\\' && i + 1 < body.Length) { sb.Append(body[++i]); continue; }
                if (body[i] == '"') return null;
                sb.Append(body[i]);
            }
            return sb.ToString();
        }

        // ---- Mapping --------------------------------------------------------------------------------------------

        private void Map()
        {
            baseByName = page.Controls.ToDictionary(c => c.Name, StringComparer.Ordinal);
            foreach (var e in root.Descendants())
                if (e.Value("id") is { } id && !id.Contains('@')) idsInMarkup.Add(id);
            usedNames.UnionWith(memberNames);
            usedNames.Add(page.Name);
            WalkStructure(root, null);
            if (errors.Count > 0) return;

            var present = output.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            // Controls the markup never shows (such as tab pages inside a Tabs component) stay with their owner.
            foreach (var hidden in page.Controls.Where(c => !IsShownInMarkup(c) && !present.Contains(c.Id)).ToList())
                if (hidden.ParentId is { } owner && (present.Contains(owner) || page.Controls.Any(c => c.Id == owner && !IsShownInMarkup(c))))
                    output.Add(hidden);
            present = output.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            // Drop hidden controls whose owner was removed, including nested ones.
            bool changed;
            do
            {
                changed = output.RemoveAll(c => c.ParentId is { } p && !present.Contains(p) && !IsShownInMarkup(c)) > 0;
                present = output.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            } while (changed);
            foreach (var c in output)
                if (c.ParentId is { } p && !present.Contains(p)) c.ParentId = null;
            // Put hidden controls back where they were, right after the control that preceded them.
            var ordered = output.Where(IsShownInMarkup).ToList();
            var baseOrder = page.Controls;
            foreach (var hidden in output.Where(c => !IsShownInMarkup(c)).OrderBy(baseOrder.IndexOf))
            {
                var at = 0;
                for (var k = baseOrder.IndexOf(hidden) - 1; k >= 0; k--)
                {
                    var index = ordered.IndexOf(baseOrder[k]);
                    if (index >= 0) { at = index + 1; break; }
                }
                ordered.Insert(at, hidden);
            }
            page.Controls = ordered;
        }

        /// <summary>True when <see cref="CodeGenerator.Razor"/> writes the control as an element of its own.</summary>
        private bool IsShownInMarkup(FsControl control)
        {
            if (!Responsive) return true;
            var parentId = control.ParentId;
            var guard = 0;
            while (parentId is not null && guard++ < 70)
            {
                var owner = basePage.Controls.FirstOrDefault(c => c.Id == parentId);
                if (owner is null) return true;
                if (!RendersChildren(owner.Kind)) return false;
                parentId = owner.ParentId;
            }
            return true;
        }

        private static bool RendersChildren(ControlKind kind) =>
            new FsControl { Kind = kind }.IsContainer && kind != ControlKind.Tabs;

        /// <summary>Walks markup between controls: the page root, the responsive wrappers and container bodies.</summary>
        private void WalkStructure(Element node, FsControl? owner)
        {
            foreach (var part in node.Content)
            {
                switch (part)
                {
                    case TextPart t when !string.IsNullOrWhiteSpace(t.Text) && t.Text.Trim() is not ("{" or "}"):
                        Error(t.Offset + (t.Text.Length - t.Text.TrimStart().Length),
                            "Text must be inside an element here. Wrap it in <p>...</p> to add a paragraph.");
                        break;
                    case ExprPart x:
                        Error(x.Offset, "Razor code cannot go between controls. Put logic in the Code tab and bind it to a control.");
                        break;
                    case Element e when e.HasClass("bs-page") || e.HasClass("fs-page-node"):
                        WalkStructure(e, owner);
                        break;
                    case Element e when e.Tag is "WebComponentView" or "PageTabs":
                        Error(e.Offset, $"<{e.Tag}> belongs inside a control element. Give it a parent with an id.");
                        break;
                    case Element e:
                        MapControl(e, owner);
                        break;
                }
            }
        }

        private void MapControl(Element e, FsControl? owner)
        {
            var id = e.Value("id");
            if (id is not null && (id.Contains('@') || id.Trim().Length == 0))
            {
                Error(e.Offset, "A control's id must be its plain C# name, for example id=\"SaveButton\".");
                return;
            }
            id = id?.Trim();
            FsControl? control = null;
            string? reference = null;
            if (id is not null && baseByName.TryGetValue(id, out var existing))
            {
                control = existing;
                reference = id;
            }
            else if (id is not null && FindRenamedControl(e) is { } renamedFrom)
            {
                control = renamedFrom;
                reference = renamedFrom.Name;
            }

            if (control is not null)
            {
                if (!claimed.Add(control.Id))
                {
                    Error(e.Offset, $"{control.Name} appears more than once. Each control can be placed only once.");
                    return;
                }
                var expected = ExpectedTag(control.Kind);
                if (!string.Equals(expected, e.Tag, StringComparison.OrdinalIgnoreCase))
                {
                    Error(e.Offset, $"{reference} is a {control.Kind} and must stay a <{expected}>. Change a control's kind in the designer.");
                    return;
                }
                if (id != reference)
                {
                    if (!CanUseName(id!, e)) return;
                    originalNames[control.Id] = reference!;
                    control.Name = id!;
                    renamed++;
                }
                usedNames.Add(control.Name);
            }
            else
            {
                var kind = KindForNewElement(e);
                if (kind is null)
                {
                    Error(e.Offset, $"<{e.Tag}> cannot become a designer control. Use button, h1, p, a, img, input, select, label, nav, span or div.");
                    return;
                }
                var name = id;
                if (name is null)
                {
                    var suffix = 1;
                    do { name = kind + (suffix++).ToString(); } while (usedNames.Contains(name) || baseByName.ContainsKey(name) || idsInMarkup.Contains(name));
                }
                else if (!CanUseName(name, e)) return;
                usedNames.Add(name);
                var (x, y) = NextFreeSpot();
                control = PageDocument.NewControl(kind.Value, name, x, y);
                control.Text = "";
                added++;
            }

            if (Responsive || control.ParentId is null || owner is not null) control.ParentId = owner?.Id;
            output.Add(control);
            ReadProperties(control, e, reference);

            if (control.IsContainer && control.Kind != ControlKind.Tabs) WalkContainerBody(e, control);
            else CheckLeafBody(control, e);
        }

        private bool CanUseName(string name, Element e)
        {
            if (!SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None)
            {
                Error(e.Offset, $"'{name}' is not a valid C# name for a control.");
                return false;
            }
            if (name == page.Name || memberNames.Contains(name) || usedNames.Contains(name) || (baseByName.ContainsKey(name) && claimed.Contains(baseByName[name].Id)))
            {
                Error(e.Offset, $"'{name}' is already used by another control or a C# member.");
                return false;
            }
            return true;
        }

        /// <summary>An id that changed while the markup still says @OldName.Text is a rename, not a new control.</summary>
        private FsControl? FindRenamedControl(Element e)
        {
            var referenced = Expressions(e)
                .SelectMany(s => MemberAccess().Matches(s).Select(m => m.Groups[1].Value))
                .Where(name => baseByName.ContainsKey(name) && !idsInMarkup.Contains(name))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return referenced.Count == 1 && !claimed.Contains(baseByName[referenced[0]].Id) ? baseByName[referenced[0]] : null;
        }

        /// <summary>The control's own Razor expressions, skipping any child controls it contains.</summary>
        private static IEnumerable<string> Expressions(Element e)
        {
            foreach (var a in e.Attrs)
                if (a.Value is { } v && v.Contains('@')) yield return v;
            foreach (var part in e.Content)
            {
                if (part is ExprPart x) yield return x.Text;
                else if (part is Element child && child.Value("id") is null)
                    foreach (var s in Expressions(child)) yield return s;
            }
        }

        private (int X, int Y) NextFreeSpot()
        {
            if (Responsive) return (0, 0);
            var bottom = output.Concat(page.Controls).Where(c => c.ParentId is null).Select(c => c.Y + c.Height).DefaultIfEmpty(8).Max();
            return (24, bottom + 16);
        }

        private void WalkContainerBody(Element e, FsControl container)
        {
            // The panel caption and the component host are part of the container, not separate controls.
            foreach (var part in e.Content)
            {
                switch (part)
                {
                    case Element caption when caption.HasClass("fs-panel-caption"):
                        break;
                    case Element host when host.Tag == "WebComponentView":
                        WalkStructure(host, container);
                        break;
                    default:
                        var single = new Element { Tag = "#body", Offset = part.Offset };
                        single.Content.Add(part);
                        WalkStructure(single, container);
                        break;
                }
            }
        }

        private void CheckLeafBody(FsControl control, Element e)
        {
            if (e.Elements().FirstOrDefault(h => h.Tag == "WebComponentView")?.Elements().FirstOrDefault() is { } inside)
                Error(inside.Offset, $"{control.Name} cannot hold other controls. Move <{inside.Tag}> outside it.");
            if (control.Kind is ControlKind.Button or ControlKind.Label or ControlKind.Heading or ControlKind.Paragraph or ControlKind.NavLink
                && e.Elements().FirstOrDefault() is { } nested)
                Error(nested.Offset, $"{control.Name} holds plain text only. Move <{nested.Tag}> outside it, or put it in a container.");
        }

        private static string ExpectedTag(ControlKind kind) => kind switch
        {
            ControlKind.Button => "button",
            ControlKind.TextBox => "input",
            ControlKind.CheckBox => "label",
            ControlKind.Dropdown => "select",
            ControlKind.Navbar => "nav",
            ControlKind.Heading => "h1",
            ControlKind.Paragraph => "p",
            ControlKind.NavLink => "a",
            ControlKind.Image => "img",
            _ => "div"
        };

        private ControlKind? KindForNewElement(Element e)
        {
            switch (e.Tag.ToLowerInvariant())
            {
                case "button": return ControlKind.Button;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6": return ControlKind.Heading;
                case "p": return ControlKind.Paragraph;
                case "a": return ControlKind.NavLink;
                case "img": return ControlKind.Image;
                case "select": return ControlKind.Dropdown;
                case "nav": return ControlKind.Navbar;
                case "textarea": return ControlKind.TextArea;
                case "input":
                    return (e.Value("type") ?? "text").ToLowerInvariant() switch
                    {
                        "checkbox" => ControlKind.CheckBox,
                        "number" => ControlKind.NumberInput,
                        "date" => ControlKind.DatePicker,
                        "email" => ControlKind.EmailInput,
                        "password" => ControlKind.PasswordInput,
                        "search" => ControlKind.SearchBox,
                        "range" => ControlKind.RangeInput,
                        "color" => ControlKind.ColorPicker,
                        "file" => ControlKind.FilePicker,
                        "text" => ControlKind.TextBox,
                        _ => null
                    };
                case "label":
                    return e.Descendants().Any(d => d.Tag.Equals("input", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(d.Value("type"), "checkbox", StringComparison.OrdinalIgnoreCase)) ? ControlKind.CheckBox : ControlKind.Label;
                case "span": return ControlKind.Label;
                case "div":
                    if (!e.Elements().Any()) return ControlKind.Label;
                    return Responsive ? ControlKind.Container : ControlKind.Panel;
                default: return null;
            }
        }

        // ---- Properties -----------------------------------------------------------------------------------------

        private void ReadProperties(FsControl c, Element e, string? reference)
        {
            var r = reference ?? "\0";
            ReadClass(c, e, r, reference is not null);
            ReadStyle(c, e, r, reference is not null);

            switch (c.Kind)
            {
                case ControlKind.Button or ControlKind.Label or ControlKind.Heading or ControlKind.Paragraph or ControlKind.NavLink:
                    ReadText(c, e, e, r);
                    break;
                case ControlKind.CheckBox:
                    if (e.Descendants().FirstOrDefault(d => d.Tag.Equals("span", StringComparison.OrdinalIgnoreCase)) is { } span) ReadText(c, span, e, r);
                    else if (reference is null) ReadText(c, e, e, r);
                    else c.Text = "";
                    if (reference is null && e.Descendants().Any(d => d.Find("checked") is { Value: null or "" or "checked" or "true" })) c.Checked = true;
                    break;
                case ControlKind.Panel or ControlKind.Container or ControlKind.Row or ControlKind.Column or ControlKind.Card:
                    if (e.Elements().FirstOrDefault(d => d.HasClass("fs-panel-caption")) is { } caption) ReadText(c, caption, e, r);
                    else c.Text = "";
                    break;
                case ControlKind.Dropdown:
                    var options = e.Elements().Where(o => o.Tag.Equals("option", StringComparison.OrdinalIgnoreCase)).ToList();
                    if (options.Count > 0 && options.All(o => o.Content.All(p => p is TextPart)))
                        c.Items = options.Select(o => WebUtility.HtmlDecode(string.Concat(o.Content.Cast<TextPart>().Select(t => t.Text)).Trim())).ToList();
                    break;
                case ControlKind.Image:
                    if (e.Value("alt") is { } alt && !alt.Contains(r + ".Text", StringComparison.Ordinal)) c.Text = Literal(alt, e, "alt") ?? c.Text;
                    break;
            }

            ReadLiteral(e, "placeholder", r + ".Placeholder", value => c.Placeholder = value);
            if (c.Kind == ControlKind.Image) ReadLiteral(e, "src", r + ".Src", value => c.Src = value);
            if (c.Kind == ControlKind.NavLink) ReadLiteral(e, "href", r + ".SafeHref", value => c.Href = value);
            if (c.Kind is ControlKind.TextBox or ControlKind.Dropdown || reference is null) ReadLiteral(e, "value", r + ".Value", value => c.Value = value);

            if (e.Find("disabled") is { } disabled)
            {
                var value = disabled.Value?.Trim();
                if (value is null or "" or "disabled" or "true") c.Enabled = false;
                else if (value == "false") c.Enabled = true;
                else if (value != "@(!" + r + ".Enabled)")
                    Error(disabled.Offset, "disabled must be plain (disabled, true or false). Computed values are set from the Code tab.");
            }
            else if (reference is not null && c.Kind is ControlKind.Button or ControlKind.TextBox or ControlKind.Dropdown) c.Enabled = true;

            ReadEvents(c, e, reference is null);
        }

        private void ReadClass(FsControl c, Element e, string r, bool existing)
        {
            var tokens = e.ClassTokens().ToList();
            var generated = new HashSet<string>(StringComparer.Ordinal) { "fs-ctl", "fs-" + c.Kind.ToString().ToLowerInvariant(), "fs-page-layout" };
            var keepsProperty = tokens.Remove("@" + r + ".CssClass");
            tokens.Remove("@" + r + ".LayoutClass"); // Row/Column flow classes come from the Direction property.
            generated.UnionWith(["fs-flow", "fs-flow-row", "fs-flow-column"]);
            var extras = tokens.Where(t => !generated.Contains(t)).ToList();
            if (extras.FirstOrDefault(t => t.Contains('@')) is { } bad)
            {
                Error(e.Find("class")!.Offset, $"'{bad}' in class must be plain CSS class names. Set computed classes from the Code tab.");
                return;
            }
            if (existing && keepsProperty && extras.Count == 0) return;
            if (!existing && e.Find("class") is null) return;
            var current = existing && keepsProperty ? c.CssClass.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList() : [];
            c.CssClass = string.Join(' ', current.Concat(extras).Distinct(StringComparer.Ordinal));
        }

        private void ReadStyle(FsControl c, Element e, string r, bool existing)
        {
            if (e.Find("style") is not { } attr)
            {
                if (existing) c.Style = "";
                return;
            }
            var value = attr.Value ?? "";
            var token = value.Contains("@" + r + ".BoxStyle", StringComparison.Ordinal) ? "@" + r + ".BoxStyle"
                : value.Contains("@" + r + ".ResponsiveStyle", StringComparison.Ordinal) ? "@" + r + ".ResponsiveStyle" : null;
            var literal = (token is null ? value : value.Replace(token, "", StringComparison.Ordinal)).Trim().Trim(';').Trim();
            if (literal.Contains('@'))
            {
                Error(attr.Offset, "Inline styles must be plain CSS. Use the Styles tab or the Code tab for computed styles.");
                return;
            }
            literal = WebUtility.HtmlDecode(literal);
            if (token is null || !existing) c.Style = literal.Length == 0 ? "" : literal + ";";
            else if (literal.Length > 0)
            {
                var style = c.Style.Trim();
                c.Style = (style.Length == 0 || style.EndsWith(';') ? style : style + ";") + literal + ";";
            }
        }

        private void ReadText(FsControl c, Element holder, Element control, string r)
        {
            var meaningful = holder.Content.Where(p => p is not TextPart { Text: var t } || !string.IsNullOrWhiteSpace(t)).ToList();
            if (meaningful.Count == 1 && meaningful[0] is ExprPart x && x.Text == "@" + r + ".Text") return;
            if (meaningful.Count == 0) { c.Text = ""; return; }
            if (meaningful.All(p => p is TextPart or ExprPart { Text: "@@" }))
            {
                var raw = string.Concat(holder.Content.Select(p => p is ExprPart ? "@" : ((TextPart)p).Text)).Trim();
                c.Text = WebUtility.HtmlDecode(raw);
                return;
            }
            if (meaningful.OfType<Element>().Any()) return; // reported by CheckLeafBody when it matters
            Error(meaningful.First(p => p is ExprPart).Offset,
                $"Write plain text or @{(r == "\0" ? c.Name : r)}.Text inside {c.Name}. Computed text is set from the Code tab.");
        }

        private void ReadLiteral(Element e, string attribute, string reference, Action<string> set)
        {
            if (e.Find(attribute) is not { } attr || attr.Value is null) return;
            if (attr.Value.Trim() == "@" + reference) return;
            if (Literal(attr.Value, e, attribute) is { } value) set(value);
        }

        private string? Literal(string value, Element e, string attribute)
        {
            if (value.Replace("@@", "").Contains('@'))
            {
                Error(e.Find(attribute)!.Offset, $"{attribute} must be plain text here. Computed values are set from the Code tab.");
                return null;
            }
            return WebUtility.HtmlDecode(value.Replace("@@", "@"));
        }

        private void ReadEvents(FsControl c, Element e, bool isNew)
        {
            var bound = c.Binding.Source.Length > 0;
            switch (c.Kind)
            {
                case ControlKind.Button or ControlKind.Label or ControlKind.Image
                    or ControlKind.Panel or ControlKind.Container or ControlKind.Row or ControlKind.Column or ControlKind.Card:
                    c.OnClick = Handler(e.Find("@onclick")) ?? "";
                    break;
                case ControlKind.Grid:
                    var row = e.Descendants().FirstOrDefault(d => d.Find("@onclick") is not null);
                    c.OnClick = Handler(row?.Find("@onclick")) ?? "";
                    break;
                case ControlKind.TextBox when !bound:
                    c.OnChange = Handler(e.Find("@oninput")) ?? Handler(e.Find("@onchange")) ?? "";
                    break;
                case ControlKind.Dropdown when !bound:
                    c.OnChange = Handler(e.Find("@onchange")) ?? "";
                    break;
                case ControlKind.CheckBox when !bound:
                    var input = e.Descendants().FirstOrDefault(d => d.Tag.Equals("input", StringComparison.OrdinalIgnoreCase));
                    c.OnChange = Handler(input?.Find("@onchange")) ?? Handler(e.Find("@onchange")) ?? "";
                    break;
                default:
                    if (isNew)
                    {
                        if (Handler(e.Find("@onclick")) is { } click) c.OnClick = click;
                        if (Handler(e.Find("@onchange")) is { } change) c.OnChange = change;
                    }
                    break;
            }
        }

        private string? Handler(Attr? attr)
        {
            if (attr?.Value is not { } value) return null;
            if (FireCall().Match(value) is { Success: true } fire) return fire.Groups[1].Value;
            if (BareHandler().Match(value.Trim()) is { Success: true } bare && SyntaxFacts.IsValidIdentifier(bare.Groups[1].Value)) return bare.Groups[1].Value;
            return null;
        }
    }
}
