namespace BlazorStudio.Core.Services;

public sealed record NativeOutlineEntry(string Id, string? ParentId, int Depth, string Label, bool Protected, bool HasChildren);

/// <summary>Describes source elements without running the application's components or services.</summary>
public static class NativeRazorOutline
{
    public static IReadOnlyList<NativeOutlineEntry> Build(NativeRazorDocument document)
    {
        var rows = new List<NativeOutlineEntry>(document.Elements.Count);
        var depths = new Dictionary<string, int>(StringComparer.Ordinal);
        // Elements are in document order, so a parent's depth is always known before its children.
        foreach (var element in document.Elements)
        {
            var parentId = document.ParentElement(element.Id)?.Id;
            var depth = parentId is null ? 0 : depths[parentId] + 1;
            depths[element.Id] = depth;
            var name = document.Attribute(element, "id");
            var text = document.InnerText(element).Trim();
            var label = element.Tag + (name.Length > 0 ? " #" + name : text.Length > 0 ? " · " + text : "");
            rows.Add(new(element.Id, parentId, depth, label.Length > 80 ? label[..77] + "…" : label, element.HasOpaqueContent, document.ChildrenOf(element.Id).Count > 0));
        }
        return rows;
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
