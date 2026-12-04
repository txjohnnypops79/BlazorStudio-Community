using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

public static class PageClassRefactoring
{
    public static ControlRenamePreview Preview(PageDocument page, string newName)
    {
        if (!SyntaxFacts.IsValidIdentifier(newName)) throw new InvalidOperationException("Choose a valid C# class name.");
        var user = CSharpSyntaxTree.ParseText(page.Code);
        if (user.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
            throw new InvalidOperationException("Fix the page's C# syntax before renaming its class.");
        var declaration = user.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .SingleOrDefault(c => c.Parent is CompilationUnitSyntax && c.Identifier.ValueText == page.Name)
            ?? throw new InvalidOperationException("The page class could not be mapped safely. Inspect its C# before renaming it.");
        if (declaration.Members.Any(m => m is BaseTypeDeclarationSyntax type && type.Identifier.ValueText == newName))
            throw new InvalidOperationException("That name is already used inside the page class.");
        if (user.GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t => t != declaration && t.Identifier.ValueText == newName))
            throw new InvalidOperationException("That name is already used by another C# type.");
        var compilation = CSharpCompilation.Create("PageClassRename",
            [CSharpSyntaxTree.ParseText(PageCompiler.GlobalUsings + "\n" + LegacyPageSupport.Usings(page.Code, true)),
             CSharpSyntaxTree.ParseText(CodeGenerator.Designer(page, false)), user], PageCompiler.References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var semantic = compilation.GetSemanticModel(user);
        var symbol = semantic.GetDeclaredSymbol(declaration);
        var spans = user.GetRoot().DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(node => SymbolEqualityComparer.Default.Equals(semantic.GetSymbolInfo(node).Symbol, symbol))
            .Select(node => node.Identifier.Span).ToList();
        spans.Add(declaration.Identifier.Span);
        spans.AddRange(declaration.Members.OfType<ConstructorDeclarationSyntax>().Select(c => c.Identifier.Span));
        spans.AddRange(declaration.Members.OfType<DestructorDeclarationSyntax>().Select(c => c.Identifier.Span));
        var updated = page.Code;
        // Change only mapped C# tokens. Strings and comments belong to the developer.
        foreach (var span in spans.Distinct().OrderByDescending(s => s.Start))
            updated = updated.Remove(span.Start, span.Length).Insert(span.Start, newName);
        return new(page.Code, updated, page.Name, newName, spans.Distinct().Count());
    }
}
