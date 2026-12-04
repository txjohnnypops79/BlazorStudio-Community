using BlazorStudio.Core.Services;
using BlazorStudio.Core.Runtime;

namespace BlazorStudio.Designer;

public static class DesignerDefinitionValidator
{
    public static bool IsToken(string? value) => value is { Length: > 0 and <= 160 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');
    public static bool SafeUrl(string value) => value.Length <= 2048 && !value.Any(char.IsControl) && !value.Contains('\\') && (value.Length == 0 || value.StartsWith('#') || value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal));
    public static IReadOnlyList<DesignerIssue> Validate(DesignerDefinition definition, IDesignerComponentCatalog catalog, EmbeddedDesignerOptions? options = null)
    {
        var result = new List<DesignerIssue>(); options ??= new();
        try
        {
            if (definition.SchemaVersion != 1 || !IsToken(definition.Id) || definition.Title is null || definition.Title.Length > 300 || definition.Controls is null || definition.Controls.Count > 300 || definition.ToJson().Length > 1024 * 1024) throw new InvalidDataException("Invalid/oversized designer definition.");
            ControlRegistry.Validate(definition.ToPageDocument());
            foreach (var control in definition.Controls)
            {
                if (control.Text is null || control.Value is null || control.Style is null || control.CssClass is null || control.Text.Length > 16000 || control.Value.Length > 16000 || control.Items.Count > 200 || control.Slides.Count > 50) throw new InvalidDataException("Control text or collections are invalid/oversized.");
                if (control.Binding.Source.Length > 0 || control.Binding.CollectionSource.Length > 0) throw new InvalidDataException("Embedded definitions do not accept code/member-path bindings. Supply data through approved host components.");
                if (!SafeUrl(control.Href) || !SafeUrl(control.Src) || control.Slides.Any(s => !SafeUrl(s.ImageUrl))) throw new InvalidDataException("Only same-origin root-relative or fragment URLs are accepted.");
                if (control.Kind == ControlKind.Breadcrumbs && control.Items.Any(item => item.Split('|', 2) is { Length: 2 } parts && !SafeUrl(parts[1]))) throw new InvalidDataException("Breadcrumb links must use same-origin root-relative or fragment URLs.");
                if (control.CssClass.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(c => !options.AllowedCssClasses.Contains(c, StringComparer.Ordinal))) throw new InvalidDataException("A CSS class was not approved by the host.");
                if (!SafeStyle(control.Style)) throw new InvalidDataException("An inline style is outside the permitted visual subset.");
                foreach (var action in new[] { control.OnClick, control.OnChange }.Where(a => a.Length > 0)) CheckAction(action, control.Id);
                if (control.CustomComponent is { } custom)
                {
                    if (!IsToken(custom.ComponentId) || control.Kind != ControlKind.Panel || custom.Parameters is null || custom.Events is null || custom.Parameters.Count > 100 || custom.Events.Count > 30) throw new InvalidDataException("Invalid custom component metadata.");
                    var registration = catalog.Components.FirstOrDefault(c => c.Id == custom.ComponentId && c.ComponentType is not null);
                    if (registration is null) { result.Add(new("missing-component", "Component '" + custom.ComponentId + "' is not registered by this host; its data is preserved.", control.Id, false)); continue; }
                    if (!registration.AllowsChildContent && definition.Controls.Any(c => c.ParentId == control.Id)) throw new InvalidDataException(registration.DisplayName + " does not accept child content.");
                    foreach (var value in custom.Parameters)
                    {
                        var parameter = registration.Parameters.FirstOrDefault(p => p.Name == value.Key);
                        if (parameter is null) result.Add(new("missing-parameter", "Unknown parameter preserved: " + value.Key, control.Id, false));
                        else DesignerValues.Validate(parameter, value.Value);
                    }
                    foreach (var required in registration.Parameters.Where(p => p.Required && !custom.Parameters.ContainsKey(p.Name)))
                        result.Add(new("required-parameter", "Supply " + required.Name + ".", control.Id));
                    foreach (var action in custom.Events) { if (!registration.Events.Any(e => e.Name == action.Key)) throw new InvalidDataException("Unknown component event."); CheckAction(action.Value, control.Id); }
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or NullReferenceException) { result.Add(new("invalid-definition", ex.Message)); }
        return result;
        void CheckAction(string action, string id) { if (!IsToken(action) || !catalog.Actions.Any(a => a.Id == action)) result.Add(new("unavailable-action", "Host action is unavailable: " + action, id)); }
    }
    static readonly HashSet<string> Styles = new("color background-color border border-color border-width border-style border-radius padding padding-top padding-right padding-bottom padding-left margin margin-top margin-right margin-bottom margin-left gap font-size font-weight text-align align-items justify-content".Split(' '), StringComparer.OrdinalIgnoreCase);
    public static bool SafeStyle(string style)
    {
        if (style.Length > 1500) return false;
        foreach (var declaration in style.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = declaration.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !Styles.Contains(parts[0]) || parts[1].Length > 120 || !parts[1].All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '#' or '.' or '%' or ',' or '-')) return false;
        }
        return true;
    }
}
