using System.Text.Json;
using BlazorStudio.Core.Runtime;

namespace BlazorStudio.Core.Services;

public sealed record ControlDeletionPlan(string DocumentId, string RootId, IReadOnlyList<string> ControlIds);

/// <summary>Edits the layout and keeps undo/redo history for one document. These commands never rewrite user C#, CSS or JavaScript.</summary>
public class VisualDocumentCommands(PageDocument project, IDesignerCodeInspector? inspector = null)
{
    private IDesignerCodeInspector CodeInspector => inspector ?? DataOnlyDesignerCodeInspector.Instance;
    private sealed record Edit(string Description, Action Undo, Action Redo, object? MergeKey = null, string? Before = null, string? After = null);
    private readonly Stack<Edit> undo = new();
    private readonly Stack<Edit> redo = new();
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public string UndoDescription => undo.TryPeek(out var edit) ? edit.Description : "";
    public string RedoDescription => redo.TryPeek(out var edit) ? edit.Description : "";

    public void Add(FsControl component, string? beforeId = null)
    {
        var candidate = project.Clone();
        candidate.Controls.Add(component);
        candidate.AddDefaultChildren(component);
        ControlRegistry.Validate(candidate);
        var added = candidate.Controls.Where(c => c.Id == component.Id || c.ParentId == component.Id).ToList();
        var anchor = beforeId is null ? null : Find(beforeId);
        if (anchor is not null && anchor.ParentId != component.ParentId)
            throw new InvalidOperationException("Choose a component in the target container.");
        var index = anchor is null ? project.Controls.Count : project.Controls.IndexOf(anchor);
        InsertGroup(added, index, "Add " + component.Name);
    }

    public string Duplicate(string id)
    {
        var plan = PreviewDelete(id);
        var source = project.Controls.Where(c => plan.ControlIds.Contains(c.Id)).ToList();
        var newIds = source.ToDictionary(c => c.Id, _ => Guid.NewGuid().ToString("N"));
        var usedNames = project.Controls.Select(c => c.Name).Concat(CodeInspector.MemberNames(project)).Append(project.Name).ToHashSet(StringComparer.Ordinal);
        var copies = new List<FsControl>();
        foreach (var control in source)
        {
            var copy = JsonSerializer.Deserialize<FsControl>(JsonSerializer.Serialize(control))!;
            copy.Id = newIds[control.Id];
            if (copy.ParentId is { } parent && newIds.TryGetValue(parent, out var replacement)) copy.ParentId = replacement;
            var suffix = 1;
            do { copy.Name = control.Name + "Copy" + suffix++; }
            while (usedNames.Contains(copy.Name));
            usedNames.Add(copy.Name);
            copy.X += 16; copy.Y += 16;
            copies.Add(copy);
        }
        // A copied control gets a new identity, but can still call the original shared event handler.
        InsertGroup(copies, project.Controls.Count, "Duplicate " + Find(id).Name);
        return newIds[id];
    }

    private void InsertGroup(List<FsControl> added, int index, string description)
    {
        var rootId = added.Single(c => !added.Any(parent => parent.Id == c.ParentId)).Id;
        var snapshots = added.Select(c => JsonSerializer.Serialize(c)).ToArray();
        var ids = added.Select(c => c.Id).ToHashSet();
        void Restore()
        {
            var controls = snapshots.Select(s => JsonSerializer.Deserialize<FsControl>(s)!).ToList();
            ValidateCandidate(project.Controls.Concat(controls).ToList());
            project.Controls.InsertRange(Math.Min(index, project.Controls.Count), controls);
        }
        void Remove()
        {
            // Refuse to erase later edits when undoing an old addition.
            var current = PreviewDelete(rootId);
            if (!ids.SetEquals(current.ControlIds) || snapshots.Any(s =>
                JsonSerializer.Serialize(Find(JsonSerializer.Deserialize<FsControl>(s)!.Id)) != s))
                throw new InvalidOperationException("The added components changed. Delete them explicitly after reviewing the changes.");
            project.Controls.RemoveAll(c => ids.Contains(c.Id));
        }
        Restore();
        Record(new(description, Remove, Restore));
    }

    public ControlDeletionPlan PreviewDelete(string id)
    {
        ControlRegistry.Validate(project);
        Find(id);
        var ids = new HashSet<string> { id };
        bool changed;
        do
        {
            changed = false;
            foreach (var c in project.Controls)
                if (c.ParentId is not null && ids.Contains(c.ParentId)) changed |= ids.Add(c.Id);
        } while (changed);
        return new(project.DocumentId, id, project.Controls.Where(c => ids.Contains(c.Id)).Select(c => c.Id).ToArray());
    }

