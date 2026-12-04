using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BlazorStudio.Designer;


/// <summary>Explicit host registrations only. Never looks up a Type or an assembly from saved data.</summary>
public sealed class DesignerCatalogBuilder
{
    readonly List<DesignerComponentRegistration> components = ToolboxCatalog.Groups.SelectMany(g => g.Components.Select(k => new DesignerComponentRegistration { Id = BuiltinId(k), DisplayName = ToolboxCatalog.DisplayName(k), Category = g.Name, BuiltinKind = k })).ToList();
    readonly List<DesignerActionDefinition> actions = [];
    public static string BuiltinId(ControlKind kind) => "builtin:" + kind;
    public DesignerCatalogBuilder AddAction(string id, string displayName) { actions.Add(new(id, displayName)); return this; }
    public DesignerCatalogBuilder Add<TComponent>(string id, string displayName, Action<DesignerComponentRegistration>? configure = null) where TComponent : IComponent
    {
        var type = typeof(TComponent);
        if (type.IsAbstract || type.ContainsGenericParameters) throw new ArgumentException("Register a concrete, closed component type.");
        if (components.Any(c => c.Id == id)) throw new ArgumentException("Duplicate component ID.");
        var parameters = new List<DesignerParameterDefinition>(); var events = new List<DesignerEventDefinition>(); bool child = false;
        // Only metadata for a type explicitly supplied by host code. No component or attribute constructor runs.
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CustomAttributes.Any(a => a.AttributeType == typeof(ParameterAttribute))))
        {
            if (property.SetMethod?.IsPublic != true) continue;
            var valueType = property.PropertyType;
            if (property.Name == "ChildContent" && valueType == typeof(RenderFragment)) { child = true; continue; }
            if (valueType == typeof(EventCallback)) { events.Add(new(property.Name, null)); continue; }
            if (valueType.IsGenericType && valueType.GetGenericTypeDefinition() == typeof(EventCallback<>))
            {
                var argument = valueType.GenericTypeArguments.Single();
                if (Kind(argument) != DesignerValueKind.Unsupported) events.Add(new(property.Name, argument));
                continue;
            }
            parameters.Add(new() { Name = property.Name, ValueType = valueType, Kind = Kind(valueType), Nullable = Nullable.GetUnderlyingType(valueType) is not null || valueType == typeof(string), EnumValues = (Nullable.GetUnderlyingType(valueType) ?? valueType).IsEnum ? Enum.GetNames(Nullable.GetUnderlyingType(valueType) ?? valueType) : [], Required = property.CustomAttributes.Any(a => a.AttributeType == typeof(EditorRequiredAttribute)) });
        }
        var registration = new DesignerComponentRegistration { Id = id, DisplayName = displayName, ComponentType = type, AllowsChildContent = child, Parameters = parameters, Events = events };
        configure?.Invoke(registration);
        foreach (var parameter in parameters.Where(p => p.DefaultValue is not null)) DesignerValues.Validate(parameter, parameter.DefaultValue!.Value);
        components.Add(registration); return this;
    }
    static DesignerValueKind Kind(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(string) ? DesignerValueKind.String : type == typeof(bool) ? DesignerValueKind.Boolean : type == typeof(int) ? DesignerValueKind.Integer : type == typeof(decimal) ? DesignerValueKind.Decimal : type.IsEnum ? DesignerValueKind.Enum : DesignerValueKind.Unsupported;
    }
    public IDesignerComponentCatalog Build()
    {
        if (actions.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count() != actions.Count || actions.Any(a => !DesignerDefinitionValidator.IsToken(a.Id))) throw new ArgumentException("Action IDs must be unique safe tokens.");
        if (components.Any(c => !DesignerDefinitionValidator.IsToken(c.Id))) throw new ArgumentException("Component IDs must be safe tokens.");
        return new Catalog(components.ToArray(), actions.ToArray());
    }
    sealed record Catalog(IReadOnlyList<DesignerComponentRegistration> Components, IReadOnlyList<DesignerActionDefinition> Actions) : IDesignerComponentCatalog;
    internal static readonly IDesignerComponentCatalog Default = new DesignerCatalogBuilder().Build();
}
public static class DesignerServiceCollectionExtensions
{
    public static IServiceCollection AddBlazorDesigner(this IServiceCollection services, Action<DesignerCatalogBuilder>? configure = null)
    {
        var builder = new DesignerCatalogBuilder(); configure?.Invoke(builder);
        services.TryAddSingleton(builder.Build());
        services.TryAddScoped<IDesignerPermissionService, AllowDesignerActions>();
        return services;
    }
    sealed class AllowDesignerActions : IDesignerPermissionService
    { public ValueTask<bool> IsAllowedAsync(DesignerAccessContext context, CancellationToken cancellationToken = default) => ValueTask.FromResult(true); }
}

public static class DesignerValues
{
    public static JsonElement Json(object? value) => JsonSerializer.SerializeToElement(value);
    public static void Validate(DesignerParameterDefinition parameter, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) { if (parameter.Nullable && !parameter.Required) return; throw new InvalidDataException(parameter.Name + " requires a value."); }
        var valid = parameter.Kind switch
        {
            DesignerValueKind.String => value.ValueKind == JsonValueKind.String,
            DesignerValueKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            DesignerValueKind.Integer => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
            DesignerValueKind.Decimal => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out _),
            DesignerValueKind.Enum => value.ValueKind == JsonValueKind.String && parameter.EnumValues.Contains(value.GetString()),
            _ => false
        };
        if (!valid) throw new InvalidDataException(parameter.Name + ": unsupported or invalid parameter value.");
        if (parameter.Kind == DesignerValueKind.String && (parameter.Required && string.IsNullOrWhiteSpace(value.GetString()) || value.GetString()!.Length > (parameter.MaximumLength ?? 16000))) throw new InvalidDataException(parameter.Name + ": required text is missing or too long.");
        if (parameter.Kind is DesignerValueKind.Integer or DesignerValueKind.Decimal && (parameter.Minimum is { } min && value.GetDecimal() < min || parameter.Maximum is { } max && value.GetDecimal() > max)) throw new InvalidDataException(parameter.Name + " is outside its permitted range.");
    }
    public static object? ToObject(DesignerParameterDefinition parameter, JsonElement value)
    {
        Validate(parameter, value);
        return JsonSerializer.Deserialize(value.GetRawText(), parameter.ValueType, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } });
    }
}
