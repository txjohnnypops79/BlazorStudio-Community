using System.Net;
using BlazorStudio.Core.Runtime;
using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace BlazorStudio.Core.Services;

public sealed record NativeRazorEdit(string Path, string Before, string After);
public sealed record NativeRazorElement(string Id, string Tag, RazorSyntaxNode Syntax, RazorSyntaxNode StartTag,
    RazorSyntaxNode? EndTag, IReadOnlyList<RazorSyntaxNode> Attributes, bool HasOpaqueContent, bool TextEditable)
{
    public CustomComponentDescriptor? Component { get; init; }
    internal int Scope { get; init; } = -1;
    public bool CanNest => Component is not null ? Component.AllowsChildren && !Component.Generic : EndTag is not null && NativeRazorDocument.Containers.Contains(Tag);
}

/// <summary>Edits the original Razor text at positions identified by the Razor parser. Unchanged markup and C# stay exactly as written.</summary>
public sealed partial class NativeRazorDocument
{
    internal static readonly HashSet<string> Containers = new("div section article main header footer nav aside ul ol li table thead tbody tfoot tr td th form fieldset details dialog summary figure figcaption blockquote select optgroup".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> Tags = new(("h1 h2 h3 h4 h5 h6 p span a button input label textarea select option img br hr strong em b i small pre code progress meter video audio source canvas dl dt dd caption colgroup col legend output datalist " + string.Join(' ', Containers)).Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> EditableAttributes = new("class id title style placeholder href src alt width height loading target rel download hidden readonly multiple accept minlength maxlength pattern autocomplete size selected label for reversed start scope colspan rowspan low high optimum type name value disabled checked required open min max step rows cols role aria-label".Split(' '), StringComparer.Ordinal);
    public string Text { get; private set; }
    public string Path { get; }
    public RazorParseResult Parse { get; private set; }
    /// <summary>Supported elements in document order.</summary>
    public List<NativeRazorElement> Elements { get; } = [];
    // Built once per parse so lookups by id, parent and children are O(1) instead of scanning Elements.
    readonly Dictionary<string, NativeRazorElement> byId = new(StringComparer.Ordinal);
    readonly Dictionary<string, NativeRazorElement> parents = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<NativeRazorElement>> children = new(StringComparer.Ordinal);
    const string RootKey = "";
    public List<string> Notices { get; } = [];
    public bool Editable => Parse.Root is not null && Parse.Errors.Length == 0;
    private readonly Stack<(string Before, string After)> undo = [], redo = [];
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public CustomComponentRegistry Components { get; private set; } = new();
    private NativeRazorDocument(string text, string path, RazorParseResult parse) { Text = text; Path = path; Parse = parse; Index(); }
    public static async Task<NativeRazorDocument> OpenAsync(string text, string path, CancellationToken token = default) => new(text, path, await RazorSourceParser.ParseAsync(text, path, token));
    public static async Task<NativeRazorDocument> OpenAsync(string text, string path, CustomComponentRegistry components, CancellationToken token = default)
    { var document = await OpenAsync(text, path, token); document.SetComponents(components); return document; }
    public void SetComponents(CustomComponentRegistry components) { Components = components; Index(); }
    public string Slice(RazorSyntaxNode node) => Text.Substring(node.Start, node.Length);
    public string Attribute(NativeRazorElement element, string name)
    {
        var attr = element.Attributes.FirstOrDefault(a => element.Component is null ? a.Name == name : string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
        return attr is null ? "" : WebUtility.HtmlDecode(Text.Substring(attr.ValueStart, attr.ValueLength));
    }
    public string InnerText(NativeRazorElement element) => element.TextEditable ? WebUtility.HtmlDecode(Text[element.StartTag.End..element.EndTag!.Start]) : "";
    public NativeRazorElement Find(string id) => TryFind(id) ?? throw new WorkspaceOperationException("The selected element changed. Select it again.");
    public NativeRazorElement? TryFind(string? id) => id is not null && byId.TryGetValue(id, out var element) ? element : null;
    void Index()
    {
        var previous = regions.Values.ToArray();
        regions.Clear(); Elements.Clear(); byId.Clear(); parents.Clear(); children.Clear(); Notices.Clear(); Notices.AddRange(Parse.Errors);
        foreach (var component in Components.Components.Where(c => c.IsStale)) Notices.Add(component.DisplayName + ": metadata is stale. Register its source again; existing markup is code-only until refreshed.");
        if (Parse.Root is null) return;
        var opaque = new Dictionary<RazorSyntaxNode, bool>(ReferenceEqualityComparer.Instance);
        // Each node's answer is cached, so checking every element's body stays linear in the tree size.
        bool Opaque(RazorSyntaxNode n)
        {
            if (opaque.TryGetValue(n, out var known)) return known;
            var result = n.Kind == "CSharpCodeBlockSyntax"
                || n.Kind == "MarkupElementSyntax" && !KnownTag(n.Children.FirstOrDefault(c => c.Kind == "MarkupStartTagSyntax")?.Name ?? "")
                || n.Children.Any(Opaque);
            return opaque[n] = result;
        }
        Walk(Parse.Root, -1, null);
        void Walk(RazorSyntaxNode node, int scope, NativeRazorElement? parent)
        {
            if (node.Kind == "MarkupElementSyntax")
            {
                var start = node.Children.FirstOrDefault(c => c.Kind == "MarkupStartTagSyntax");
                var component = start?.Name is { } tag ? Components.Resolve(tag) : null;
                if (start?.Name is not { } name || name == "PageTitle") return;
                var end = node.Children.FirstOrDefault(c => c.Kind == "MarkupEndTagSyntax");
                var body = node.Children.Where(c => c != start && c != end).ToArray();
                if (!Tags.Contains(name) && (component is null || component.Generic))
                {
                    Notices.Add($"{name} at offset {node.Start}: read-only boundary.");
                    if (char.IsUpper(name[0])) foreach (var child in body) Walk(child, node.Start, parent);
                    return;
                }
                var attributes = start.Children.Where(c => c.Kind is "MarkupAttributeBlockSyntax" or "MarkupMinimizedAttributeBlockSyntax").ToArray();
                var unknownAttributes = start.Children.Any(c => !attributes.Contains(c) && !string.IsNullOrWhiteSpace(Slice(c)));
                bool DynamicAttribute(RazorSyntaxNode attribute)
                {
                    if (attribute.Name is "@attributes" or "@key" || attribute.Name?.StartsWith("@bind", StringComparison.Ordinal) == true) return true;
                    if (component?.Parameters.FirstOrDefault(p => string.Equals(p.Name, attribute.Name, StringComparison.OrdinalIgnoreCase) && p.Kind != ComponentParameterKind.Unsupported) is { } parameter) return ReadParameter(attribute, parameter).IsExpression;
                    return attribute.Descendants().Any(c => c.Kind.StartsWith("CSharp", StringComparison.Ordinal));
                }
                var dynamicAttributes = attributes.Any(DynamicAttribute);
                var element = new NativeRazorElement(node.Start.ToString(System.Globalization.CultureInfo.InvariantCulture), name, node, start, end, attributes, body.Any(Opaque) || unknownAttributes || dynamicAttributes,
                    component is null && end is not null && body.All(c => c.Kind == "MarkupTextLiteralSyntax")) { Component = component, Scope = scope };
                Add(element, parent);
                if (component is not null) { Notices.AddRange(component.Diagnostics); Notices.Add(component.DisplayName + ": safe placeholder; application code is not executed in Design."); }
                if (component is null || component.AllowsChildren) foreach (var child in body) Walk(child, scope, element);
                return;
            }
            if (node.Kind == "CSharpCodeBlockSyntax")
            {
                if (ReadRegion(node) is { } region)
                {
                    var ordinal = regions.Count;
                    if (ordinal < previous.Length && previous[ordinal].Branches.Select(b => b.Label).SequenceEqual(region.Branches.Select(b => b.Label)))
                        region.Selected = previous[ordinal].Selected;
                    regions[node.Start] = region;
                    foreach (var branch in region.Branches)
                        foreach (var child in branch.Body) Walk(child, branch.Scope, parent);
                    return;
                }
                var directive = node.Descendants().FirstOrDefault(n => n.Kind == "RazorDirectiveSyntax");
                Notices.Add(directive is not null ? $"@{directive.Name} is preserved in source." : $"Dynamic Razor at offset {node.Start} is read-only. Use application Preview for its live output.");
                return;
            }
            foreach (var child in node.Children) Walk(child, scope, parent);
        }
    }
    void Add(NativeRazorElement element, NativeRazorElement? parent)
    {
        Elements.Add(element);
        byId[element.Id] = element;
        if (parent is not null) parents[element.Id] = parent;
        var key = parent?.Id ?? RootKey;
        if (!children.TryGetValue(key, out var siblings)) children[key] = siblings = [];
        siblings.Add(element);
    }
    bool KnownTag(string tag) => Tags.Contains(tag) || Components.Resolve(tag) is { Generic: false };
    public Task SetAttributeAsync(string id, string name, string value) => ChangeAsync(AttributeChange(id, name, value));
    TextChange AttributeChange(string id, string name, string value)
    {
        if (!EditableAttributes.Contains(name) && name is not ("@onclick" or "@onchange")) throw new WorkspaceOperationException("This attribute is code-only.");
        var element = Find(id);
        if (element.Component is not null) throw new WorkspaceOperationException("Use the typed component parameter editor.");
        if (NativeElementProperties.IsReadOnly(element, name)) throw new WorkspaceOperationException("This property is controlled by Razor code or a binding. Edit it in Code.");
        var matches = element.Attributes.Where(a => a.Name == name).ToArray();
        if (matches.Length > 1) throw new WorkspaceOperationException("Duplicate attributes must be resolved in Code.");
        var attr = matches.SingleOrDefault();
        if (attr is not null && attr.Descendants().Any(n => n.Kind.StartsWith("CSharp", StringComparison.Ordinal))) throw new WorkspaceOperationException("This attribute contains C# and is code-only.");
        var replacement = value.Length == 0 ? "" : " " + name + "=\"" + Encode(value) + "\"";
        var insertion = element.StartTag.End - (Slice(element.StartTag).EndsWith("/>", StringComparison.Ordinal) ? 2 : 1);
        return new TextChange(attr is null ? new TextSpan(insertion, 0) : new TextSpan(attr.Start, attr.Length), replacement);
    }
    public Task SetBooleanAttributeAsync(string id, string name, bool value)
    {
        if (!NativeElementProperties.For(this, Find(id)).Any(p => p.Name == name && p.Editor == "checkbox"))
            throw new WorkspaceOperationException("Choose a supported boolean property.");
        return SetAttributeAsync(id, name, value ? name : "");
    }
    public IReadOnlyList<NativeRazorElement> ChildrenOf(string id) => children.TryGetValue(id, out var list) ? list : [];
    public NativeRazorElement? ParentElement(string id) => ParentOf(Find(id));
    public async Task SetTextAsync(string id, string value)
    {
        var element = Find(id);
        if (!element.TextEditable) throw new WorkspaceOperationException("Only literal text can be edited here. This element contains nested or dynamic content.");
        await ChangeAsync(new TextChange(TextSpan.FromBounds(element.StartTag.End, element.EndTag!.Start), Encode(value)));
    }
    public async Task DeleteAsync(string id)
    {
        var element = Find(id);
        if (element.HasOpaqueContent) throw new WorkspaceOperationException("This element contains code-only regions. Delete or change it in Code to preserve your intent.");
        await ChangeAsync(new TextChange(new TextSpan(element.Syntax.Start, element.Syntax.Length), ""));
    }
    public Task AddAsync(string? parentId, string tag, string? beforeId = null)
    {
        if (!Tags.Contains(tag)) throw new WorkspaceOperationException("Choose a supported HTML element.");
        var fragment = tag is "input" or "img" or "br" or "hr" ? $"<{tag} />" : $"<{tag}>{(Containers.Contains(tag) ? "" : tag == "button" ? "Button" : "Text")}</{tag}>";
        return AddFragmentAsync(parentId, tag, fragment, beforeId);
    }

    public Task AddToolAsync(string? parentId, ControlKind kind, string? beforeId = null)
    {
        var fragment = NativeToolbox.Markup(kind);
        var tag = fragment[1..fragment.IndexOfAny([' ', '>'])];
        return AddFragmentAsync(parentId, tag, fragment, beforeId);
    }

    Task AddFragmentAsync(string? parentId, string tag, string fragment, string? beforeId)
    {
        var parent = parentId is null ? null : Find(parentId);
        if (parent is not null && !parent.CanNest) throw new WorkspaceOperationException("Drop into a supported container.");
        ValidateNesting(parent?.Component is null ? parent?.Tag : null, tag);
        var before = beforeId is null ? null : Find(beforeId);
        if (before is not null && ParentOf(before)?.Id != parentId) throw new WorkspaceOperationException("Choose a sibling inside the target container.");
        return ChangeAsync(InsertFragment(parent, before, fragment));
    }
    public async Task MoveAsync(string id, string? parentId, string? beforeId = null)
    {
        var element = Find(id); var parent = parentId is null ? null : Find(parentId); var before = beforeId is null ? null : Find(beforeId);
        if (element.Scope != (before?.Scope ?? parent?.Scope ?? -1))
            throw new WorkspaceOperationException("A move cannot cross a component, template, loop or conditional branch.");
        if (element.HasOpaqueContent || parent is not null && !parent.CanNest) throw new WorkspaceOperationException("Only supported static elements can be moved into containers.");
        ValidateNesting(parent?.Component is null ? parent?.Tag : null, element.Tag);
        var position = before?.Syntax.Start ?? parent?.EndTag?.Start ?? (parent is { Component: not null } ? parent.StartTag.End - 2 : RootInsertion());
        if (position >= element.Syntax.Start && position <= element.Syntax.End) throw new WorkspaceOperationException("An element cannot be moved into itself.");
        if (before is not null && ParentOf(before)?.Id != parentId) throw new WorkspaceOperationException("Choose a sibling inside the target container.");
        await ChangeAsync(new TextChange(new TextSpan(element.Syntax.Start, element.Syntax.Length), ""), InsertFragment(parent, before, Slice(element.Syntax), false));
    }
    NativeRazorElement? ParentOf(NativeRazorElement element) => parents.GetValueOrDefault(element.Id);
    TextChange InsertFragment(NativeRazorElement? parent, NativeRazorElement? before, string fragment, bool addNewLines = true)
    {
        if (before is not null && before.Scope != (parent?.Scope ?? -1))
            throw new WorkspaceOperationException("Select a container inside the same component, template or branch.");
        if (parent is { Component: not null, EndTag: null } && Slice(parent.StartTag).EndsWith("/>", StringComparison.Ordinal))
            return new(new TextSpan(parent.StartTag.End - 2, 2), ">" + NewLine + fragment + NewLine + "</" + parent.Tag + ">");
        return new(new TextSpan(before?.Syntax.Start ?? parent?.EndTag?.Start ?? RootInsertion(), 0), (addNewLines ? NewLine : "") + fragment + (addNewLines ? NewLine : ""));
    }
    static void ValidateNesting(string? parent, string child)
    {
        var valid = parent switch { "ul" or "ol" => child == "li", "select" => child is "option" or "optgroup", "optgroup" => child == "option", "table" => child is "thead" or "tbody" or "tfoot" or "caption" or "colgroup", "thead" or "tbody" or "tfoot" => child == "tr", "tr" => child is "td" or "th", _ => child is not ("td" or "th" or "tr" or "thead" or "tbody" or "tfoot" or "option" or "optgroup" or "li") };
        if (!valid) throw new WorkspaceOperationException("That HTML element needs a compatible parent container.");
    }
    int RootInsertion() => Parse.Root?.Descendants().Where(n => n.Kind == "RazorDirectiveSyntax" && n.Name is "code" or "functions").Select(n => n.Start).DefaultIfEmpty(Text.Length).Min() ?? Text.Length;
    public string NewLine => Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
    public async Task UndoAsync() { if (undo.TryPeek(out var change)) { if (Text != change.After) throw new WorkspaceOperationException("Source changed; visual history cannot overwrite it."); await ReplaceAsync(change.Before); undo.Pop(); redo.Push(change); } }
    public async Task RedoAsync() { if (redo.TryPeek(out var change)) { if (Text != change.Before) throw new WorkspaceOperationException("Source changed; visual history cannot overwrite it."); await ReplaceAsync(change.After); redo.Pop(); undo.Push(change); } }
    async Task ChangeAsync(params TextChange[] changes)
    {
        if (!Editable) throw new WorkspaceOperationException("Resolve Razor syntax errors in Code before visual editing.");
        var before = Text;
        var after = SourceText.From(Text).WithChanges(changes).ToString();
        await ReplaceAsync(after); undo.Push((before, after)); redo.Clear();
    }
    async Task ReplaceAsync(string text)
    {
        var parsed = await RazorSourceParser.ParseAsync(text, Path);
        if (parsed.Root is null || parsed.Errors.Length > 0) throw new WorkspaceOperationException("The visual change would introduce invalid Razor. " + string.Join(" ", parsed.Errors));
        Text = text; Parse = parsed; Index();
    }
    public static string Encode(string value) => WebUtility.HtmlEncode(value).Replace("@", "&#64;", StringComparison.Ordinal);

    public string RenderHtml(string? layoutBody = null)
        => RenderWithAssets(layoutBody, null);

    internal string RenderWithAssets(string? layoutBody, Func<string, string?>? imageSource)
    {
        if (Parse.Root is null) return "<p>Open Code to edit this file.</p>";
        var result = new StringBuilder(); Render(Parse.Root); return result.ToString();
        void Render(RazorSyntaxNode node)
        {
            if (node.Kind == "MarkupElementSyntax")
            {
                var element = TryFind(node.Start.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } found && found.Syntax == node ? found : null;
                if (element is null)
                {
                    var start = node.Children.FirstOrDefault(c => c.Kind == "MarkupStartTagSyntax");
                    if (start?.Name is not { Length: > 0 } name || name == "PageTitle") return;
                    if (!char.IsUpper(name[0])) { Placeholder(name + " · code only"); return; }
                    RenderBoundary(node, start, result, Render); return;
                }
                if (element.Component is { } component)
                {
                    result.Append("<div class=\"native-component\" data-native-id=\"").Append(element.Id).Append('"');
                    if (element.CanNest) result.Append(" data-native-container=\"true\"");
                    result.Append("><div class=\"native-component-label\">")
                        .Append(WebUtility.HtmlEncode(component.Preview.Label.Length == 0 ? component.DisplayName : component.Preview.Label)).Append(" · safe preview</div>");
                    foreach (var parameter in component.Parameters.Where(p => p.Kind != ComponentParameterKind.Unsupported))
                    {
                        var value = GetParameter(element.Id, parameter.Name);
                        result.Append("<span class=\"native-component-value\">").Append(WebUtility.HtmlEncode(parameter.Name + ": " + (value.IsExpression ? "expression" : value.Value?.ToString() ?? "default"))).Append("</span>");
                    }
                    if (component.AllowsChildren) { result.Append("<div class=\"native-component-content\">"); foreach (var child in node.Children.Where(c => c != element.StartTag && c != element.EndTag)) Render(child); result.Append("</div>"); }
                    result.Append("</div>"); return;
                }
                result.Append('<').Append(element.Tag).Append(" data-native-id=\"").Append(element.Id).Append('"');
                if (element.CanNest) result.Append(" data-native-container=\"true\"");
                if (NativeElementProperties.IsReadOnly(element, "style")) result.Append(" data-native-layout-locked=\"true\"");
                foreach (var attr in element.Attributes.Where(a => a.Name is not null && EditableAttributes.Contains(a.Name)))
                {
                    var value = Attribute(element, attr.Name!);
                    if (attr.Name == "src" && element.Tag == "img")
                    {
                        value = imageSource?.Invoke(value) ?? NativeDesignAssets.ExternalImage(value) ?? "";
                        if (value.Length == 0) continue;
                    }
                    else if (value.Contains('@') || attr.Descendants().Any(n => n.Kind.StartsWith("CSharp", StringComparison.Ordinal))) continue;
                    else if (attr.Name is "href" or "src" && !value.StartsWith('#')) continue;
                    result.Append(' ').Append(attr.Name).Append("=\"").Append(WebUtility.HtmlEncode(value)).Append('"');
                }
                if (element.Tag == "img") result.Append(" referrerpolicy=\"no-referrer\"");
                result.Append('>');
                foreach (var child in node.Children.Where(c => c != element.StartTag && c != element.EndTag)) Render(child);
                if (element.EndTag is not null) result.Append("</").Append(element.Tag).Append('>');
                return;
            }
            if (node.Kind == "CSharpCodeBlockSyntax")
            {
                if (layoutBody is not null && Slice(node).Trim() == "@Body") { result.Append(layoutBody); return; }
                if (regions.TryGetValue(node.Start, out var region))
                {
                    if (region.Selected >= 0)
                        foreach (var child in region.Branches[region.Selected].Body) Render(child);
                    return;
                }
                if (!node.Children.Any(n => n.Kind is "RazorDirectiveSyntax" or "RazorUsingDirectiveSyntax"))
                    Placeholder(node.Children.Any(n => n.Kind is "CSharpImplicitExpressionSyntax" or "CSharpExplicitExpressionSyntax") ? ExpressionSample(node) : "Code only");
                return;
            }
            if (node.Kind == "MarkupTextLiteralSyntax") { result.Append(WebUtility.HtmlEncode(WebUtility.HtmlDecode(Slice(node)))); return; }
            if (node.Kind is "MarkupCommentBlockSyntax" or "RazorCommentBlockSyntax") return;
            foreach (var child in node.Children) Render(child);
        }
        void Placeholder(string label) => result.Append("<span class=\"native-readonly\" contenteditable=\"false\">").Append(WebUtility.HtmlEncode(label)).Append("</span>");
    }
}