    public void Delete(ControlDeletionPlan plan)
    {
        var current = PreviewDelete(plan.RootId);
        if (plan.DocumentId != current.DocumentId || !plan.ControlIds.SequenceEqual(current.ControlIds))
            throw new InvalidOperationException("The container contents changed. Review the deletion again.");
        var removed = project.Controls.Select((c, i) => (Control: c, Index: i))
            .Where(x => plan.ControlIds.Contains(x.Control.Id)).ToList();
        var snapshots = removed.ToDictionary(x => x.Control.Id, x => JsonSerializer.Serialize(x.Control));
        void Restore()
        {
            var candidates = removed.Select(x => (Control: JsonSerializer.Deserialize<FsControl>(snapshots[x.Control.Id])!, x.Index)).ToList();
            ValidateCandidate(project.Controls.Concat(candidates.Select(x => x.Control)).ToList());
            foreach (var x in candidates) project.Controls.Insert(Math.Min(x.Index, project.Controls.Count), x.Control);
        }
        void Remove()
        {
            var next = PreviewDelete(plan.RootId);
            if (!plan.ControlIds.SequenceEqual(next.ControlIds) || next.ControlIds.Any(id => JsonSerializer.Serialize(Find(id)) != snapshots[id]))
                throw new InvalidOperationException("Controls changed after restoration. Review the changes before deleting them again.");
            // Remove only layout entries. C# methods may be shared by other controls, so leave the user's code alone.
        project.Controls.RemoveAll(c => plan.ControlIds.Contains(c.Id));
        }
        Remove();
        Record(new($"Delete {removed.Count} control(s)", Restore, Remove));
    }

    public void Rename(string id, string name)
    {
        name = name.Trim();
        var control = Find(id);
        var original = control.Name;
        if (original == name) return;
        void Set(string expected, string replacement)
        {
            var target = Find(id);
            if (target.Name != expected) throw new InvalidOperationException("The control name changed. History was not applied.");
            if (!CodeInspector.IsIdentifier(replacement) || replacement == project.Name ||
                project.Controls.Any(c => c.Id != id && c.Name == replacement) || CodeInspector.MemberNames(project).Contains(replacement))
                throw new InvalidOperationException($"'{replacement}' is invalid or already used by a control or C# member.");
            target.Name = replacement;
        }
        Set(original, name);
        Record(new($"Rename {original} to {name}", () => Set(name, original), () => Set(original, name)));
    }

    public void SetParent(string id, string? parentId)
    {
        var original = Find(id).ParentId;
        if (original == parentId) return;
        void Set(string? expected, string? value)
        {
            var target = Find(id);
            if (target.ParentId != expected) throw new InvalidOperationException("The parent changed. History was not applied.");
            var candidate = project.Clone();
            candidate.Controls.Single(c => c.Id == id).ParentId = value;
            ControlRegistry.Validate(candidate);
            target.ParentId = value;
        }
        Set(original, parentId);
        Record(new("Change parent", () => Set(parentId, original), () => Set(original, parentId)));
    }

    public void Move(string id, string? parentId, string? beforeId)
    {
        var target = Find(id);
        var oldParent = target.ParentId;
        var oldIndex = project.Controls.IndexOf(target);
        var candidate = project.Clone();
        candidate.Controls.Single(c => c.Id == id).ParentId = parentId;
        ControlRegistry.Validate(candidate);
        if (beforeId == id) return;
        var anchor = beforeId is null ? null : Find(beforeId);
        if (anchor is not null && anchor.ParentId != parentId) throw new InvalidOperationException("Choose a sibling insertion point.");
        project.Controls.Remove(target);
        target.ParentId = parentId;
        var newIndex = anchor is null ? project.Controls.Count : project.Controls.IndexOf(anchor);
        project.Controls.Insert(newIndex, target);
        void Set(string? expectedParent, string? nextParent, int index)
        {
            var current = Find(id);
            if (current.ParentId != expectedParent) throw new InvalidOperationException("The component parent changed. History was not applied.");
            var prospective = project.Clone();
            prospective.Controls.Single(c => c.Id == id).ParentId = nextParent;
            ControlRegistry.Validate(prospective);
            current.ParentId = nextParent;
            project.Controls.Remove(current);
            project.Controls.Insert(Math.Min(index, project.Controls.Count), current);
        }
        Record(new("Move component", () => Set(parentId, oldParent, oldIndex), () => Set(oldParent, parentId, newIndex)));
    }

    public string Undo()
    {
        if (!undo.TryPeek(out var edit)) return "Nothing to undo";
        edit.Undo(); undo.Pop(); redo.Push(edit);
        return "Undid " + edit.Description;
    }

