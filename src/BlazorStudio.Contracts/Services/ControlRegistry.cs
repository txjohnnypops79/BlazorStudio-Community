using BlazorStudio.Core.Runtime;

namespace BlazorStudio.Core.Services;

/// <summary>Shared structural validation; it never reads or executes application code.</summary>
public sealed record ControlReference(string Id, string Name, ControlKind Kind, string? ParentId,
    string DocumentId, string StructuralPath, string OnClick, string OnChange, ControlBinding Binding,
    ControlVisualProperties Visual);

public sealed record ControlVisualProperties(int X, int Y, int Width, int Height, string Text,
    string CssClass, string Style, bool Visible, bool Enabled);

public static class ControlRegistry
{
    public static IReadOnlyList<ControlReference> Inspect(PageDocument project)
    {
        Validate(project);
        return project.Controls.Select(c => new ControlReference(c.Id, c.Name, c.Kind, c.ParentId,
            project.DocumentId, $"Controls/{c.Id}", c.OnClick, c.OnChange,
            new() { Source = c.Binding.Source, Mode = c.Binding.Mode, CollectionSource = c.Binding.CollectionSource },
            new(c.X, c.Y, c.Width, c.Height, c.Text, c.CssClass, c.Style, c.Visible, c.Enabled))).ToList();
    }

    public static void Validate(PageDocument project)
    {
        if (string.IsNullOrWhiteSpace(project.DocumentId) || project.Controls is null)
            throw new InvalidDataException("The designer document is invalid. Inspect the project JSON.");
        if (project.Layout == PageLayout.Responsive && !string.IsNullOrWhiteSpace(project.Route) &&
            (!project.Route.StartsWith('/') || project.Route.Any(char.IsControl)))
            throw new InvalidDataException("A webpage route must start with / and cannot contain control characters.");
        var ids = new Dictionary<string, FsControl>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var control in project.Controls)
        {
            if (control is null || string.IsNullOrWhiteSpace(control.Id) || !ids.TryAdd(control.Id, control))
                throw new InvalidDataException("Controls must have unique, nonempty IDs. Inspect the project JSON before editing.");
            if (string.IsNullOrWhiteSpace(control.Name) || !names.Add(control.Name) || control.Binding is null ||
                control.Binding.Source is null || control.Binding.CollectionSource is null || control.Items is null || control.Columns is null ||
                control.Slides is null || control.Slides.Any(s => s is null) || !Enum.IsDefined(control.Kind) || !Enum.IsDefined(control.Direction))
                throw new InvalidDataException("Control names must be unique and binding metadata must be valid.");
            if (control.Kind is ControlKind.NumberInput or ControlKind.RangeInput && (control.Step <= 0 || control.Maximum < control.Minimum))
                throw new InvalidDataException($"{control.Name}: step must be positive and maximum must not be below minimum.");
        }
        foreach (var control in project.Controls)
        {
            if (control.ParentId is { } directParent && ids.TryGetValue(directParent, out var directOwner))
            {
                if (directOwner.Kind == ControlKind.Tabs && control.Kind != ControlKind.TabPage)
                    throw new InvalidDataException("Drop components inside a tab page, rather than onto the tab strip.");
                if (directOwner.Kind == ControlKind.Accordion && control.Kind != ControlKind.AccordionItem)
                    throw new InvalidDataException("Drop components inside an accordion section.");
            }
            if (control.Kind == ControlKind.TabPage && (control.ParentId is null || !ids.TryGetValue(control.ParentId, out var tabOwner) || tabOwner.Kind != ControlKind.Tabs))
                throw new InvalidDataException("A tab page must belong to a Tabs component.");
            if (control.Kind == ControlKind.AccordionItem && (control.ParentId is null || !ids.TryGetValue(control.ParentId, out var accordionOwner) || accordionOwner.Kind != ControlKind.Accordion))
                throw new InvalidDataException("An accordion section must belong to an Accordion component.");
            var visited = new HashSet<string> { control.Id };
            var parent = control.ParentId;
            while (parent is not null)
            {
                if (!visited.Add(parent)) throw new InvalidDataException("A control ownership cycle was found.");
                if (!ids.TryGetValue(parent, out var owner) || !owner.IsContainer)
                    throw new InvalidDataException($"{control.Name} has an invalid parent. Choose an existing layout container.");
                if (visited.Count > 64) throw new InvalidDataException("A page cannot nest more than 64 layout levels.");
                parent = owner.ParentId;
            }
        }
    }
}
