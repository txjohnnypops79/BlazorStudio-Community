using BlazorStudio.Core.Runtime;
using BlazorStudio.Designer;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace EmbeddedDesignerHost;

// This sample stores definitions in protected, per-tab browser session storage.
// A production host should implement its own authenticated, tenant-scoped persistence and concurrency checks.
public sealed class SessionDocumentStore(ProtectedSessionStorage storage) : IDesignerDocumentStore
{
    public bool FailNextSave { get; set; }
    static string StorageKey(string key) => key is "primary" or "secondary" ? "embedded-designer:" + key : throw new ArgumentException("Unknown sample document.");
    public async Task<DesignerDefinition?> LoadAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var saved = await storage.GetAsync<string>(StorageKey(key));
        return saved.Success && saved.Value is not null ? DesignerDefinition.FromJson(saved.Value) : Seed(key);
    }
    public async Task SaveAsync(string key, DesignerDefinition definition, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FailNextSave) { FailNextSave = false; throw new IOException("Demonstration storage failure."); }
        await storage.SetAsync(StorageKey(key), definition.ToJson());
    }
    static DesignerDefinition Seed(string key) => new()
    {
        Id = key, Title = key == "primary" ? "Receiving page" : "Independent second page",
        Controls = [new FsControl { Name = "Title1", Kind = ControlKind.Heading, Text = "Warehouse workspace", MinHeight = 40 },
            new FsControl { Name = "Note1", Kind = ControlKind.Paragraph, Text = "Select an element, edit its properties, or drag a component from the toolbox." },
            new FsControl { Name = "Counter1", Kind = ControlKind.Panel, CustomComponent = new() { ComponentId = "sample:counter", Parameters = new() { ["Caption"] = DesignerValues.Json("Stock check"), ["Quantity"] = DesignerValues.Json(5) }, Events = new() { ["QuantityChanged"] = "show-message" } } }]
    };
}
public sealed class SampleMessageService { public string Hint => "Service supplied by the host application"; }
