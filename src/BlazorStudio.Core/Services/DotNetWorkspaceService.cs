using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Text.Json;

namespace BlazorStudio.Core.Services;

/// <summary>
/// Creates projects through the installed .NET SDK and inspects existing solutions without modifying them.
/// Browser hosts may restrict all access to an assigned workspace root.
/// </summary>
public sealed partial class DotNetWorkspaceService : IWorkspaceService
{
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".vs", "node_modules", "packages", "artifacts", "TestResults", ".blazorstudio",
        ".agents", ".codex", ".codex-build", ".codex-temp", ".tmp", ".tmpbuild", ".docx-qa"
    };

    private readonly IWorkspaceDialog _dialog;
    private readonly string? _allowedRoot;

    public DotNetWorkspaceService(string defaultProjectsDirectory, IWorkspaceDialog dialog, bool restrictToDefaultDirectory)
    {
        DefaultProjectsDirectory = Path.GetFullPath(defaultProjectsDirectory);
        _dialog = dialog;
        _allowedRoot = restrictToDefaultDirectory ? EnsureTrailingSeparator(DefaultProjectsDirectory) : null;
    }

    public string DefaultProjectsDirectory { get; }
    public bool SupportsNativeDialogs => _dialog.IsAvailable;

    public IReadOnlyList<ProjectTemplateDefinition> Templates { get; } =
    [
        new(ProjectTemplateKind.BlazorWebApp, "Blazor Web Application", "Interactive server or WebAssembly Blazor application."),
        new(ProjectTemplateKind.BlazorWebAssemblyHosted, "Blazor WebAssembly + API", "Client-side Blazor application with an ASP.NET Core API host."),
        new(ProjectTemplateKind.WebApi, "ASP.NET Core Web API", "Controller-based HTTP API with OpenAPI support."),
        new(ProjectTemplateKind.Mvc, "ASP.NET Core MVC", "Server-rendered MVC web application."),
        new(ProjectTemplateKind.ClassLibrary, "Class Library", "Reusable .NET class library."),
        new(ProjectTemplateKind.CleanArchitecture, "Clean Architecture Solution", "Domain, Application, Infrastructure, API, Blazor, and test projects."),
        new(ProjectTemplateKind.BlazorWebApp, "Windows Forms", "Planned desktop designer support.", false, "Future support"),
        new(ProjectTemplateKind.BlazorWebApp, "Blazor Hybrid", "Planned MAUI/desktop hybrid support.", false, "Future support")
    ];

    public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default) =>
        _dialog.ChooseExistingAsync(cancellationToken);

    public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default) =>
        _dialog.ChooseDestinationAsync(cancellationToken);

    public async Task<WorkspaceSolution> CreateAsync(NewProjectRequest request, CancellationToken cancellationToken = default)
    {
        ValidateName(request.ProjectName, "project");
        ValidateName(request.SolutionName, "solution");
        ValidateFramework(request.TargetFramework);
        ValidateChoice(request.Authentication, ["None", "Individual"], "authentication");
        ValidateChoice(request.DatabaseProvider, ["None"], "database provider");

        var destination = ResolvePath(string.IsNullOrWhiteSpace(request.DestinationDirectory)
            ? DefaultProjectsDirectory
            : request.DestinationDirectory, mustExist: false);
        var solutionRoot = Path.Combine(destination, request.SolutionName);
        EnsureAllowed(solutionRoot);
        if (Directory.Exists(solutionRoot) && Directory.EnumerateFileSystemEntries(solutionRoot).Any())
            throw new WorkspaceOperationException($"The destination '{solutionRoot}' is not empty.");

        Directory.CreateDirectory(solutionRoot);
        try
        {
            await RunDotNetAsync(solutionRoot, cancellationToken, "new", "sln", "-n", request.SolutionName, "-f", "slnx");

            switch (request.Template)
            {
                case ProjectTemplateKind.BlazorWebApp:
                    await CreateProjectAsync("blazor", request.ProjectName, solutionRoot, request, cancellationToken,
                        "--auth", request.Authentication, "--interactivity", "Server");
                    break;
                case ProjectTemplateKind.BlazorWebAssemblyHosted:
                    await CreateHostedWasmAsync(request, solutionRoot, cancellationToken);
                    break;
                case ProjectTemplateKind.WebApi:
                    await CreateProjectAsync("webapi", request.ProjectName, solutionRoot, request, cancellationToken,
                        "--auth", "None", "--use-controllers");
                    break;
                case ProjectTemplateKind.Mvc:
                    await CreateProjectAsync("mvc", request.ProjectName, solutionRoot, request, cancellationToken,
                        "--auth", request.Authentication);
                    break;
                case ProjectTemplateKind.ClassLibrary:
                    await CreateProjectAsync("classlib", request.ProjectName, solutionRoot, request, cancellationToken);
                    break;
                case ProjectTemplateKind.CleanArchitecture:
                    await CreateCleanArchitectureAsync(request, solutionRoot, cancellationToken);
                    break;
                default:
                    throw new WorkspaceOperationException("The selected project template is not supported.");
            }

            if (request.InitializeGit)
            {
                await RunDotNetAsync(solutionRoot, cancellationToken, "new", "gitignore");
                await RunProcessAsync("git", solutionRoot, cancellationToken, "init");
            }

            var solutionPath = Directory.EnumerateFiles(solutionRoot, request.SolutionName + ".sln*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault() ?? throw new WorkspaceOperationException("The .NET SDK did not create a solution file.");
            return await OpenAsync(solutionPath, cancellationToken);
        }
        catch
        {
            // Keep generated files for diagnosis and recovery. Never silently delete partially created work.
            throw;
        }
    }

    public async Task<WorkspaceSolution> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = ResolvePath(path, mustExist: true);
        var extension = Path.GetExtension(fullPath);
        if (!extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            throw new WorkspaceOperationException("Open a .slnx, .sln, or .csproj file.");

        var projectPaths = extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase)
            ? [fullPath]
            : await ReadSolutionProjectsAsync(fullPath, cancellationToken);
        var projects = new List<WorkspaceProject>();
        var pending = new Queue<string>(projectPaths);
        var inspected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryDequeue(out var projectPath))
        {
            if (!inspected.Add(projectPath)) continue;
            if (inspected.Count > 500) throw new WorkspaceOperationException("This workspace exceeds the 500-project inspection limit.");
            cancellationToken.ThrowIfCancellationRequested();
            EnsureAllowed(projectPath);
            if (!File.Exists(projectPath)) continue;
            var project = await InspectProjectAsync(projectPath, cancellationToken);
            projects.Add(project);
            // Inspect declared references as text too, including when opening a single .csproj.
            foreach (var reference in project.ProjectReferences.Where(r => !r.Contains("$(", StringComparison.Ordinal)))
                pending.Enqueue(ResolveProjectPath(Path.GetDirectoryName(project.Path)!, reference));
        }

        return new WorkspaceSolution
        {
            Name = Path.GetFileNameWithoutExtension(fullPath),
            Path = fullPath,
            RootDirectory = Path.GetDirectoryName(fullPath)!,
            Projects = projects
        };
    }

    public async Task<string> ReadTextFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = ResolvePath(path, mustExist: true);
        if (new FileInfo(fullPath).Length > 4 * 1024 * 1024)
            throw new WorkspaceOperationException("Files larger than 4 MB are not opened in the editor.");
        return await File.ReadAllTextAsync(fullPath, cancellationToken);
    }

    private async Task CreateProjectAsync(string template, string name, string root, NewProjectRequest request,
        CancellationToken cancellationToken, params string[] extra)
    {
        var projectDirectory = Path.Combine(root, name);
        var args = new List<string> { "new", template, "-n", name, "-o", projectDirectory, "-f", request.TargetFramework, "--no-restore" };
        if (!request.IncludeSampleContent && template is "blazor") args.Add("--empty");
        args.AddRange(extra);
        await RunDotNetAsync(root, cancellationToken, args.ToArray());
        await AddToSolutionAsync(root, projectDirectory, cancellationToken);
    }

    private async Task CreateHostedWasmAsync(NewProjectRequest request, string root, CancellationToken cancellationToken)
    {
        var clientName = request.ProjectName + ".Client";
        var apiName = request.ProjectName + ".Api";
        await CreateProjectAsync("blazorwasm", clientName, root, request, cancellationToken);
        await CreateProjectAsync("webapi", apiName, root, request, cancellationToken, "--auth", "None", "--use-controllers");
    }

    private async Task CreateCleanArchitectureAsync(NewProjectRequest request, string root, CancellationToken cancellationToken)
    {
        var prefix = request.ProjectName;
        foreach (var layer in new[] { "Domain", "Application", "Infrastructure" })
            await CreateProjectAsync("classlib", $"{prefix}.{layer}", root, request, cancellationToken);
        await CreateProjectAsync("webapi", $"{prefix}.Api", root, request, cancellationToken, "--auth", "None", "--use-controllers");
        await CreateProjectAsync("blazor", $"{prefix}.Client", root, request, cancellationToken, "--auth", request.Authentication, "--interactivity", "Server");
        await CreateProjectAsync("mstest", $"{prefix}.UnitTests", root, request, cancellationToken);
        await CreateProjectAsync("mstest", $"{prefix}.IntegrationTests", root, request, cancellationToken);

        await AddReferenceAsync(root, $"{prefix}.Application", $"{prefix}.Domain", cancellationToken);
        await AddReferenceAsync(root, $"{prefix}.Infrastructure", $"{prefix}.Application", cancellationToken);
        await AddReferenceAsync(root, $"{prefix}.Infrastructure", $"{prefix}.Domain", cancellationToken);
        await AddReferenceAsync(root, $"{prefix}.Api", $"{prefix}.Application", cancellationToken);
        await AddReferenceAsync(root, $"{prefix}.Api", $"{prefix}.Infrastructure", cancellationToken);
        await AddReferenceAsync(root, $"{prefix}.UnitTests", $"{prefix}.Application", cancellationToken);
        await AddReferenceAsync(root, $"{prefix}.IntegrationTests", $"{prefix}.Api", cancellationToken);
    }

    private static async Task AddReferenceAsync(string root, string from, string to, CancellationToken cancellationToken)
    {
        var fromProject = Path.Combine(root, from, from + ".csproj");
        var toProject = Path.Combine(root, to, to + ".csproj");
        await RunDotNetAsync(root, cancellationToken, "add", fromProject, "reference", toProject);
    }

    private static async Task AddToSolutionAsync(string root, string projectDirectory, CancellationToken cancellationToken)
    {
        var solution = Directory.EnumerateFiles(root, "*.sln*", SearchOption.TopDirectoryOnly).Single();
        var project = Directory.EnumerateFiles(projectDirectory, "*.csproj", SearchOption.TopDirectoryOnly).Single();
        await RunDotNetAsync(root, cancellationToken, "sln", solution, "add", project);
    }

    private async Task<List<string>> ReadSolutionProjectsAsync(string solutionPath, CancellationToken cancellationToken)
    {
        var root = Path.GetDirectoryName(solutionPath)!;
        if (Path.GetExtension(solutionPath).Equals(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            await using var stream = File.OpenRead(solutionPath);
            var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken);
            return document.Descendants("Project")
                .Select(e => e.Attribute("Path")?.Value)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => ResolveProjectPath(root, p!)).ToList();
        }

        var text = await File.ReadAllTextAsync(solutionPath, cancellationToken);
        return SlnProjectRegex().Matches(text).Select(m => ResolveProjectPath(root, m.Groups[1].Value)).ToList();
    }

    private async Task<WorkspaceProject> InspectProjectAsync(string projectPath, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(projectPath);
        var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken);
        var root = document.Root ?? throw new WorkspaceOperationException($"'{projectPath}' is not a valid project file.");
        var sdk = root.Attribute("Sdk")?.Value ?? "";
        var tfms = root.Descendants().Where(e => e.Name.LocalName is "TargetFramework" or "TargetFrameworks")
            .SelectMany(e => e.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Where(value => !value.Contains("$(", StringComparison.Ordinal))
            .Distinct().ToList();
        var projectReferences = root.Descendants().Where(e => e.Name.LocalName == "ProjectReference")
            .Select(e => e.Attribute("Include")?.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Cast<string>().ToList();
        var packageReferences = root.Descendants().Where(e => e.Name.LocalName == "PackageReference")
            .Select(e => e.Attribute("Include")?.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Cast<string>().ToList();
        var directory = Path.GetDirectoryName(projectPath)!;

        return new WorkspaceProject
        {
            Name = Path.GetFileNameWithoutExtension(projectPath),
            Path = projectPath,
            ProjectType = DetectProjectType(sdk, root),
            IsRunnable = sdk.Contains("Web", StringComparison.OrdinalIgnoreCase) || root.Descendants().Any(e => e.Name.LocalName == "OutputType" && e.Value is "Exe" or "WinExe"),
            LaunchProfiles = await ReadLaunchProfilesAsync(directory, cancellationToken),
            TargetFrameworks = tfms,
            ProjectReferences = projectReferences,
            PackageReferences = packageReferences,
            Children = EnumerateNodes(directory, cancellationToken)
        };
    }

    private static string DetectProjectType(string sdk, XElement root)
    {
        if (root.Descendants().Any(e => e.Name.LocalName == "UseMaui" && e.Value.Equals("true", StringComparison.OrdinalIgnoreCase))) return ".NET MAUI";
        if (sdk.Contains("BlazorWebAssembly", StringComparison.OrdinalIgnoreCase)) return "Blazor WebAssembly";
        if (sdk.Contains("Razor", StringComparison.OrdinalIgnoreCase)) return "Razor Class Library";
        if (sdk.Contains("Web", StringComparison.OrdinalIgnoreCase))
        {
            if (root.Descendants().Any(e => e.Name.LocalName == "ProjectReference" &&
                (e.Attribute("Include")?.Value.Contains("Client", StringComparison.OrdinalIgnoreCase) ?? false))) return "Blazor Web App";
            return "ASP.NET Core Web";
        }
        if (root.Descendants().Any(e => e.Name.LocalName == "UseWindowsForms" && e.Value.Equals("true", StringComparison.OrdinalIgnoreCase))) return "Windows Forms";
        if (root.Descendants().Any(e => e.Name.LocalName == "IsTestProject" && e.Value.Equals("true", StringComparison.OrdinalIgnoreCase))) return "Test Project";
        return "Class Library";
    }

    private static List<WorkspaceNode> EnumerateNodes(string directory, CancellationToken cancellationToken)
    {
        var result = new List<WorkspaceNode>();
        foreach (var child in Directory.EnumerateFileSystemEntries(directory).OrderBy(Directory.Exists).ThenBy(Path.GetFileName))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(child);
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
            if (Directory.Exists(child) && IgnoredDirectories.Contains(name)) continue;
            result.Add(new WorkspaceNode
            {
                Name = name,
                Path = child,
                IsDirectory = Directory.Exists(child),
                Children = Directory.Exists(child) ? EnumerateNodes(child, cancellationToken) : new()
            });
        }
        return result;
    }

    private static async Task<List<WorkspaceLaunchProfile>> ReadLaunchProfilesAsync(string directory, CancellationToken cancellationToken)
    {
        var file = Path.Combine(directory, "Properties", "launchSettings.json");
        if (!File.Exists(file)) return [];
        try
        {
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(file, cancellationToken), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!document.RootElement.TryGetProperty("profiles", out var profiles)) return [];
            return profiles.EnumerateObject().Where(p => p.Value.TryGetProperty("commandName", out var command) && command.GetString() == "Project")
                .Select(p => new WorkspaceLaunchProfile(p.Name, p.Value.TryGetProperty("applicationUrl", out var url) ? url.GetString() ?? "" : "")).ToList();
        }
        catch (JsonException) { return []; } // A malformed profile does not prevent source inspection.
    }

    private string ResolvePath(string path, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new WorkspaceOperationException("A path is required.");
        var fullPath = Path.GetFullPath(path.Trim().Trim('"'));
        EnsureAllowed(fullPath);
        if (mustExist && !File.Exists(fullPath)) throw new WorkspaceOperationException($"The file '{fullPath}' does not exist.");
        return fullPath;
    }

    private void EnsureAllowed(string path)
    {
        WorkspacePaths.RejectLinks(path);
        if (_allowedRoot is null) return;
        var normalized = EnsureTrailingSeparator(Path.GetFullPath(path));
        if (!normalized.StartsWith(_allowedRoot, StringComparison.OrdinalIgnoreCase))
            throw new WorkspaceOperationException($"Web workspaces must be inside '{DefaultProjectsDirectory}'.");
    }

    private static string ResolveProjectPath(string root, string relative) =>
        Path.GetFullPath(Path.Combine(root, relative.Replace('\\', Path.DirectorySeparatorChar)));

    private static string EnsureTrailingSeparator(string path) => Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;

    private static void ValidateName(string name, string label)
    {
        if (string.IsNullOrWhiteSpace(name) || !IdentifierRegex().IsMatch(name) || name.Length > 100)
            throw new WorkspaceOperationException($"Enter a valid {label} name using letters, numbers, underscores, or dots.");
    }

    private static void ValidateFramework(string framework)
    {
        if (framework is not ("net8.0" or "net9.0" or "net10.0"))
            throw new WorkspaceOperationException("The selected target framework is not supported by this IDE build.");
    }

    private static void ValidateChoice(string value, string[] allowed, string label)
    {
        if (!allowed.Contains(value, StringComparer.Ordinal))
            throw new WorkspaceOperationException($"The selected {label} option is not supported yet.");
    }

    private static Task RunDotNetAsync(string workingDirectory, CancellationToken cancellationToken, params string[] args) =>
        RunProcessAsync(DotNetCommand.Path, workingDirectory, cancellationToken, args);

#pragma warning disable CA1416 // This service is registered only in server and desktop hosts, never WebAssembly.
    private static async Task RunProcessAsync(string fileName, string workingDirectory, CancellationToken cancellationToken, params string[] args)
    {
        var start = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) output.AppendLine(e.Data); };
        try
        {
            if (!process.Start()) throw new WorkspaceOperationException($"Could not start {fileName}.");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        if (process.ExitCode != 0)
            throw new WorkspaceOperationException($"{fileName} exited with code {process.ExitCode}.", output.ToString().Trim());
    }
#pragma warning restore CA1416

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_.-]*$")]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex("Project\\([^\\r\\n]+?\\)\\s*=\\s*\"[^\"]+\",\\s*\"([^\"]+\\.csproj)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SlnProjectRegex();
}
