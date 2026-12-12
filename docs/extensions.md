# Register a workspace panel

A trusted host can add a Razor component to Studio at startup. Create a component that implements the feature and register it with an ID and a display name:

```csharp
StudioPanel.Add<ExamplePanel>(services, "example-panel", "Example", contractVersion: 1);
```

Use `BlazorStudio.Core.StudioPanel` and the service collection of the host that renders Studio. Register dependencies used by your panel in the same composition root. An ID identifies a capability. Duplicate IDs and incompatible contract versions are rejected. Panel tabs appear beside Explorer once a solution is open. Panels mount on demand and remain mounted while you switch tabs. A component should dispose its own resources when Studio closes.

Registration supplies executable code from a trusted host. Do not load arbitrary assemblies from a workspace or treat an edition label as authorization. Use `CustomComponentRegistry` and the existing registration metadata when the goal is to add supported Razor elements to a toolbox.
