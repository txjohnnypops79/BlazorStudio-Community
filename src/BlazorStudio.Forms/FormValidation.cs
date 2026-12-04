using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BlazorStudio.Forms;

public static class FormValidation
{
    public static IReadOnlyList<FormIssue> Validate(FormDefinition definition, FormInput input,
        IReadOnlyDictionary<string, IReadOnlyList<FormOption>> choices, bool complete)
    {
        var issues = new List<FormIssue>();
        if (input.Values is null || input.Values.Count > definition.Fields.Count || Encoding.UTF8.GetByteCount(FormJson.Write(input)) > FormJson.MaxInputBytes || input.Values.Keys.Any(k => !definition.Fields.Any(f => f.Key == k))) return [new("invalid-input", "Unknown fields or excessive submission size.")];
        foreach (var field in definition.Fields)
        {
            var value = input.Values.GetValueOrDefault(field.Key);
            if (value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) && !FormSchema.ValidType(field.Type, value)) { issues.Add(new("type", "Enter a valid " + field.Type.ToString().ToLowerInvariant() + " value.", field.Key)); continue; }
            if (IsEmpty(value))
            {
                if (complete && field.Rules.Any(r => r.Kind == FormRuleKind.Required)) issues.Add(new("required", "Enter " + field.Label + ".", field.Key));
                // A missing checkbox value must not bypass a rule that requires explicit consent.
                if (complete && field.Rules.Any(r => r.Kind == FormRuleKind.MustBeTrue)) issues.Add(new("rule", field.Label + " must be checked.", field.Key));
                continue;
            }
            if (field.Type is FormFieldType.Choice or FormFieldType.TextCollection)
            {
                var selected = field.Type == FormFieldType.Choice ? [value.GetString()!] : value.EnumerateArray().Select(v => v.GetString()!).ToArray();
                if (selected.Any(v => !choices.GetValueOrDefault(field.Key, []).Any(o => o.Value == v))) issues.Add(new("choice", "Choose an available option.", field.Key));
            }
            // Drafts may be incomplete, but their types and selected options must still be valid.
            if (!complete) continue;
            foreach (var rule in field.Rules)
            {
                var length = value.ValueKind == JsonValueKind.Array ? value.GetArrayLength() : value.ValueKind == JsonValueKind.String ? value.GetString()!.Length : 0;
                var valid = rule.Kind switch
                {
                    FormRuleKind.Required => true,
                    FormRuleKind.MinLength => length >= rule.Length,
                    FormRuleKind.MaxLength => length <= rule.Length,
                    FormRuleKind.Minimum => value.GetDecimal() >= rule.Number,
                    FormRuleKind.Maximum => value.GetDecimal() <= rule.Number,
                    FormRuleKind.MustBeTrue => value.GetBoolean(),
                    FormRuleKind.DateOnOrAfter => string.CompareOrdinal(value.GetString(), rule.Date) >= 0,
                    FormRuleKind.DateOnOrBefore => string.CompareOrdinal(value.GetString(), rule.Date) <= 0,
                    _ => false
                };
                if (!valid) issues.Add(new("rule", field.Label + " does not satisfy " + rule.Kind + ".", field.Key));
            }
        }
        if (complete && issues.Count == 0)
        {
            foreach (var rule in definition.Rules)
            {
                var values = rule.Fields.Select(k => input.Values.GetValueOrDefault(k)).ToArray();
                var present = values.All(v => !IsEmpty(v));
                var valid = rule.Kind switch
                {
                    FormComparison.RequireAny => values.Any(v => !IsEmpty(v)),
                    FormComparison.NumericLessOrEqual => !present || values[0].GetDecimal() <= values[1].GetDecimal(),
                    FormComparison.DateLessOrEqual => !present || string.CompareOrdinal(values[0].GetString(), values[1].GetString()) <= 0,
                    _ => false
                };
                if (!valid) issues.Add(new("form-rule", rule.Message));
            }
        }
        return issues;
    }
    static bool IsEmpty(JsonElement value) => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
        value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()) ||
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0;
    public static FormInput Defaults(FormDefinition definition) => new(definition.Fields.ToDictionary(f => f.Key, f => f.DefaultValue?.Clone() ?? JsonSerializer.SerializeToElement<object?>(null), StringComparer.Ordinal));
}
