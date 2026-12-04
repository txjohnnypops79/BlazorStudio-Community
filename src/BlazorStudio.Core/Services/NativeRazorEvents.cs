using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

public sealed record NativeRazorHandler(string RazorText, string? CodeBehindText, string Name, int Line, bool InCodeBehind = false);
public static class NativeRazorEvents
{
    internal static bool SupportsClick(string tag) => tag is "button" or "a" or "input" or "div" or "span";
    public static string? DefaultEvent(NativeRazorElement element) => element.Tag is "input" or "select" or "textarea"
        ? "@onchange" : SupportsClick(element.Tag) ? "@onclick" : null;

    public static NativeRazorHandler EnsureDefaultHandler(NativeRazorDocument document, string id, string? codeBehind, string? requestedName = null)
    {
        var element = document.Find(id);
        if (DefaultEvent(element) != "@onchange") return EnsureClickHandler(document, id, codeBehind, requestedName);
        if (element.Attributes.Any(a => a.Name?.StartsWith("@bind", StringComparison.Ordinal) == true))
            throw new WorkspaceOperationException("This input uses @bind. Configure its binding callback in Code.");
        return EnsureHandler(document, element, codeBehind, "@onchange", "Microsoft.AspNetCore.Components.ChangeEventArgs", requestedName ?? element.Tag + "Changed");
    }
    public static NativeRazorHandler EnsureClickHandler(NativeRazorDocument document, string id, string? codeBehind, string? requestedName = null)
    {
        var element = document.Find(id);
        if (!SupportsClick(element.Tag)) throw new WorkspaceOperationException("This control has no supported default event. Assign its event in Code.");
        return EnsureHandler(document, element, codeBehind, "@onclick", "Microsoft.AspNetCore.Components.Web.MouseEventArgs", requestedName ?? element.Tag + "Click");
    }
    public static NativeRazorHandler EnsureComponentHandler(NativeRazorDocument document, string id, string? codeBehind, string eventName, string? requestedName = null)
    {
        var element = document.Find(id);
        var evt = element.Component?.Events.SingleOrDefault(e => e.Name == eventName) ?? throw new WorkspaceOperationException("Choose a registered component event.");
        if (evt.Diagnostic is not null) throw new WorkspaceOperationException(evt.Diagnostic);
        return EnsureHandler(document, element, codeBehind, eventName, evt.ArgumentType, requestedName ?? element.Component!.TypeName.Split('.').Last() + eventName);
    }
    static NativeRazorHandler EnsureHandler(NativeRazorDocument document, NativeRazorElement element, string? codeBehind, string eventName, string? argumentType, string requestedName)
    {
        var existing = document.Attribute(element, eventName);
        var name = existing.Length > 0 ? existing : requestedName;
        if (!SyntaxFacts.IsValidIdentifier(name) || name.StartsWith('@')) throw new WorkspaceOperationException("This event uses a C# expression. Open Code to edit or navigate it.");
        var codeDirectives = document.Parse.Root?.Descendants().Where(n => n.Kind == "RazorDirectiveSyntax" && n.Name is "code" or "functions").ToArray() ?? [];
        var inlineBodies = codeDirectives.Select(n => n.Descendants().FirstOrDefault(c => c.Kind == "CSharpCodeBlockSyntax" && c.Children.Any(x => x.Kind == "CSharpCodeBlockSyntax")))
            .Where(n => n is not null).Select(n => n!.Children.First(c => c.Kind == "CSharpCodeBlockSyntax")).ToArray();
        const string inlinePrefix = "class Inline {";
        var sources = inlineBodies.Select(n => (Text: inlinePrefix + document.Slice(n) + "}", Offset: n.Start)).ToList();
        if (codeBehind is not null) sources.Add((codeBehind, -1));
        var methods = sources.SelectMany(s => CSharpSyntaxTree.ParseText(s.Text).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.ValueText == name).Select(m => (Method: m, Source: s))).ToArray();
        if (methods.Length > 0)
        {
            if (methods.Length != 1 || !Compatible(methods[0].Method, argumentType)) throw new WorkspaceOperationException("The existing method has an ambiguous or incompatible callback signature. Use void/Task with no argument or the exact callback argument type.");
            var found = methods[0];
            var line = found.Source.Offset < 0 ? found.Method.GetLocation().GetLineSpan().StartLinePosition.Line + 1 : document.Text[..(found.Source.Offset + found.Method.SpanStart - inlinePrefix.Length)].Count(c => c == '\n') + 1;
            return new(document.Text, codeBehind, name, line, found.Source.Offset < 0);
        }
        if (existing.Length > 0) throw new WorkspaceOperationException("This handler may be inherited or declared elsewhere. No duplicate method was created. Open Code to locate it.");
        foreach (var source in sources)
        {
            var root = CSharpSyntaxTree.ParseText(source.Text).GetRoot();
            if (root.ContainsDiagnostics) throw new WorkspaceOperationException("Resolve C# syntax errors before creating an event handler.");
            var memberCollision = root.DescendantNodes().OfType<MemberDeclarationSyntax>().Any(m => m is PropertyDeclarationSyntax property && property.Identifier.ValueText == name || m is FieldDeclarationSyntax field && field.Declaration.Variables.Any(v => v.Identifier.ValueText == name) || m is EventDeclarationSyntax evt && evt.Identifier.ValueText == name);
            if (memberCollision) throw new WorkspaceOperationException("That name is already used by a C# member. Choose another handler name.");
        }
        var nl = document.NewLine;
        var argument = argumentType is null || eventName == "@onclick" ? "" : QualifiedArgument(argumentType) + " value";
        var stub = $"{nl}    private void {name}({argument}){nl}    {{{nl}        // Add your application logic here.{nl}    }}{nl}";
        if (codeBehind is not null)
        {
            var root = CSharpSyntaxTree.ParseText(codeBehind).GetRoot();
            var component = System.IO.Path.GetFileNameWithoutExtension(document.Path);
            var type = root.DescendantNodes().OfType<ClassDeclarationSyntax>().SingleOrDefault(c => c.Identifier.ValueText == component && c.Modifiers.Any(SyntaxKind.PartialKeyword));
            if (root.ContainsDiagnostics || type is null || type.CloseBraceToken.IsMissing) throw new WorkspaceOperationException("Cannot safely locate this component's partial class. Resolve it in Code.");
            var text = codeBehind.Insert(type.CloseBraceToken.SpanStart, stub);
            return new(document.Text, text, name, codeBehind[..type.CloseBraceToken.SpanStart].Count(c => c == '\n') + 2, true);
        }
        if (inlineBodies.Length > 0)
        {
            var body = inlineBodies[0];
            return new(document.Text.Insert(body.End, stub), null, name, document.Text[..body.End].Count(c => c == '\n') + 2);
        }
        return new(document.Text + nl + "@code {" + stub + "}" + nl, null, name, document.Text.Count(c => c == '\n') + 3);
    }
    private static string QualifiedArgument(string type) => type.TrimEnd('?') is "string" or "bool" or "int" or "decimal" or "object" ? type : "global::" + type;
    private static bool Compatible(MethodDeclarationSyntax method, string? argumentType)
    {
        if (method.TypeParameterList is not null || method.Modifiers.Any(SyntaxKind.StaticKeyword) || method.Modifiers.Any(SyntaxKind.AsyncKeyword) && method.ReturnType.ToString() == "void") return false;
        var returnType = method.ReturnType.ToString();
        if (returnType is not ("void" or "Task" or "System.Threading.Tasks.Task" or "global::System.Threading.Tasks.Task")) return false;
        if (method.ParameterList.Parameters.Count == 0) return true;
        if (argumentType is null || method.ParameterList.Parameters.Count != 1 || method.ParameterList.Parameters[0].Modifiers.Count > 0) return false;
        var actual = method.ParameterList.Parameters[0].Type?.ToString().Replace("global::", "", StringComparison.Ordinal);
        var expected = argumentType.Replace("global::", "", StringComparison.Ordinal);
        static string Normalize(string? type) => type?.Replace("System.String", "string", StringComparison.Ordinal).Replace("System.Boolean", "bool", StringComparison.Ordinal).Replace("System.Int32", "int", StringComparison.Ordinal).Replace("System.Decimal", "decimal", StringComparison.Ordinal).Replace("System.Object", "object", StringComparison.Ordinal) ?? "";
        return Normalize(actual) == Normalize(expected) || eventNameIsMouse(expected) && actual == "MouseEventArgs";
        static bool eventNameIsMouse(string type) => type == "Microsoft.AspNetCore.Components.Web.MouseEventArgs";
    }
}
