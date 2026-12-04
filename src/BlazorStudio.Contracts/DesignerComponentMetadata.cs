using System.Text.Json;
using BlazorStudio.Core.Runtime;
namespace BlazorStudio.Designer;
public enum DesignerValueKind { Unsupported, String, Boolean, Integer, Decimal, Enum }
public sealed class DesignerParameterDefinition
{
    public required string Name { get; init; }
    public required Type ValueType { get; init; }
    public DesignerValueKind Kind { get; init; }
    public bool Nullable { get; init; }
    public bool Required { get; set; }
    public decimal? Minimum { get; set; }
    public decimal? Maximum { get; set; }
    public int? MaximumLength { get; set; }
    public JsonElement? DefaultValue { get; set; }
    public IReadOnlyList<string> EnumValues { get; init; } = [];
}
public sealed record DesignerEventDefinition(string Name, Type? ArgumentType);
public sealed class DesignerComponentRegistration
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public string Category { get; set; } = "Approved components";
    public ControlKind? BuiltinKind { get; init; }
    public Type? ComponentType { get; init; }
    public bool AllowsChildContent { get; init; }
    public IReadOnlyList<DesignerParameterDefinition> Parameters { get; init; } = [];
    public IReadOnlyList<DesignerEventDefinition> Events { get; init; } = [];
    public DesignerParameterDefinition Parameter(string name) => Parameters.Single(p => p.Name == name);
}
