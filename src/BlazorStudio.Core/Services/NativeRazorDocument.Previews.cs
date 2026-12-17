using System.Net;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

public sealed partial class NativeRazorDocument
{
    string ExpressionSample(RazorSyntaxNode node)
    {
        // A literal caption such as @(busy ? "Saving…" : "Save") can show its
        // resting text without evaluating busy or calling any application code.
        if (node.Children.Any(c => c.Kind == "CSharpExplicitExpressionSyntax")
            && SyntaxFactory.ParseExpression(Slice(node).Trim()[1..]) is ParenthesizedExpressionSyntax
            { Expression: ConditionalExpressionSyntax { WhenFalse: LiteralExpressionSyntax literal } }
            && literal.IsKind(SyntaxKind.StringLiteralExpression))
            return literal.Token.ValueText;
        return "Value";
    }

    // These have no editable element, so the canvas moves them by source position.
    string Source(RazorSyntaxNode node) => FreeMove(node) is { } mode ? $" data-native-source=\"{node.Start}\" data-native-free=\"{mode.ToString().ToLowerInvariant()}\"" : "";

    void RenderBoundary(RazorSyntaxNode node, RazorSyntaxNode start, StringBuilder html, Action<RazorSyntaxNode> render)
    {
        string Literal(string key)
        {
            var attr = start.Children.FirstOrDefault(a => a.Name == key && a.ValueLength > 0);
            if (attr is null || attr.Descendants().Any(n => n.Kind.StartsWith("CSharp", StringComparison.Ordinal))) return "";
            return WebUtility.HtmlDecode(Text.Substring(attr.ValueStart, attr.ValueLength));
        }
        if (RenderFormComponent(node, start, html, render, Literal)) return;
        var title = Literal("Title");
        var hint = Literal("Placeholder");
        var folded = start.Children.Any(a => a.Name is "DialogClass" or "ConfirmButtonText" or "Context");
        html.Append(folded ? "<details" : "<div").Append(" class=\"native-boundary\" data-native-boundary").Append(Source(node)).Append(folded ? "><summary data-native-disclosure>" : "><small>")
            .Append(Encode(start.Name!)).Append(folded ? "</summary>" : "</small>");
        if (title.Length > 0) html.Append("<strong class=\"native-title\">").Append(Encode(title)).Append("</strong>");
        if (Literal("Subtitle") is { Length: > 0 } subtitle) html.Append("<span>").Append(Encode(subtitle)).Append("</span>");
        if (hint.Length > 0) html.Append("<input readonly tabindex=\"-1\" placeholder=\"").Append(Encode(hint)).Append("\" />");
        foreach (var child in node.Children.Where(c => c != start && c.Kind != "MarkupEndTagSyntax")) render(child);
        if (start.Children.Any(a => a.Name == "Columns"))
        {
            var titles = ColumnTitles(Literal("Columns").TrimStart('@'));
            html.Append("<table class=\"native-grid\" aria-label=\"Grid design sample\"><thead><tr>");
            foreach (var label in titles) html.Append("<th>").Append(Encode(label)).Append("</th>");
            html.Append("</tr></thead><tbody>");
            for (var row = 0; row < 3; row++)
            {
                html.Append("<tr>");
                foreach (var _ in titles) html.Append("<td><span></span></td>");
                html.Append("</tr>");
            }
            html.Append("</tbody></table>");
        }
        html.Append(folded ? "</details>" : "</div>");
    }

    // Blazor's built-in form components render plain HTML at run time. Draw that HTML so the
    // canvas shows real text boxes and selects instead of component names. Only literal
    // attributes are copied; bound values and other expressions are never evaluated.
    static readonly string[] FormAttributes = ["id", "class", "style", "title", "placeholder", "name", "rows", "cols", "min", "max", "step", "maxlength", "aria-label", "autocomplete"];
    // These render no page content: validation output is empty until the running form has errors,
    // and the others only affect navigation or the document head.
    static readonly HashSet<string> SilentComponents = ["DataAnnotationsValidator", "ObjectGraphDataAnnotationsValidator", "ValidationSummary", "ValidationMessage", "NavigationLock", "HeadContent", "FocusOnNavigate"];

