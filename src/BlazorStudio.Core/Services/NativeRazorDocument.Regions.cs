using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

public sealed partial class NativeRazorDocument
{
    public sealed record DesignBranch(string Label, int Scope, List<RazorSyntaxNode> Body);
    public sealed class DesignRegion(List<DesignBranch> branches, bool loop)
    {
        public IReadOnlyList<DesignBranch> Branches => branches;
        public bool Loop => loop;
        public int Selected { get; internal set; }
    }

    readonly Dictionary<int, DesignRegion> regions = [];
    public IEnumerable<DesignRegion> DesignRegions => regions.Values;
    public void ChooseBranch(DesignRegion region, int choice)
    {
        if (!regions.ContainsValue(region) || choice < -1 || choice >= region.Branches.Count)
            throw new WorkspaceOperationException("This branch changed. Select it again.");
        region.Selected = choice;
    }

    // The Razor compiler separates the C# headers from their markup. Parse just those
    // headers as C# to recognize ordinary control flow. Never run the expressions.
    DesignRegion? ReadRegion(RazorSyntaxNode block)
    {
        var branches = new List<DesignBranch>();
        bool loop = false, closed = false;
        foreach (var child in block.Children)
        {
            if (child.Kind == "CSharpTransitionSyntax") continue;
            if (child.Kind is "MarkupBlockSyntax" or "CSharpCodeBlockSyntax")
            {
                if (branches.Count == 0 || closed) return null;
                branches[^1].Body.Add(child);
                continue;
            }
            if (child.Kind != "CSharpStatementLiteralSyntax") return null;
            var header = Slice(child).Trim();
            if (header.Length == 0) continue;
            if (header == "}") { closed = true; continue; }
            if (closed || !header.EndsWith('{')) return null;
            var label = header[..^1].Trim();
            if (branches.Count > 0)
            {
                if (loop || !label.StartsWith('}')) return null;
                label = label[1..].TrimStart();
                if (label == "else") { branches.Add(new(label, child.Start, [])); continue; }
                if (!label.StartsWith("else", StringComparison.Ordinal)) return null;
                header = label[4..].TrimStart() + "{}";
            }
            else header += "}";
            var statement = SyntaxFactory.ParseStatement(header);
            if (statement.ContainsDiagnostics || statement is not (IfStatementSyntax or ForEachStatementSyntax)) return null;
            loop = statement is ForEachStatementSyntax;
            branches.Add(new(label, child.Start, []));
        }
        if (!closed || branches.Count == 0) return null;
        // Start with the most substantial layout (often the content after a loading/denied guard).
        var selected = Enumerable.Range(0, branches.Count).MaxBy(i => branches[i].Body.Sum(n => n.Length));
        if (!loop && branches.Count == 1)
        {
            // Transient alerts and conditional open drawers can be inspected on demand.
            var first = branches[0].Body.SelectMany(n => n.Descendants()).FirstOrDefault(n => n.Kind == "MarkupStartTagSyntax");
            if (first?.Children.Any(a => a.Name == "role" && Text.Substring(a.ValueStart, a.ValueLength) == "alert") == true ||
                branches[0].Body.SelectMany(n => n.Descendants()).Any(n => n.Kind == "MarkupAttributeBlockSyntax" && n.Name == "IsOpen"))
                selected = -1;
        }
        return new(branches, loop) { Selected = selected };
    }
}
