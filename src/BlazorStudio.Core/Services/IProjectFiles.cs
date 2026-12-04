namespace BlazorStudio.Core.Services;

public record OpenedProject(string Path, string Json);

/// <summary>File access supplied by the host (native dialogs on desktop).</summary>
public interface IProjectFiles
{
    Task<OpenedProject?> OpenAsync();
    /// <returns>The path saved to, or null if cancelled.</returns>
    Task<string?> SaveAsync(string json, string? currentPath, string suggestedName);
    /// <returns>The folder written to, or null if cancelled.</returns>
    Task<string?> ExportAsync(string pageName, IReadOnlyDictionary<string, string> files);
}
