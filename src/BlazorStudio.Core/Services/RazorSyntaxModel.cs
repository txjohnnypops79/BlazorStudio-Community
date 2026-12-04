namespace BlazorStudio.Core.Services;

// A small JSON contract keeps the SDK compiler's Roslyn version out of the IDE process.
public sealed record RazorParseRequest(string Text, string Path);
public sealed record RazorParseResult(RazorSyntaxNode? Root, string[] Errors);
public sealed class RazorSyntaxNode
{
    public string Kind { get; set; } = "";
    public int Start { get; set; }
    public int Length { get; set; }
    public int End => Start + Length;
    public string? Name { get; set; }
    public int ValueStart { get; set; }
    public int ValueLength { get; set; }
    public List<RazorSyntaxNode> Children { get; set; } = [];
    public IEnumerable<RazorSyntaxNode> Descendants() => Children.SelectMany(c => new[] { c }.Concat(c.Descendants()));
}
