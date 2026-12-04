namespace BlazorStudio.Core.Services;

/// <summary>Optional development-only name checks. Data-only hosts never inspect C#.</summary>
public interface IDesignerCodeInspector
{
    IEnumerable<string> MemberNames(PageDocument document);
    bool IsIdentifier(string name);
}
internal sealed class DataOnlyDesignerCodeInspector : IDesignerCodeInspector
{
    public static readonly DataOnlyDesignerCodeInspector Instance = new();
    public IEnumerable<string> MemberNames(PageDocument document) => [];
    public bool IsIdentifier(string name) => !string.IsNullOrEmpty(name) && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
