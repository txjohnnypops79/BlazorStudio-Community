using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

public static class NativeRazorFiles
{
    public static bool ValidName(string name) => SyntaxFacts.IsValidIdentifier(name) && !name.StartsWith('@') && char.IsUpper(name[0]);
    public static async Task<IReadOnlyList<WorkspaceFileChange>> CreateAsync(WorkspaceSolution solution, string projectPath, string folder, string name, string? route, bool scopedCss, CancellationToken token = default)
    {
        projectPath = WorkspacePaths.Project(solution, projectPath);
        var projectXml = XDocument.Load(projectPath);
        var sdk = projectXml.Root?.Attribute("Sdk")?.Value ?? "";
        if (!sdk.Contains("Microsoft.NET.Sdk.Web", StringComparison.Ordinal) && !sdk.Contains("Microsoft.NET.Sdk.Razor", StringComparison.Ordinal)) throw new WorkspaceOperationException("Choose a Blazor/Razor SDK project to add components.");
        var root = Path.GetDirectoryName(projectPath)!;
        folder = Path.GetFullPath(folder);
        WorkspacePaths.RejectLinks(folder);
        if (!Directory.Exists(folder) || folder != root && !folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new WorkspaceOperationException("Choose a folder within the project.");
        if (!ValidName(name)) throw new WorkspaceOperationException("Use a C# component name beginning with an uppercase letter, such as StockPage.");
        var project = solution.Projects.Single(p => p.Path == projectPath);
        var files = Flatten(project.Children).Where(n => !n.IsDirectory).ToArray();
        if (files.Any(f => Path.GetFileNameWithoutExtension(f.Path).Equals(name, StringComparison.OrdinalIgnoreCase))) throw new WorkspaceOperationException("A component with that name already exists in this project.");
        if (route is not null)
        {
            if (!route.StartsWith('/') || route.Any(c => char.IsWhiteSpace(c) || c is '"' or '@' or '\\' or '{' or '}' or '?' or '#')) throw new WorkspaceOperationException("Use a literal route such as /stock. Add route parameters later in Code.");
            foreach (var file in files.Where(f => f.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)))
            {
                var text = await File.ReadAllTextAsync(file.Path, token);
                if (!text.Contains("@page", StringComparison.Ordinal)) continue;
                var parsed = await RazorSourceParser.ParseAsync(text, file.Path, token);
                if (parsed.Root is null || parsed.Errors.Length > 0) throw new WorkspaceOperationException("Cannot verify route uniqueness until Razor syntax errors are resolved: " + file.Name);
                foreach (var directive in parsed.Root.Descendants().Where(n => n.Kind == "RazorDirectiveSyntax" && n.Name == "page"))
                {
                    var literal = directive.Descendants().Where(n => n.Kind == "CSharpStatementLiteralSyntax").Select(n => text.Substring(n.Start, n.Length).Trim()).FirstOrDefault(s => s.StartsWith('"'));
                    if (literal is not null && SyntaxFactory.ParseExpression(literal) is LiteralExpressionSyntax expr && expr.Token.ValueText.TrimEnd('/').Equals(route.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) throw new WorkspaceOperationException("That route is already used by " + file.Name);
                }
            }
        }
        var xml = XDocument.Load(projectPath);
        var ns = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "RootNamespace")?.Value ?? Path.GetFileNameWithoutExtension(projectPath).Replace('-', '_');
        if (!SyntaxFactory.ParseName(ns).ContainsDiagnostics && ns.Length > 0) { } else throw new WorkspaceOperationException("Set a valid RootNamespace in the project before adding components.");
        var path = Path.Combine(folder, name + ".razor");
        var header = (route is null ? "" : $"@page \"{route}\"\n") + "@using Microsoft.AspNetCore.Components.Web\n";
        // Explicit namespace keeps the partial class valid regardless of folders or _Imports.razor namespace overrides.
        var markup = header + $"@namespace {ns}\n\n<section class=\"{name.ToLowerInvariant()}-page\">\n    <h1>{name}</h1>\n    <p>Start editing your page.</p>\n</section>\n";
        var changes = new List<WorkspaceFileChange> { new(null, path, markup), new(null, path + ".cs", $"namespace {ns};\n\npublic partial class {name}\n{{\n    // Add your application logic here. Visual edits preserve this file.\n}}\n") };
        if (scopedCss) changes.Add(new(null, path + ".css", $".{name.ToLowerInvariant()}-page {{ padding: 1rem; }}\n"));
        return changes;
    }
    public static IEnumerable<WorkspaceNode> Flatten(IEnumerable<WorkspaceNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));
    public static string RenamePartial(string code, string oldName, string newName)
    {
        var tree = CSharpSyntaxTree.ParseText(code); var root = tree.GetRoot();
        if (root.ContainsDiagnostics) throw new WorkspaceOperationException("Resolve C# syntax errors before renaming.");
        var declaration = root.DescendantNodes().OfType<ClassDeclarationSyntax>().SingleOrDefault(c => c.Identifier.ValueText == oldName && c.Modifiers.Any(SyntaxKind.PartialKeyword)) ?? throw new WorkspaceOperationException("Cannot safely identify the partial class for this component.");
        var tokens = new[] { declaration.Identifier }.Concat(declaration.Members.OfType<ConstructorDeclarationSyntax>().Select(c => c.Identifier));
        return root.ReplaceTokens(tokens, (old, _) => SyntaxFactory.Identifier(old.LeadingTrivia, newName, old.TrailingTrivia)).ToFullString();
    }
}