    /// <summary>Property history belongs to the visual model, never to the user's C#.</summary>
    public void UpdateControl(FsControl proposed)
    {
        var current = Find(proposed.Id);
        if (current.Name != proposed.Name || current.Kind != proposed.Kind || current.ParentId != proposed.ParentId)
            throw new InvalidOperationException("Use Rename or Move to change control identity or ownership.");
        var before = JsonSerializer.Serialize(current);
        var after = JsonSerializer.Serialize(proposed);
        if (before == after) return;
        void Set(string expected, string replacement)
        {
            var target = Find(proposed.Id);
            if (JsonSerializer.Serialize(target) != expected)
                throw new InvalidOperationException("The control changed outside this edit. History was not applied.");
            var updated = JsonSerializer.Deserialize<FsControl>(replacement)!;
            var controls = project.Controls.Select(c => c.Id == updated.Id ? updated : c).ToList();
            ValidateCandidate(controls);
            project.Controls[project.Controls.IndexOf(target)] = updated;
        }
        Set(before, after);
        Record(new("Edit " + current.Name, () => Set(after, before), () => Set(before, after)));
    }

    /// <summary>
    /// Replaces the controls, route and namespace in one step, as when the page markup is edited as Razor.
    /// Calls that pass the same <paramref name="mergeKey"/> extend the previous step, so a whole typing session undoes at once.
    /// </summary>
    public void ReplaceLayout(PageDocument proposed, string description, object? mergeKey = null)
    {
        var before = LayoutJson(project);
        var after = LayoutJson(proposed);
        if (before == after) return;
        var candidate = project.Clone();
        ApplyLayout(candidate, after);
        ControlRegistry.Validate(candidate);
        if (candidate.Namespace.Split('.').Any(part => !CodeInspector.IsIdentifier(part)))
            throw new InvalidOperationException("Enter a valid C# namespace.");
        void Set(string expected, string replacement)
        {
            if (LayoutJson(project) != expected)
                throw new InvalidOperationException("The page changed outside this edit. History was not applied.");
            ApplyLayout(project, replacement);
        }
        var original = before;
        if (mergeKey is not null && undo.TryPeek(out var top) && ReferenceEquals(top.MergeKey, mergeKey) && top.After == before && top.Before is not null)
        {
            undo.Pop();
            original = top.Before;
        }
        Set(before, after);
        if (original == after) return;
        Record(new(description, () => Set(after, original), () => Set(original, after), mergeKey, original, after));
    }

    private sealed record Layout(string Namespace, string Route, List<FsControl> Controls);
    private static string LayoutJson(PageDocument p) => JsonSerializer.Serialize(new Layout(p.Namespace, p.Route, p.Controls));
    private static void ApplyLayout(PageDocument p, string json)
    {
        var layout = JsonSerializer.Deserialize<Layout>(json)!;
        p.Namespace = layout.Namespace;
        p.Route = layout.Route;
        p.Controls.Clear();
        p.Controls.AddRange(layout.Controls);
    }

    public void UpdatePageSettings(PageDocument proposed)
    {
        var before = PageSettings.From(project);
        var after = PageSettings.From(proposed);
        if (before == after) return;
        void Set(PageSettings expected, PageSettings replacement)
        {
            if (PageSettings.From(project) != expected)
                throw new InvalidOperationException("The page settings changed. History was not applied.");
            var candidate = project.Clone();
            replacement.Apply(candidate);
            ControlRegistry.Validate(candidate);
            if (candidate.Namespace.Split('.').Any(part => !CodeInspector.IsIdentifier(part)))
                throw new InvalidOperationException("Enter a valid C# namespace.");
            replacement.Apply(project);
        }
        Set(before, after);
        Record(new("Edit page settings", () => Set(after, before), () => Set(before, after)));
    }

    private sealed record PageSettings(string Namespace, string Title, PageLayout Layout, string Route,
        int Width, int Height, string Style)
    {
        public static PageSettings From(PageDocument p) => new(p.Namespace, p.Title, p.Layout, p.Route, p.Width, p.Height, p.Style);
        public void Apply(PageDocument p)
        {
            p.Namespace = Namespace; p.Title = Title; p.Layout = Layout; p.Route = Route;
            p.Width = Width; p.Height = Height; p.Style = Style;
        }
    }

    public string Redo()
    {
        if (!redo.TryPeek(out var edit)) return "Nothing to redo";
        edit.Redo(); redo.Pop(); undo.Push(edit);
        return "Redid " + edit.Description;
    }

    private FsControl Find(string id) => project.Controls.SingleOrDefault(c => c.Id == id)
        ?? throw new InvalidOperationException("The control no longer exists. Inspect the designer before continuing.");

    private void Record(Edit edit) { undo.Push(edit); redo.Clear(); }

    private void ValidateCandidate(List<FsControl> controls) => ControlRegistry.Validate(new PageDocument
    {
        DocumentId = project.DocumentId, Controls = controls
    });
}
