using Microsoft.AspNetCore.Components;

namespace BlazorStudio.Core.Services;

/// <summary>An optional editor supplied by an installed Studio extension.</summary>
public interface IWorkspaceDesigner
{
    bool CanDesign(WorkspaceProject project, string path);
    Type ComponentType { get; }
    string? OpenProjectLabel => null;
    string? OpenProjectDescription => null;
    string? PreferredFramework(WorkspaceProject project) => null;
}

/// <summary>Visual edits use the text the editor read, so late callbacks cannot overwrite newer source.</summary>
public sealed record WorkspaceDesignerEdit(string Path, string Before, string After);

public sealed record WorkspaceDesignerContext(
    string Path, string Text, bool ReadOnly,
    EventCallback<WorkspaceDesignerEdit> Changed,
    EventCallback SaveRequested,
    EventCallback CodeRequested,
    EventCallback CodeBehindRequested);

/// <summary>Build/run arguments for a trusted installed SDK extension. Opening a project never launches it.</summary>
public interface IWorkspaceRunCommand
{
    IReadOnlyList<string>? CreateArguments(WorkspaceProject project, WorkspaceRunRequest request);
}
