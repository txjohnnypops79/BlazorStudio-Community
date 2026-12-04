namespace BlazorStudio.Core.Services;

public interface IWorkspaceService
{
    string DefaultProjectsDirectory { get; }
    bool SupportsNativeDialogs { get; }
    IReadOnlyList<ProjectTemplateDefinition> Templates { get; }

    Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default);
    Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default);
    Task<WorkspaceSolution> OpenAsync(string path, CancellationToken cancellationToken = default);
    Task<WorkspaceSolution> CreateAsync(NewProjectRequest request, CancellationToken cancellationToken = default);
    Task<string> ReadTextFileAsync(string path, CancellationToken cancellationToken = default);
    Task<WorkspaceDocument> OpenDocumentAsync(WorkspaceSolution solution, string path, CancellationToken cancellationToken = default);
    Task<byte[]> ReadDesignAssetAsync(WorkspaceSolution solution, string path, CancellationToken cancellationToken = default)
        => throw new WorkspaceOperationException("This workspace provider does not support design image and font loading.");
    Task<WorkspaceDocument> SaveDocumentAsync(WorkspaceSolution solution, WorkspaceDocument original, string text, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkspaceDocument>> ApplyFileChangesAsync(WorkspaceSolution solution, IReadOnlyList<WorkspaceFileChange> changes, CancellationToken cancellationToken = default)
        => throw new WorkspaceOperationException("This workspace provider does not support project file transactions.");
}

public interface IWorkspaceDialog
{
    bool IsAvailable { get; }
    Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default);
    Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default);
}
