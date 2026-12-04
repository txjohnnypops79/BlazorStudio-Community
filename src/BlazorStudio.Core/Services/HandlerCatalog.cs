using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

public sealed record HandlerMember(string Name, string Signature);

public static class HandlerCatalog
{
    private static INamedTypeSymbol? PageSymbol(PageDocument project) => CSharpCompilation.Create("HandlerInspection",
        [CSharpSyntaxTree.ParseText(PageCompiler.GlobalUsings), CSharpSyntaxTree.ParseText(project.Code)],
        PageCompiler.References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
        .GetTypeByMetadataName(project.Name);

    public static IReadOnlyList<HandlerMember> Inspect(PageDocument project) =>
        PageSymbol(project)?.GetMembers().OfType<IMethodSymbol>()
            .Where(m => m.MethodKind == MethodKind.Ordinary && !m.IsStatic && m.Arity == 0 && m.Parameters.Length == 0 &&
                ((m.ReturnsVoid && !m.IsAsync) || m.ReturnType.ToDisplayString() == "System.Threading.Tasks.Task"))
            .Select(m => new HandlerMember(m.Name, m.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)))
            .OrderBy(m => m.Name).ToList() ?? [];

    public static bool HasMember(PageDocument project, string name) => PageSymbol(project)?.GetMembers(name).Length > 0;
    public static IReadOnlySet<string> MemberNames(PageDocument project) => PageSymbol(project)?.GetMembers().Select(m => m.Name).ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);

    public static string Ensure(PageDocument project, string name)
    {
        if (!SyntaxFacts.IsValidIdentifier(name)) throw new InvalidOperationException("Enter a valid C# method name.");
        if (Inspect(project).Any(m => m.Name == name)) return project.Code;
        if (HasMember(project, name))
            throw new InvalidOperationException($"'{name}' exists but is not a supported handler. Use an instance void or Task method with no parameters (async void is not supported).");
        if (project.Controls.Any(c => c.Name == name)) throw new InvalidOperationException("This name is already used by a control.");
        var tree = CSharpSyntaxTree.ParseText(project.Code);
        var classes = tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Where(c => c.Identifier.ValueText == project.Name && c.Parent is CompilationUnitSyntax).ToList();
        if (tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error) || classes.Count != 1)
            throw new InvalidOperationException("The page class cannot be mapped safely. Fix its C# syntax or add the handler manually.");
        var position = classes[0].CloseBraceToken.SpanStart;
        return project.Code.Insert(position, $"\n    void {name}()\n    {{\n    }}\n");
    }

    public static List<CompileError> Validate(PageDocument project)
    {
        var names = project.Controls.SelectMany(c => new[] { c.OnClick, c.OnChange }).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
        if (names.Count == 0) return [];
        var handlers = Inspect(project);
        return names.Where(name => !handlers.Any(m => m.Name == name)).Select(name => new CompileError(0, 0, "FSE001",
            $"Handler '{name}' must be an instance void or Task method with no parameters. Choose a compatible method in Events.", false)).ToList();
    }
}
