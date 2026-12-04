using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

public enum ComponentParameterKind { Unsupported, String, Boolean, Int32, Decimal, Enum }
public sealed record ComponentEnumValue(string Name, string Value);
public sealed class ComponentParameterDescriptor
{
    public string Name { get; set; } = "";
    public string TypeName { get; set; } = "";
    public ComponentParameterKind Kind { get; set; }
    public bool Nullable { get; set; }
    public bool EditorRequired { get; set; }
    public bool Required { get; set; }
    public JsonElement? DefaultValue { get; set; }
    public decimal? Minimum { get; set; }
    public decimal? Maximum { get; set; }
    public int? MaximumLength { get; set; }
    public List<ComponentEnumValue> EnumValues { get; set; } = [];
    public string? Diagnostic { get; set; }
}
public sealed record ComponentEventDescriptor(string Name, string? ArgumentType = null, string? Diagnostic = null);
public sealed record ComponentContentDescriptor(string Name, bool Templated = false, bool Required = false);
public sealed class ComponentPreviewDescriptor
{
    // A label is data, never an HTML template or an executable component type.
    public string Label { get; set; } = "";
    public string Strategy { get; set; } = "Placeholder";
    public bool RequiresServices { get; set; }
}
public sealed class CustomComponentDescriptor
{
    public string Id { get; set; } = "";
    public string TypeName { get; set; } = "";
    public string AssemblyName { get; set; } = "";
    public string? SourceProject { get; set; }
    public string? SourcePath { get; set; }
    public string? SourceHash { get; set; }
    public string? CodeBehindHash { get; set; }
    public string? PackageId { get; set; }
    public bool Approved { get; set; }
    public string DisplayName { get; set; } = "";
    public string Category { get; set; } = "Project components";
    public List<ComponentParameterDescriptor> Parameters { get; set; } = [];
    public List<ComponentEventDescriptor> Events { get; set; } = [];
    public List<ComponentContentDescriptor> ChildContent { get; set; } = [];
    public ComponentPreviewDescriptor Preview { get; set; } = new();
    public List<string> Diagnostics { get; set; } = [];
    public bool Generic { get; set; }
    [JsonIgnore] public bool IsStale { get; set; }
    [JsonIgnore] public bool AllowsChildren => ChildContent.Any(c => c.Name == "ChildContent" && !c.Templated);
    [JsonIgnore] public bool CanAdd => Approved && !IsStale && !Generic && !Parameters.Any(p => (p.EditorRequired || p.Required) && p.Kind == ComponentParameterKind.Unsupported) && !ChildContent.Any(c => c.Required && (c.Name != "ChildContent" || c.Templated));
}
public sealed class CustomComponentManifest
{
    public int SchemaVersion { get; set; } = 1;
    public List<CustomComponentDescriptor> Components { get; set; } = [];
}