    bool RenderFormComponent(RazorSyntaxNode node, RazorSyntaxNode start, StringBuilder html, Action<RazorSyntaxNode> render, Func<string, string> literal)
    {
        var name = start.Name!;
        if (SilentComponents.Contains(name)) return true;
        string? tag = null, type = null;
        switch (name)
        {
            case "EditForm": tag = "form"; break;
            case "InputText": tag = "input"; type = literal("type") is { Length: > 0 } t ? t : "text"; break;
            case "InputNumber": tag = "input"; type = "number"; break;
            case "InputDate": tag = "input"; type = literal("Type") switch { "InputDateType.DateTimeLocal" => "datetime-local", "InputDateType.Month" => "month", "InputDateType.Time" => "time", _ => "date" }; break;
            case "InputCheckbox": tag = "input"; type = "checkbox"; break;
            case "InputRadio": tag = "input"; type = "radio"; break;
            case "InputFile": tag = "input"; type = "file"; break;
            case "InputTextArea": tag = "textarea"; break;
            case "InputSelect": tag = "select"; break;
            case "InputRadioGroup":
                foreach (var child in node.Children.Where(c => c != start && c.Kind != "MarkupEndTagSyntax")) render(child);
                return true;
        }
        if (tag is null) return false;
        html.Append('<').Append(tag).Append(" data-native-boundary data-native-form-control=\"").Append(Encode(name)).Append('"');
        if (type is not null) html.Append(" type=\"").Append(Encode(type)).Append('"');
        foreach (var attribute in FormAttributes)
            if (literal(attribute) is { Length: > 0 } value) html.Append(' ').Append(attribute).Append("=\"").Append(Encode(value)).Append('"');
        if (tag is "input" or "textarea") html.Append(" readonly tabindex=\"-1\"");
        html.Append(Source(node));
        if (tag == "input") { html.Append(" />"); return true; }
        html.Append('>');
        foreach (var child in node.Children.Where(c => c != start && c.Kind != "MarkupEndTagSyntax")) render(child);
        html.Append("</").Append(tag).Append('>');
        return true;
    }

    // Read literal titles from a local field initializer. Razor templates are replaced
    // only in the temporary syntax input. Nothing is compiled or written to the page.
    IReadOnlyList<string> ColumnTitles(string field)
    {
        if (SyntaxFacts.IsValidIdentifier(field) && Parse.Root is { } root)
        {
            foreach (var directive in root.Descendants().Where(n => n.Kind == "RazorDirectiveSyntax" && n.Name is "code" or "functions"))
            {
                var block = directive.Descendants().FirstOrDefault(n => n.Kind == "CSharpCodeBlockSyntax" && n.Children.Any(c => c.Kind == "RazorMetaCodeSyntax"));
                if (block is null) continue;
                var code = new StringBuilder();
                foreach (var child in block.Children) Copy(child);
                var tree = CSharpSyntaxTree.ParseText("class Page " + code).GetRoot();
                var expression = tree.DescendantNodes().OfType<FieldDeclarationSyntax>().SelectMany(f => f.Declaration.Variables)
                    .FirstOrDefault(v => v.Identifier.ValueText == field)?.Initializer?.Value;
                if (expression is not BaseObjectCreationExpressionSyntax { Initializer: { } columns }) continue;
                var titles = columns.Expressions.Take(32).Select(column =>
                    (column as BaseObjectCreationExpressionSyntax)?.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>()
                    .FirstOrDefault(a => a.Left is IdentifierNameSyntax { Identifier.ValueText: "Title" })?.Right
                    is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) ? literal.Token.ValueText : "Column").ToArray();
                if (titles.Length > 0) return titles;
                void Copy(RazorSyntaxNode n)
                {
                    if (n.Kind == "CSharpTemplateBlockSyntax") code.Append("null");
                    else if (n.Children.Count == 0) code.Append(Slice(n));
                    else foreach (var c in n.Children) Copy(c);
                }
            }
        }
        return ["Column 1", "Column 2", "Column 3"];
    }
}
