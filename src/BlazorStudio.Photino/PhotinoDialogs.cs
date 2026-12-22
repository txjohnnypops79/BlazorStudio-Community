using BlazorStudio.Core.Services;

namespace BlazorStudio.Photino;

/// <summary>
/// The file pickers used to open a solution or a project.
/// Photino shows the normal dialog for each system: Windows Explorer dialogs, the Mac Finder panel, or GTK on Linux.
/// </summary>
internal sealed class PhotinoWorkspaceDialog : IWorkspaceDialog
{
    private readonly StudioWindowHolder windowHolder;

    public PhotinoWorkspaceDialog(StudioWindowHolder windowHolder)
    {
        this.windowHolder = windowHolder;
    }

    public bool IsAvailable => true;

    public async Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default)
    {
        var filters = new[] { (".NET solutions and projects", new[] { "*.slnx", "*.sln", "*.csproj" }) };
        string[] picked = await windowHolder.Get().ShowOpenFileAsync("Open solution or project", filters: filters);
        return DialogResults.FirstOrNull(picked);
    }

    public async Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default)
    {
        string[] picked = await windowHolder.Get().ShowOpenFolderAsync("Choose where the new solution folder will be created");
        return DialogResults.FirstOrNull(picked);
    }
}

/// <summary>Open, Save and Export for website projects.</summary>
internal sealed class PhotinoProjectFiles : IProjectFiles
{
    private const string ProjectExtension = ".blazorproject.json";

    // The Mac dialog only looks at the last part of an extension, so we filter on *.json everywhere.
    private static readonly (string Name, string[] Extensions)[] ProjectFilter =
    {
        ("Blazor website project", new[] { "*.json" })
    };

    private readonly StudioWindowHolder windowHolder;

    public PhotinoProjectFiles(StudioWindowHolder windowHolder)
    {
        this.windowHolder = windowHolder;
    }

    public async Task<OpenedProject?> OpenAsync()
    {
        string[] picked = await windowHolder.Get().ShowOpenFileAsync("Open page", filters: ProjectFilter);
        string? path = DialogResults.FirstOrNull(picked);
        if (path is null)
        {
            return null; // You pressed Cancel.
        }

        string json = await File.ReadAllTextAsync(path);
        return new OpenedProject(path, json);
    }

    public async Task<string?> SaveAsync(string json, string? currentPath, string suggestedName)
    {
        string? target = currentPath;

        // First save: ask where to put it.
        if (target is null)
        {
            // Photino's save dialog can't fill in a file name, so the suggested name goes in the title instead.
            string title = "Save website project as " + suggestedName + ProjectExtension;
            target = await windowHolder.Get().ShowSaveFileAsync(title, filters: ProjectFilter);
            if (string.IsNullOrEmpty(target))
            {
                return null; // You pressed Cancel.
            }

            // Add the extension if you typed only a name.
            if (!target.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                target += ProjectExtension;
            }
        }

        ProjectFileWriter.Save(target, json);
        return target;
    }

    public async Task<string?> ExportAsync(string pageName, IReadOnlyDictionary<string, string> files)
    {
        string[] picked = await windowHolder.Get().ShowOpenFolderAsync($"Choose a folder to export {pageName} into");
        string? folder = DialogResults.FirstOrNull(picked);
        if (folder is null)
        {
            return null; // You pressed Cancel.
        }

        // Each export gets its own new folder, for example Login-20261220-153000-123.
        // The writer refuses to overwrite a folder that already exists.
        string timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        string exportFolderName = pageName + "-" + timestamp;
        return await GeneratedProjectWriter.WriteBundleAsync(folder, exportFolderName, files);
    }
}

/// <summary>Small helper for reading what a Photino dialog returned.</summary>
internal static class DialogResults
{
    /// <summary>Photino returns a list of picked paths. An empty list means Cancel.</summary>
    public static string? FirstOrNull(string[]? picked)
    {
        if (picked is null || picked.Length == 0)
        {
            return null;
        }

        string first = picked[0];
        if (string.IsNullOrEmpty(first))
        {
            return null;
        }

        return first;
    }
}
