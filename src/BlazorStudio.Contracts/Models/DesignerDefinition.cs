using System.Text.Json;
using System.Text.Json.Serialization;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;

namespace BlazorStudio.Designer;

/// <summary>Describes a saved page without compiling C# or looking up .NET types from saved text.</summary>
public sealed class DesignerDefinition
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Untitled page";
    public List<FsControl> Controls { get; set; } = [];
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 96 };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static DesignerDefinition FromJson(string json)
    {
        if (json.Length > 1024 * 1024) throw new InvalidDataException("Definitions are limited to 1 MB.");
        var result = JsonSerializer.Deserialize<DesignerDefinition>(json, Json) ?? throw new InvalidDataException("The definition is empty.");
        if (result.SchemaVersion != 1) throw new InvalidDataException("Unsupported designer definition version.");
        ControlRegistry.Validate(result.ToPageDocument()); return result;
    }
    public DesignerDefinition Clone() => FromJson(ToJson());
    internal PageDocument ToPageDocument() => new() { DocumentId = Id, Name = "EmbeddedPage", Title = Title, Layout = PageLayout.Responsive, Controls = Controls, Code = "", Js = "", Css = "" };
    internal static DesignerDefinition FromPageDocument(PageDocument page) => new() { Id = page.DocumentId, Title = page.Title, Controls = page.Controls };
}
public sealed class DesignerCustomInstance
{
    public string ComponentId { get; set; } = "";
    public Dictionary<string, JsonElement> Parameters { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Events { get; set; } = new(StringComparer.Ordinal);
}
public enum DesignerOperation { View, Load, Save, Add, Edit, Delete, Move, Undo, Redo, Execute }
public sealed record DesignerAccessContext(DesignerOperation Operation, string? DocumentKey, string DocumentId, string? ControlId = null, string? ComponentId = null, string? ActionId = null);
public sealed record DesignerIssue(string Code, string Message, string? ControlId = null, bool IsError = true);
public sealed record DesignerFailure(string Operation, string Message);
public sealed record DesignerActionContext(string ActionId, string ControlId, JsonElement? Value);
public sealed record DesignerSaveContext(string? Key, DesignerDefinition Document);
public sealed record DesignerActionDefinition(string Id, string DisplayName);

public sealed record EmbeddedDesignerOptions
{
    public string Height { get; init; } = "560px";
    public bool ShowToolbox { get; init; } = true;
    public bool ShowProperties { get; init; } = true;
    public bool EnableKeyboardShortcuts { get; init; } = true;
    public IReadOnlyCollection<string> AllowedCssClasses { get; init; } = [];
}

public interface IDesignerDocumentStore
{
    Task<DesignerDefinition?> LoadAsync(string key, CancellationToken cancellationToken = default);
    Task SaveAsync(string key, DesignerDefinition definition, CancellationToken cancellationToken = default);
}
public interface IDesignerPermissionService
{
    ValueTask<bool> IsAllowedAsync(DesignerAccessContext context, CancellationToken cancellationToken = default);
}
public interface IDesignerComponentCatalog
{
    IReadOnlyList<DesignerComponentRegistration> Components { get; }
    IReadOnlyList<DesignerActionDefinition> Actions { get; }
}
