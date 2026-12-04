using Microsoft.CodeAnalysis.CSharp;

namespace BlazorStudio.Core.Services;

/// <summary>Keeps the IDE's existing command API while reusing designer commands. Checking C# member names stays in the IDE library.</summary>
public sealed class DesignerCommands(PageDocument project) : VisualDocumentCommands(project, StudioCodeInspector.Instance);

internal sealed class StudioCodeInspector : IDesignerCodeInspector
{
    public static readonly StudioCodeInspector Instance = new();
    public IEnumerable<string> MemberNames(PageDocument document) => HandlerCatalog.MemberNames(document);
    public bool IsIdentifier(string name) => SyntaxFacts.IsValidIdentifier(name);
}
