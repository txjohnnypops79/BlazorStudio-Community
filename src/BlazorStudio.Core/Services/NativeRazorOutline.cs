namespace BlazorStudio.Core.Services;

public sealed record NativeOutlineEntry(string Id, string? ParentId, int Depth, string Label, bool Protected, bool HasChildren);

/// <summary>Describes source elements without running the application's components or services.</summary>
public static class NativeRazorOutline
{
    public static IReadOnlyList<NativeOutlineEntry> Build(NativeRazorDocument document)
    {
        var rows = new List<NativeOutlineEntry>();
        var parents = new Stack<NativeRazorElement>();
        foreach (var element in document.Elements.OrderBy(e => e.Syntax.Start))
        {
            while (parents.TryPeek(out var parent) && element.Syntax.Start >= parent.Syntax.End) parents.Pop();
            var name = document.Attribute(element, "id");
            var text = document.InnerText(element).Trim();
            var label = element.Tag + (name.Length > 0 ? " #" + name : text.Length > 0 ? " · " + text : "");
            rows.Add(new(element.Id, parents.TryPeek(out var container) ? container.Id : null, parents.Count,
                label.Length > 80 ? label[..77] + "…" : label, element.HasOpaqueContent, false));
            if (element.EndTag is not null) parents.Push(element);
        }
        var containers = rows.Where(r => r.ParentId is not null).Select(r => r.ParentId!).ToHashSet();
        return rows.Select(r => r with { HasChildren = containers.Contains(r.Id) }).ToArray();
    }

    public static IReadOnlyList<NativeOutlineEntry> Visible(IReadOnlyList<NativeOutlineEntry> rows, string search, ISet<string> collapsed)
    {
        var byId = rows.ToDictionary(r => r.Id);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var matches = new HashSet<string>();
            foreach (var row in rows.Where(r => r.Label.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)))
                for (NativeOutlineEntry? current = row; current is not null; current = current.ParentId is { } id ? byId[id] : null) matches.Add(current.Id);
            return rows.Where(r => matches.Contains(r.Id)).ToArray();
        }
        // A collapsed branch hides all descendants, not just its direct children.
        var visible = new List<NativeOutlineEntry>();
        int? hiddenBelow = null;
        foreach (var row in rows)
        {
            if (hiddenBelow is { } depth && row.Depth > depth) continue;
            hiddenBelow = collapsed.Contains(row.Id) ? row.Depth : null;
            visible.Add(row);
        }
        return visible;
    }
}
