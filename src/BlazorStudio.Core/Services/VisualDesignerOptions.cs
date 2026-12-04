namespace BlazorStudio.Core.Services;

/// <summary>Host-owned presentation settings. These are not saved in the page document.</summary>
public sealed record VisualDesignerOptions
{
    public bool ShowToolbox { get; init; } = true;
    public bool ShowProperties { get; init; } = true;
    public bool ShowHistory { get; init; } = true;
    public bool ShowViewportControls { get; init; } = true;
    public bool ShowStatus { get; init; } = true;
    public bool CanvasVisible { get; init; } = true;
    public bool EnableKeyboardShortcuts { get; init; } = true;
    public int SnapSize { get; init; } = 8;
    public int MinimumControlSize { get; init; } = 16;
    public string Height { get; init; } = "640px";
    public IReadOnlyCollection<string> ReservedPageNames { get; init; } = [];
}
