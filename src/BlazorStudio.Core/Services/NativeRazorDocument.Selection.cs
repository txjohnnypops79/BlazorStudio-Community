using System.Globalization;
using Microsoft.CodeAnalysis.Text;

namespace BlazorStudio.Core.Services;

public sealed partial class NativeRazorDocument
{
    NativeRazorElement[] SelectionRoots(IEnumerable<string> ids)
    {
        var selected = ids.Distinct().Take(201).Select(Find).Select(WithWrapper).Distinct().OrderBy(e => e.Syntax.Start).ToArray();
        if (selected.Length > 200) throw new WorkspaceOperationException("Select at most 200 elements at a time.");
        // A selected parent already owns its children. Never delete the same span twice.
        return selected.Where(e => !selected.Any(parent => parent != e && parent.Syntax.Start <= e.Syntax.Start && parent.Syntax.End >= e.Syntax.End)).ToArray();
    }

    /// <summary>
    /// Deletes the selected controls as one undoable edit. Controls that hold Razor code
    /// (a block, a binding, a handler or an unknown component) are refused unless
    /// <paramref name="includeCode"/> is true, after the user has confirmed <see cref="CodeInside"/>.
    /// </summary>
    public Task DeleteManyAsync(IEnumerable<string> ids, bool includeCode = false)
    {
        var roots = SelectionRoots(ids);
        if (!includeCode && roots.Any(e => e.HasOpaqueContent))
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
        if (roots.Any(e => e.Scope != (before?.Scope ?? parent?.Scope ?? -1)))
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

    /// <summary>
    /// Describes the Razor code that deleting these controls would also remove, as short
    /// source snippets such as <c>@if (isLoading) { … }</c> or <c>disabled="@isLoading"</c>.
    /// Empty when the controls hold only static markup.
    /// </summary>
    public IReadOnlyList<string> CodeInside(IEnumerable<string> ids)
    {
        var found = new List<string>();
        foreach (var root in SelectionRoots(ids).Where(e => e.HasOpaqueContent))
        {
            var count = found.Count;
            Walk(root.Syntax, true);
            // Protected for a reason the walk does not name, such as a Razor comment in the tag.
            if (found.Count == count) found.Add("Razor code in <" + root.Tag + ">");
        }
        return found.Distinct(StringComparer.Ordinal).ToArray();

        void Walk(RazorSyntaxNode node, bool root = false)
        {
            switch (node.Kind)
            {
                case "MarkupAttributeBlockSyntax" or "MarkupMinimizedAttributeBlockSyntax":
                    if (node.Name?.StartsWith('@') == true || node.Descendants().Any(c => c.Kind.StartsWith("CSharp", StringComparison.Ordinal)))
                        found.Add(Snippet(node));
                    return;
                case "CSharpCodeBlockSyntax":
                    found.Add(Snippet(node));
                    return;
                case "MarkupElementSyntax" when !root:
                    var name = node.Children.FirstOrDefault(c => c.Kind == "MarkupStartTagSyntax")?.Name ?? "";
                    if (!KnownTag(name)) { found.Add("<" + name + "> component"); return; }
                    break;
            }
            foreach (var child in node.Children) Walk(child);
        }
        string Snippet(RazorSyntaxNode node)
        {
            var lines = Slice(node).Trim().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var first = lines.Length == 0 ? "" : lines[0].TrimEnd('{').TrimEnd();
            if (first.Length > 60) first = first[..57] + "…";
            return lines.Length > 1 ? first + " { … }" : first;
        }
    }

    /// <summary>
    /// Builds the two edits that move an element before a sibling or to the end of a container.
    /// When the element and its destination each sit on their own lines, whole lines move:
    /// the old lines leave no blank gap and the markup takes the indentation of its new place.
    /// </summary>
    (TextChange Deletion, TextChange Insertion, int Length) MoveChanges(NativeRazorElement element, NativeRazorElement? parent, NativeRazorElement? before)
    {
        var fragment = Slice(element.Syntax);
        var anchor = before?.Syntax.Start ?? parent?.EndTag?.Start;
        if (OwnLines(element.Syntax.Start, element.Syntax.End) is not { } source || anchor is not { } at || LineStart(at) is not { } target)
            return (new TextChange(new TextSpan(element.Syntax.Start, element.Syntax.Length), ""), InsertFragment(parent, before, fragment, false), fragment.Length);
        var oldIndent = Text[source.Start..element.Syntax.Start];
        var newIndent = Text[target..at];
        // At the end of a container, indent one level deeper than its closing tag.
        if (before is null) newIndent += newIndent.Contains('\t') || oldIndent.StartsWith('\t') ? "\t" : "    ";
        if (newIndent != oldIndent)
        {
            var lines = fragment.Split('\n');
            for (var i = 1; i < lines.Length; i++)
                if (lines[i].StartsWith(oldIndent, StringComparison.Ordinal)) lines[i] = newIndent + lines[i][oldIndent.Length..];
            fragment = string.Join('\n', lines);
        }
        var text = newIndent + fragment + NewLine;
        return (new TextChange(TextSpan.FromBounds(source.Start, source.End), ""), new TextChange(new TextSpan(target, 0), text), text.Length);
    }

    /// <summary>The whole lines that hold only this span and whitespace, including the line break, or null.</summary>
    (int Start, int End)? OwnLines(int start, int end)
    {
        if (LineStart(start) is not { } first) return null;
        while (end < Text.Length && Text[end] is ' ' or '\t') end++;
        if (end < Text.Length && Text[end] == '\r') end++;
        if (end < Text.Length && Text[end] == '\n') end++;
        else if (end < Text.Length) return null;
        return (first, end);
    }

    /// <summary>The start of the line when only spaces or tabs come before this position on it, or null.</summary>
    int? LineStart(int position)
    {
        while (position > 0 && Text[position - 1] is ' ' or '\t') position--;
        return position == 0 || Text[position - 1] == '\n' ? position : null;
    }

    NativeRazorElement? FindInserted(string tag, TextChange insertion, int fragmentLength, int shift = 0)
    {
        var start = insertion.Span.Start - shift + InsertedElementOffset(insertion.NewText ?? "");
        var id = start.ToString(CultureInfo.InvariantCulture);
        if (Elements.FirstOrDefault(e => e.Id == id) is { } exact) return exact;
        var end = start + fragmentLength + NewLine.Length;
        return Elements.Where(e => e.Tag == tag && e.Syntax.Start >= start && e.Syntax.Start < end).OrderBy(e => e.Syntax.Start).FirstOrDefault();
    }

    int InsertedElementOffset(string inserted)
    {
        var index = inserted.StartsWith('>') ? 1 : 0;
        if (inserted.AsSpan(index).StartsWith(NewLine)) index += NewLine.Length;
        return index;
    }
}
