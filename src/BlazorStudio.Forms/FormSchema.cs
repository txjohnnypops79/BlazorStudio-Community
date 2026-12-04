using System.Globalization;
using System.Text;
using System.Text.Json;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Designer;

namespace BlazorStudio.Forms;

/// <summary>Accepts only supported fields, validation rules and approved component IDs. Saved definitions cannot supply executable expressions or arbitrary property paths.</summary>
public sealed class FormSchema(FormComponentCatalog catalog, FormActionRegistry actions, FormDataSourceRegistry sources, FormRuntimeOptions limits)
{
    public static bool IsKey(string? key) => key is { Length: > 0 and <= 80 } && char.IsAsciiLetter(key[0]) && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    public static bool ValidOptions(IReadOnlyList<FormOption> options) => options.Count <= 200 && options.All(o => o is not null && o.Value is { Length: > 0 and <= 120 } && o.Label is { Length: > 0 and <= 200 } && !o.Value.Any(char.IsControl)) && options.Select(o => o.Value).Distinct(StringComparer.Ordinal).Count() == options.Count;
    public void Ensure(FormDefinition definition)
    {
        var issues = Inspect(definition); if (issues.Count > 0) throw new FormDefinitionException(issues);
    }
    public IReadOnlyList<FormIssue> Inspect(FormDefinition definition)
    {
        var errors = new List<FormIssue>();
        try
        {
            if (definition.SchemaVersion != 1 || definition.Id == Guid.Empty || !Enum.IsDefined(definition.State) || definition.Name is not { Length: > 0 and <= 200 } || definition.Revision < 0 || definition.Layout is null || definition.Fields is null || definition.Rules is null || definition.Actions is null || definition.Layout.Controls is null || definition.Layout.Controls.Count > Math.Min(limits.MaxControls, 200) || definition.Fields.Count > Math.Min(limits.MaxFields, 80) || definition.Rules.Count > 30 || definition.Actions.Count is < 1 or > 10 || Encoding.UTF8.GetByteCount(definition.ToJson()) > FormJson.MaxDefinitionBytes) throw new InvalidDataException("Invalid version, identifier, or resource limit.");
            // Read the definition back through the strict JSON parser before using host registrations.
            // Unknown properties and ambiguous JSON must not bypass the checks below.
            _ = definition.Clone();
            foreach (var issue in DesignerDefinitionValidator.Validate(definition.Layout, catalog)) errors.Add(new(issue.Code, issue.Message, issue.ControlId));
            if (errors.Count > 0) return errors;
            foreach (var control in definition.Layout.Controls)
            {
                var componentId = control.CustomComponent?.ComponentId ?? DesignerCatalogBuilder.BuiltinId(control.Kind);
                if (!limits.AllowedComponentIds.Contains(componentId, StringComparer.Ordinal) || !catalog.Components.Any(c => c.Id == componentId)) errors.Add(new("unapproved-component", "This component is not approved for forms: " + componentId));
                if (!SafeAsset(control.Src) || control.Slides.Any(s => !SafeAsset(s.ImageUrl))) errors.Add(new("unapproved-asset", "Images must use approved static asset paths without queries or traversal."));
                if (control.Kind is ControlKind.NavLink or ControlKind.Breadcrumbs || control.CustomComponent?.Parameters.Keys.Any(k => catalog.Components.FirstOrDefault(c => c.Id == componentId)?.Parameters.All(p => p.Name != k) != false) == true) errors.Add(new("unsafe-property", "Use approved route actions; unknown custom parameters are not accepted."));
                foreach (var action in new[] { control.OnClick, control.OnChange }.Concat(control.CustomComponent?.Events.Values ?? Enumerable.Empty<string>()).Where(a => !string.IsNullOrEmpty(a)))
                    if (!definition.Actions.Contains(action, StringComparer.Ordinal)) errors.Add(new("unapproved-action", "An event references an action not enabled by this form."));
            }
            if (definition.Actions.Distinct(StringComparer.Ordinal).Count() != definition.Actions.Count || definition.Actions.Any(a => !IsKey(a) || actions.Find(a) is null)) errors.Add(new("unapproved-action", "Only unique registered action IDs are accepted."));
            var keys = new HashSet<string>(StringComparer.Ordinal); var controls = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in definition.Fields)
            {
                if (field is null || !IsKey(field.Key) || !keys.Add(field.Key) || !controls.Add(field.ControlId) || field.Label is not { Length: > 0 and <= 200 } || !Enum.IsDefined(field.Type) || field.Options is null || !ValidOptions(field.Options) || field.Rules is null || field.Rules.Count > 10 || field.Rules.Select(r => r.Kind).Distinct().Count() != field.Rules.Count) throw new InvalidDataException("Invalid/duplicate field definitions or validation limits.");
                var control = definition.Layout.Controls.SingleOrDefault(c => c.Id == field.ControlId);
                if (control is null || control.CustomComponent is not null || !Compatible(field.Type, control.Kind)) throw new InvalidDataException("A field must bind to one compatible built-in input.");
                for (var parent = control; parent is not null; parent = definition.Layout.Controls.FirstOrDefault(c => c.Id == parent.ParentId))
                    if (!parent.Visible || !parent.Enabled) throw new InvalidDataException("Bound fields and their containers must be visible and enabled.");
                if (field.DataSourceId is not null && (!IsKey(field.DataSourceId) || !sources.Contains(field.DataSourceId) || field.Options.Count > 0)) throw new InvalidDataException("Unknown data source, or conflicting static/dynamic options.");
                if ((field.Options.Count > 0 || field.DataSourceId is not null) && field.Type is not (FormFieldType.Choice or FormFieldType.TextCollection)) throw new InvalidDataException("Only choice/collection fields use option sources.");
                foreach (var rule in field.Rules)
                {
                    var valid = rule.Kind switch
                    {
                        FormRuleKind.Required => true,
                        FormRuleKind.MinLength or FormRuleKind.MaxLength => field.Type is FormFieldType.Text or FormFieldType.TextCollection && rule.Length is >= 0 and <= 2000,
                        FormRuleKind.Minimum or FormRuleKind.Maximum => field.Type is FormFieldType.Integer or FormFieldType.Decimal && rule.Number is not null,
                        FormRuleKind.MustBeTrue => field.Type == FormFieldType.Boolean,
                        FormRuleKind.DateOnOrAfter or FormRuleKind.DateOnOrBefore => field.Type == FormFieldType.Date && DateOnly.TryParseExact(rule.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                        _ => false
                    };
                    if (!valid) throw new InvalidDataException("A validation rule is incompatible with its field.");
                }
                if (field.DefaultValue is { } value && !ValidType(field.Type, value)) throw new InvalidDataException("A field default has an incompatible type.");
            }
            foreach (var rule in definition.Rules)
            {
                if (rule is null || !Enum.IsDefined(rule.Kind) || rule.Message is not { Length: > 0 and <= 300 } || rule.Fields is null || rule.Fields.Count is < 1 or > 10 || rule.Fields.Distinct().Count() != rule.Fields.Count || rule.Fields.Any(k => !keys.Contains(k))) throw new InvalidDataException("Invalid form-level rule.");
                var types = definition.Fields.Where(f => rule.Fields.Contains(f.Key)).Select(f => f.Type).ToArray();
                if (rule.Kind == FormComparison.NumericLessOrEqual && (types.Length != 2 || types.Any(t => t is not (FormFieldType.Integer or FormFieldType.Decimal))) || rule.Kind == FormComparison.DateLessOrEqual && (types.Length != 2 || types.Any(t => t != FormFieldType.Date))) throw new InvalidDataException("Incompatible form-level comparison.");
            }
            if (definition.Layout.Controls.Any(c => c.CustomComponent is null && Enum.GetValues<FormFieldType>().Any(t => Compatible(t, c.Kind)) && !controls.Contains(c.Id))) errors.Add(new("missing-binding", "Every built-in input must have an explicit field binding."));
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException or InvalidOperationException or NullReferenceException) { errors.Add(new("invalid-schema", "The form has an invalid structure or unsupported field configuration.")); }
        return errors;
    }
    bool SafeAsset(string url) => url.Length == 0 || url.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.') && !url.Split('/').Contains("..") && limits.ApprovedAssetPrefixes.Any(prefix => prefix.StartsWith('/') && !prefix.StartsWith("//") && prefix.EndsWith('/') && url.StartsWith(prefix, StringComparison.Ordinal));
    public static bool Compatible(FormFieldType type, ControlKind kind) => type switch
    {
        FormFieldType.Text => kind is ControlKind.TextBox or ControlKind.TextArea or ControlKind.EmailInput or ControlKind.SearchBox or ControlKind.PasswordInput,
        FormFieldType.Integer or FormFieldType.Decimal => kind is ControlKind.NumberInput or ControlKind.RangeInput,
        FormFieldType.Boolean => kind is ControlKind.CheckBox or ControlKind.Toggle,
        FormFieldType.Date => kind == ControlKind.DatePicker,
        FormFieldType.Choice => kind is ControlKind.Dropdown or ControlKind.RadioGroup,
        FormFieldType.TextCollection => kind == ControlKind.Dropdown,
        _ => false
    };
    public static bool ValidType(FormFieldType type, JsonElement value) => value.ValueKind == JsonValueKind.Null || type switch
    {
        FormFieldType.Text => value.ValueKind == JsonValueKind.String && value.GetString()!.Length <= 2000,
        FormFieldType.Choice => value.ValueKind == JsonValueKind.String && value.GetString()!.Length <= 120,
        FormFieldType.Integer => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
        FormFieldType.Decimal => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out _),
        FormFieldType.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        FormFieldType.Date => value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        FormFieldType.TextCollection => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= 100 && value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String && v.GetString()!.Length <= 120) && value.EnumerateArray().Select(v => v.GetString()).Distinct(StringComparer.Ordinal).Count() == value.GetArrayLength(),
        _ => false
    };
}
