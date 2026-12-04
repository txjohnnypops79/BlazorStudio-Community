using Microsoft.CodeAnalysis.Text;

namespace BlazorStudio.Core.Services;

public sealed partial class NativeRazorDocument
{
    NativeRazorElement[] SelectionRoots(IEnumerable<string> ids)
    {
        var selected = ids.Distinct().Take(201).Select(Find).OrderBy(e => e.Syntax.Start).ToArray();
        if (selected.Length > 200) throw new WorkspaceOperationException("Select at most 200 elements at a time.");
        // A selected parent already owns its children. Never delete the same span twice.
        return selected.Where(e => !selected.Any(parent => parent != e && parent.Syntax.Start <= e.Syntax.Start && parent.Syntax.End >= e.Syntax.End)).ToArray();
    }

    public Task DeleteManyAsync(IEnumerable<string> ids)
    {
        var roots = SelectionRoots(ids);
        if (roots.Any(e => e.HasOpaqueContent))
            throw new WorkspaceOperationException("Selection contains protected Razor code or bindings. Nothing was deleted. Select its supported children, or edit the protected region in Code.");
        return roots.Length == 0 ? Task.CompletedTask : ChangeAsync(roots.Select(e => new TextChange(new TextSpan(e.Syntax.Start, e.Syntax.Length), "")).ToArray());
    }

    public Task MoveManyAsync(IEnumerable<string> ids, string? parentId, string? beforeId)
    {
        var roots = SelectionRoots(ids);
        if (roots.Length == 0) return Task.CompletedTask;
        var parent = parentId is null ? null : Find(parentId);
        var before = beforeId is null ? null : Find(beforeId);
        if (parent is not null && !parent.CanNest) throw new WorkspaceOperationException("Drop into a supported container.");
        if (roots.Any(e => e.HasOpaqueContent || e.Scope != (before?.Scope ?? parent?.Scope ?? -1)))
            throw new WorkspaceOperationException("A group move cannot cross protected components, templates, loops or branches. Nothing was moved.");
        if (before is not null && ParentOf(before)?.Id != parentId) throw new WorkspaceOperationException("Choose a sibling inside the target container.");
        foreach (var root in roots) ValidateNesting(parent?.Component is null ? parent?.Tag : null, root.Tag);
        var insertion = InsertFragment(parent, before, string.Join(NewLine, roots.Select(e => Slice(e.Syntax))));
        if (roots.Any(e => insertion.Span.Start >= e.Syntax.Start && insertion.Span.Start <= e.Syntax.End))
            throw new WorkspaceOperationException("Drop outside the selected controls.");
        return ChangeAsync(roots.Select(e => new TextChange(new TextSpan(e.Syntax.Start, e.Syntax.Length), "")).Append(insertion).ToArray());
    }

    internal async Task<string[]> SetStylesAsync(IReadOnlyDictionary<string, string> styles)
    {
        if (styles.Count is 0 or > 200) throw new WorkspaceOperationException("Choose between 1 and 200 controls.");
        var elements = styles.Keys.Select(Find).ToArray();
        if (elements.Length > 1 && elements.Any(e => e.Scope != elements[0].Scope || ParentOf(e)?.Id != ParentOf(elements[0])?.Id))
            throw new WorkspaceOperationException("Arrange sibling controls within the same Razor region.");
        var changes = styles.Select(pair => AttributeChange(pair.Key, "style", pair.Value)).ToArray();
        // IDs are source offsets. Preserve the selection by adjusting each ID
        // for edits earlier in the file, after validating the entire batch.
        var nextIds = elements.Select(e => (e.Syntax.Start + changes.Where(c => c.Span.End <= e.Syntax.Start).Sum(c => (c.NewText?.Length ?? 0) - c.Span.Length))
            .ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        await ChangeAsync(changes);
        return nextIds;
    }
}