/// <summary>Metadata only. Registration never creates a Type, executes a constructor or activates DI.</summary>
public sealed class CustomComponentRegistry
{
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    readonly Dictionary<string, CustomComponentDescriptor> components = new(StringComparer.Ordinal);
    public IReadOnlyCollection<CustomComponentDescriptor> Components => components.Values;
    public IReadOnlySet<string> VisibleNamespaces { get; }
    public CustomComponentRegistry(IEnumerable<CustomComponentDescriptor>? descriptors = null, IEnumerable<string>? namespaces = null)
    {
        VisibleNamespaces = new HashSet<string>(namespaces ?? [], StringComparer.Ordinal);
        foreach (var descriptor in descriptors ?? []) Register(descriptor);
    }
    public void Register(CustomComponentDescriptor descriptor)
    {
        ValidateDescriptor(descriptor);
        if (components.Values.Any(c => c.Id != descriptor.Id && c.TypeName == descriptor.TypeName)) throw new WorkspaceOperationException("The component type is already registered under another ID.");
        components[descriptor.Id] = descriptor;
    }
    public CustomComponentDescriptor? Resolve(string tag)
    {
        var matches = components.Values.Where(c => c.Approved && !c.IsStale && (c.TypeName == tag || c.TypeName.Split('.').Last() == tag && VisibleNamespaces.Contains(c.TypeName[..c.TypeName.LastIndexOf('.')]))).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
    public CustomComponentDescriptor Get(string id) => components.GetValueOrDefault(id) ?? throw new WorkspaceOperationException("This component is no longer registered. Reload Design.");
    public static bool ValidType(string type) => type.Length <= 300 && !type.Contains('@') && SyntaxFactory.ParseName(type) is NameSyntax name && !name.ContainsDiagnostics && name.ToString() == type && !type.Contains('<') && type.Split('.').All(SyntaxFacts.IsValidIdentifier);
    public static void ValidateDescriptor(CustomComponentDescriptor component)
    {
        if (component.Parameters is null || component.Events is null || component.ChildContent is null || component.Preview is null || component.Diagnostics is null || component.DisplayName is null || component.Category is null || component.Preview.Label is null) throw new WorkspaceOperationException("Component metadata lists, display names and preview metadata must not be null.");
        if (string.IsNullOrWhiteSpace(component.Id) || component.Id.Length > 200 || !ValidType(component.TypeName) || !component.TypeName.Contains('.') || string.IsNullOrWhiteSpace(component.AssemblyName)) throw new WorkspaceOperationException("A registration needs a stable ID, assembly and fully qualified component name.");
        if (component.Preview.Strategy != "Placeholder") throw new WorkspaceOperationException("Only non-executing Placeholder previews are supported.");
        var names = component.Parameters.Select(p => p.Name).Concat(component.Events.Select(e => e.Name)).Concat(component.ChildContent.Select(c => c.Name)).ToArray();
        if (names.Length > 200 || names.Any(n => !SyntaxFacts.IsValidIdentifier(n) || n.StartsWith('@')) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length) throw new WorkspaceOperationException("Parameter/event/content names must be unique C# identifiers.");
        foreach (var parameter in component.Parameters)
        {
            if (parameter.Minimum > parameter.Maximum || parameter.MaximumLength < 0) throw new WorkspaceOperationException("Invalid parameter validation range: " + parameter.Name);
            if (parameter.Kind == ComponentParameterKind.Enum && (!ValidType(parameter.TypeName) || parameter.EnumValues.Count == 0 || parameter.EnumValues.Select(v => v.Name).Distinct().Count() != parameter.EnumValues.Count || parameter.EnumValues.Any(v => !SyntaxFacts.IsValidIdentifier(v.Name)))) throw new WorkspaceOperationException("Enum metadata must supply its type and unique named values.");
            if (parameter.DefaultValue is { } value && parameter.Kind != ComponentParameterKind.Unsupported)
            {
                try { ComponentParameterValues.Validate(parameter, value); }
                catch (WorkspaceOperationException ex) { var notice = parameter.Name + " default needs a value before use: " + ex.Message; if (!component.Diagnostics.Contains(notice)) component.Diagnostics.Add(notice); }
            }
        }
        foreach (var evt in component.Events.Where(e => e.ArgumentType is not null && e.Diagnostic is null))
            if (!ComponentParameterValues.SafeCallbackType(evt.ArgumentType!)) throw new WorkspaceOperationException("Unsupported callback argument type: " + evt.ArgumentType);
    }
}

public sealed record ComponentParameterValue(bool IsSet, bool IsExpression, JsonElement? Value, string? Diagnostic = null);
public static class ComponentParameterValues
{
    public static JsonElement Value(object? value) => JsonSerializer.SerializeToElement(value);
    public static bool SafeCallbackType(string name) => name.TrimEnd('?') is "string" or "bool" or "int" or "decimal" or "object" || CustomComponentRegistry.ValidType(name.TrimEnd('?'));
    public static JsonElement InitialValue(ComponentParameterDescriptor parameter)
    {
        if (parameter.DefaultValue is { } value) { try { Validate(parameter, value); return value; } catch (WorkspaceOperationException) { } }
        if (parameter.Nullable && !parameter.Required) return Value(null);
        var initial = parameter.Kind switch
        {
            ComponentParameterKind.String => Value(parameter.Required ? "Value"[..Math.Min(5, parameter.MaximumLength ?? 5)] : ""),
            ComponentParameterKind.Boolean => Value(false),
            ComponentParameterKind.Int32 => Value((int)Math.Ceiling(parameter.Minimum ?? 0)),
            ComponentParameterKind.Decimal => Value(parameter.Minimum ?? 0),
            ComponentParameterKind.Enum => Value(parameter.EnumValues.First().Name),
            _ => throw new WorkspaceOperationException("Set this parameter in Code.")
        };
        Validate(parameter, initial); return initial;
    }
    public static void Validate(ComponentParameterDescriptor parameter, JsonElement value)
    {
        if (parameter.Kind == ComponentParameterKind.Unsupported) throw new WorkspaceOperationException(parameter.Diagnostic ?? "This parameter is code-only.");
        if (value.ValueKind == JsonValueKind.Null)
        {
            if (!parameter.Nullable || parameter.Required) throw new WorkspaceOperationException(parameter.Name + " does not allow null.");
            return;
        }
        bool valid = parameter.Kind switch
        {
            ComponentParameterKind.String => value.ValueKind == JsonValueKind.String,
            ComponentParameterKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            ComponentParameterKind.Int32 => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
            ComponentParameterKind.Decimal => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out _),
            ComponentParameterKind.Enum => value.ValueKind == JsonValueKind.String && parameter.EnumValues.Any(e => e.Name == value.GetString()),
            _ => false
        };
        if (!valid) throw new WorkspaceOperationException("Invalid " + parameter.Kind + " value for " + parameter.Name + ".");
        if (parameter.Kind == ComponentParameterKind.String && (parameter.Required && string.IsNullOrWhiteSpace(value.GetString()) || parameter.MaximumLength is { } length && value.GetString()!.Length > length)) throw new WorkspaceOperationException(parameter.Name + " is required or exceeds its maximum length.");
        if (parameter.Kind is ComponentParameterKind.Int32 or ComponentParameterKind.Decimal && (parameter.Minimum is { } min && value.GetDecimal() < min || parameter.Maximum is { } max && value.GetDecimal() > max)) throw new WorkspaceOperationException(parameter.Name + " is outside its allowed range.");
    }
    public static string RazorValue(ComponentParameterDescriptor parameter, JsonElement value)
    {
        Validate(parameter, value);
        if (value.ValueKind == JsonValueKind.Null) return "@((" + CSharpType(parameter) + ")null)";
        return parameter.Kind switch
        {
            ComponentParameterKind.String => NativeRazorDocument.Encode(value.GetString()!),
            ComponentParameterKind.Boolean => value.GetBoolean() ? "true" : "false",
            ComponentParameterKind.Int32 => value.GetInt32().ToString(CultureInfo.InvariantCulture),
            ComponentParameterKind.Decimal => value.GetDecimal().ToString(CultureInfo.InvariantCulture) + "m",
            ComponentParameterKind.Enum => "global::" + parameter.TypeName + "." + value.GetString(),
            _ => throw new WorkspaceOperationException("Unsupported parameter.")
        };
    }
    public static string CSharpType(ComponentParameterDescriptor parameter) => (parameter.Kind switch { ComponentParameterKind.String => "string", ComponentParameterKind.Boolean => "bool", ComponentParameterKind.Int32 => "int", ComponentParameterKind.Decimal => "decimal", _ => "global::" + parameter.TypeName }) + (parameter.Nullable ? "?" : "");
    public static JsonElement ParseInput(ComponentParameterDescriptor parameter, string text) => parameter.Kind switch
    {
        ComponentParameterKind.String or ComponentParameterKind.Enum => Value(text),
        ComponentParameterKind.Boolean when bool.TryParse(text, out var boolean) => Value(boolean),
        ComponentParameterKind.Int32 when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer) => Value(integer),
        ComponentParameterKind.Decimal when decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) => Value(number),
        _ => throw new WorkspaceOperationException("Enter a valid " + parameter.Kind + " value.")
    };
    public static ComponentParameterValue Read(ComponentParameterDescriptor parameter, string? raw, bool hasCSharp, bool minimized = false)
    {
        if (raw is null) return new(false, false, parameter.DefaultValue);
        try
        {
            JsonElement value;
            if (minimized && parameter.Kind == ComponentParameterKind.Boolean) value = Value(true);
            else if (parameter.Kind == ComponentParameterKind.String && !hasCSharp) value = Value(System.Net.WebUtility.HtmlDecode(raw));
            else
            {
                var expression = SyntaxFactory.ParseExpression(raw.Trim().TrimStart('@'));
                if (expression.ContainsDiagnostics) return new(true, true, null, "C# expression; edit in Code.");
                while (expression is ParenthesizedExpressionSyntax parens) expression = parens.Expression;
                if (expression is CastExpressionSyntax cast)
                {
                    if (cast.Type.ToString() != CSharpType(parameter)) return new(true, true, null, "Typed C# expression; edit in Code.");
                    expression = cast.Expression;
                }
                if (expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.NullLiteralExpression)) value = Value(null);
                else if (parameter.Kind == ComponentParameterKind.Enum)
                {
                    var candidate = expression.ToString().Replace("global::", "", StringComparison.Ordinal);
                    var prefix = parameter.TypeName + ".";
                    if (!candidate.StartsWith(prefix, StringComparison.Ordinal)) return new(true, true, null, "Enum expression; edit in Code.");
                    value = Value(candidate[prefix.Length..]);
                }
                else if (parameter.Kind == ComponentParameterKind.String && expression is LiteralExpressionSyntax str && str.Token.Value is string text) value = Value(text);
                else if (parameter.Kind == ComponentParameterKind.Boolean && expression is LiteralExpressionSyntax boolean && boolean.Token.Value is bool flag) value = Value(flag);
                else
                {
                    var sign = 1;
                    if (expression is PrefixUnaryExpressionSyntax unary && unary.IsKind(SyntaxKind.UnaryMinusExpression)) { sign = -1; expression = unary.Operand; }
                    if (expression is not LiteralExpressionSyntax number || number.Token.Value is not (int or long or uint or ulong or decimal)) return new(true, true, null, "C# expression; edit in Code.");
                    value = Value(Convert.ToDecimal(number.Token.Value, CultureInfo.InvariantCulture) * sign);
                }
            }
            Validate(parameter, value); return new(true, false, value);
        }
        catch (Exception ex) when (ex is WorkspaceOperationException or OverflowException or FormatException) { return new(true, true, null, ex.Message); }
    }
}
