using System.Text.Json;
using System.Xml.Linq;

namespace BlazorStudio.Core.Services;

public sealed record ComponentRegistrations(WorkspaceProject Project, string Path, WorkspaceDocument? Snapshot, CustomComponentManifest Manifest, CustomComponentRegistry Registry);
public static class CustomComponentRegistrations
{
    public const string FileName = "blazorstudio.components.json";
    public static async Task<ComponentRegistrations> LoadAsync(WorkspaceSolution solution, IWorkspaceService workspace, string pagePath, NativeRazorDocument document, CancellationToken token = default)
    {
        var project = CustomComponentDiscovery.ProjectFor(solution, pagePath);
        var root = System.IO.Path.GetDirectoryName(project.Path)!;
        var path = System.IO.Path.Combine(root, FileName);
        WorkspaceDocument? snapshot = File.Exists(path) ? await workspace.OpenDocumentAsync(solution, path, token) : null;
        var manifest = snapshot is null ? new CustomComponentManifest() : JsonSerializer.Deserialize<CustomComponentManifest>(snapshot.Text, CustomComponentRegistry.Json) ?? throw new WorkspaceOperationException("Empty component manifest.");
        if (manifest.SchemaVersion != 1 || manifest.Components.Count > 200) throw new WorkspaceOperationException("Unsupported component manifest schema or more than 200 registrations.");
        var context = await CustomComponentDiscovery.ReadContextAsync(solution, workspace, project, pagePath, document, token);
        var registry = new CustomComponentRegistry(namespaces: context.Usings.Append(context.Namespace));
        foreach (var descriptor in manifest.Components)
        {
            await CheckSourceAsync(solution, workspace, project, descriptor, token);
            registry.Register(descriptor);
        }
        return new(project, path, snapshot, manifest, registry);
    }
    public static async Task<ComponentRegistrations> SaveAsync(WorkspaceSolution solution, IWorkspaceService workspace, ComponentRegistrations original, CustomComponentDescriptor descriptor, CancellationToken token = default)
    {
        await CheckSourceAsync(solution, workspace, original.Project, descriptor, token);
        if (descriptor.IsStale) throw new WorkspaceOperationException("Component source changed after discovery. Read its metadata again before registering.");
        var components = original.Manifest.Components.Where(c => c.Id != descriptor.Id).Append(descriptor).ToList();
        _ = new CustomComponentRegistry(components);
        var manifest = new CustomComponentManifest { Components = components };
        var text = JsonSerializer.Serialize(manifest, CustomComponentRegistry.Json) + "\n";
        var saved = (await workspace.ApplyFileChangesAsync(solution, [new(original.Snapshot, original.Path, text)], token)).Single();
        return new(original.Project, original.Path, saved, manifest, new CustomComponentRegistry(components, original.Registry.VisibleNamespaces));
    }
    static async Task CheckSourceAsync(WorkspaceSolution solution, IWorkspaceService workspace, WorkspaceProject owner, CustomComponentDescriptor descriptor, CancellationToken token)
    {
        CustomComponentRegistry.ValidateDescriptor(descriptor);
        var reachable = CustomComponentDiscovery.ReachableProjects(solution, owner);
        if (descriptor.SourceProject is not null)
        {
            var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(owner.Path)!, descriptor.SourceProject));
            if (!reachable.Contains(path)) throw new WorkspaceOperationException("Registered source project is not reachable from this project: " + descriptor.DisplayName);
            WorkspacePaths.Project(solution, path);
            if (descriptor.SourcePath is null) throw new WorkspaceOperationException("Source registration needs its Razor path.");
            var projectRoot = System.IO.Path.GetDirectoryName(path)!;
            var source = System.IO.Path.GetFullPath(System.IO.Path.Combine(projectRoot, descriptor.SourcePath));
            if (!source.StartsWith(projectRoot + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !source.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)) throw new WorkspaceOperationException("Registered source must stay inside its project.");
            var current = await workspace.OpenDocumentAsync(solution, source, token);
            var behind = File.Exists(source + ".cs") ? await workspace.OpenDocumentAsync(solution, source + ".cs", token) : null;
            descriptor.IsStale = descriptor.SourceHash is not null && (descriptor.SourceHash != current.ContentHash || descriptor.CodeBehindHash != behind?.ContentHash)
                || descriptor.SourceHash is null && descriptor.CodeBehindHash is not null && descriptor.CodeBehindHash != behind?.ContentHash;
            if (descriptor.IsStale && !descriptor.Diagnostics.Contains("Component source changed. Register this source again to refresh metadata.")) descriptor.Diagnostics.Add("Component source changed. Register this source again to refresh metadata.");
        }
        else
        {
            if (!descriptor.Approved) throw new WorkspaceOperationException("Manual library metadata must be explicitly approved by its project owner.");
            var projects = solution.Projects.Where(p => reachable.Contains(p.Path)).ToArray();
            var package = descriptor.PackageId is not null && projects.Any(p => p.PackageReferences.Contains(descriptor.PackageId, StringComparer.OrdinalIgnoreCase));
            var reference = false;
            foreach (var project in projects)
            {
                var xml = XDocument.Parse((await workspace.OpenDocumentAsync(solution, project.Path, token)).Text);
                if (xml.Descendants().Any(e => e.Name.LocalName == "Reference" && e.Attribute("Include")?.Value.Split(',')[0] == descriptor.AssemblyName)) reference = true;
            }
            if (!package && !reference) throw new WorkspaceOperationException("Manual library metadata needs an existing PackageId or assembly Reference. Registration does not install or add dependencies.");
        }
    }
}
