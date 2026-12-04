using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

public sealed record ControlRenamePreview(string OriginalCode, string UpdatedCode, string OldName, string NewName, int ReferenceCount);

/// <summary>Explicit code refactoring, kept separate from visual rename and designer history.</summary>
public static class ControlRefactoring
{
    public static ControlRenamePreview Preview(PageDocument project, string oldName, string newName)
    {
        var user = CSharpSyntaxTree.ParseText(project.Code);
        var compilation = CSharpCompilation.Create("ControlRefactoring",
            [CSharpSyntaxTree.ParseText(PageCompiler.GlobalUsings),
             CSharpSyntaxTree.ParseText(CodeGenerator.Designer(project, false)), user], PageCompiler.References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var control = compilation.GetTypeByMetadataName(project.Name)?.GetMembers(oldName).OfType<IPropertySymbol>().SingleOrDefault();
        var semantic = compilation.GetSemanticModel(user);
        var references = user.GetRoot().DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(n => control is not null && SymbolEqualityComparer.Default.Equals(semantic.GetSymbolInfo(n).Symbol, control))
            .Select(n => n.Span).OrderByDescending(s => s.Start).ToList();
        var code = project.Code;
        foreach (var span in references) code = code.Remove(span.Start, span.Length).Insert(span.Start, newName);
        return new(project.Code, code, oldName, newName, references.Count);
    }
}
