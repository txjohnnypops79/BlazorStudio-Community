namespace BlazorStudio.Core.Services;

public enum ProjectTemplateKind
{
    BlazorWebApp,
    BlazorWebAssemblyHosted,
    WebApi,
    Mvc,
    ClassLibrary,
    CleanArchitecture
}

public sealed record ProjectTemplateDefinition(
    ProjectTemplateKind Kind,
    string Name,
    string Description,
    bool IsAvailable = true,
    string? AvailabilityNote = null);

public sealed class NewProjectRequest
{
    public ProjectTemplateKind Template { get; set; } = ProjectTemplateKind.BlazorWebApp;
    public string ProjectName { get; set; } = "MyApp";
    public string SolutionName { get; set; } = "MyApp";
    public string DestinationDirectory { get; set; } = "";
    public string TargetFramework { get; set; } = "net10.0";
    public string Authentication { get; set; } = "None";
    public string DatabaseProvider { get; set; } = "None";
    public bool IncludeSampleContent { get; set; } = true;
    public bool InitializeGit { get; set; }
}

public sealed class WorkspaceSolution
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required string RootDirectory { get; init; }
    public List<WorkspaceProject> Projects { get; init; } = new();
}

public sealed class WorkspaceProject
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public string ProjectType { get; init; } = "Unknown";
    public bool IsRunnable { get; init; }
    public List<WorkspaceLaunchProfile> LaunchProfiles { get; init; } = new();
    public List<string> TargetFrameworks { get; init; } = new();
    public List<string> ProjectReferences { get; init; } = new();
    public List<string> PackageReferences { get; init; } = new();
    public List<WorkspaceNode> Children { get; init; } = new();
}

public sealed record WorkspaceLaunchProfile(string Name, string ApplicationUrl);
public enum WorkspaceFileAction { Design, Source, CodeBehind, AddPage, AddComponent, Rename, Delete }
public sealed record WorkspaceFileRequest(string Path, string ProjectPath, WorkspaceFileAction Action);
// Original=null creates a new file; Destination=null deletes the captured original.
public sealed record WorkspaceFileChange(WorkspaceDocument? Original, string? Destination, string Text);

/// <summary>The version actually read from disk, used to detect an outside edit before saving.</summary>
public sealed record WorkspaceDocument(string Path, string Text, string ContentHash, string EncodingName, bool HasBom)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

public sealed class WorkspaceNode
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public bool IsDirectory { get; init; }
    public List<WorkspaceNode> Children { get; init; } = new();
}

public sealed class WorkspaceOperationException(string message, string? details = null, Exception? inner = null)
    : Exception(message, inner)
{
    public string? Details { get; } = details;
}
