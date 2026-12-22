using System.Diagnostics;
using System.Text.RegularExpressions;

namespace BlazorStudio.Core.Services;

public sealed record WorkspaceLog(string Text, bool IsError = false);
public sealed record WorkspaceDiagnostic(string File, int Line, int Column, string Severity, string Code, string Message);
public sealed record WorkspaceBuildResult(int ExitCode, IReadOnlyList<WorkspaceDiagnostic> Diagnostics);
public sealed record WorkspaceRunRequest(string ProjectPath, string Profile, string Configuration = "Debug", string Framework = "");
public sealed record WorkspaceRunningProject(string ProjectPath, string Profile, string? Url, bool HasExited, int? ExitCode);

public interface IWorkspaceExecution : IAsyncDisposable
{
    bool Available { get; }
    IReadOnlyList<WorkspaceRunningProject> Running { get; }
    event Action? Changed;
    Task<WorkspaceBuildResult> BuildAsync(WorkspaceSolution solution, string? projectPath, string configuration, string framework, Action<WorkspaceLog> output, CancellationToken cancellationToken);
    Task StartAsync(WorkspaceSolution solution, WorkspaceRunRequest request, Action<WorkspaceLog> output, CancellationToken cancellationToken);
    Task StopAsync(string? projectPath = null);
    Task OpenBrowserAsync(string url);
}

public sealed class UnavailableWorkspaceExecution : IWorkspaceExecution
{
    public bool Available => false;
    public IReadOnlyList<WorkspaceRunningProject> Running => [];
    public event Action? Changed { add { } remove { } }
    private static Exception Disabled() => new WorkspaceOperationException("Use the desktop host to build or run a trusted solution.");
    public Task<WorkspaceBuildResult> BuildAsync(WorkspaceSolution s, string? p, string c, string f, Action<WorkspaceLog> o, CancellationToken t) => Task.FromException<WorkspaceBuildResult>(Disabled());
    public Task StartAsync(WorkspaceSolution s, WorkspaceRunRequest r, Action<WorkspaceLog> o, CancellationToken t) => Task.FromException(Disabled());
    public Task StopAsync(string? projectPath = null) => Task.CompletedTask;
    public Task OpenBrowserAsync(string url) => Task.FromException(Disabled());
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Owns only the SDK processes started by this IDE. Opening a solution never executes it.</summary>
#pragma warning disable CA1416 // Registered by the trusted desktop host, never browser/WASM execution.
public sealed partial class DotNetWorkspaceExecution : IWorkspaceExecution
{
    private readonly IReadOnlyList<IWorkspaceRunCommand> runCommands;
    public DotNetWorkspaceExecution() : this([]) { }
    public DotNetWorkspaceExecution(IEnumerable<IWorkspaceRunCommand> runCommands) => this.runCommands = runCommands.ToArray();
    private sealed class RunningProcess(Process process, WorkspaceRunRequest request)
    {
        public Process Process { get; } = process;
        public WorkspaceRunRequest Request { get; } = request;
        public string? Url { get; set; }
    }
    private readonly List<RunningProcess> processes = [];
    private readonly object gate = new();
    public bool Available => true;
    public event Action? Changed;
    public IReadOnlyList<WorkspaceRunningProject> Running
    {
        get
        {
            lock (gate) return processes.Select(p => new WorkspaceRunningProject(p.Request.ProjectPath, p.Request.Profile,
                p.Url, p.Process.HasExited, p.Process.HasExited ? p.Process.ExitCode : null)).ToList();
        }
    }

    public async Task<WorkspaceBuildResult> BuildAsync(WorkspaceSolution solution, string? projectPath, string configuration,
        string framework, Action<WorkspaceLog> output, CancellationToken cancellationToken)
    {
        ValidateConfiguration(configuration);
        var target = projectPath is null ? solution.Path : WorkspacePaths.Project(solution, projectPath);
        WorkspacePaths.RejectLinks(target);
        var args = new List<string> { "build", target, "--configuration", configuration, "--nologo" };
        AddFramework(solution, projectPath, framework, args);
        var diagnostics = new List<WorkspaceDiagnostic>();
        using var process = NewProcess(Path.GetDirectoryName(target)!, args);
        void Line(string? text, bool error)
        {
            if (text is null) return;
            output(new(text, error));
            var diagnostic = ParseDiagnostic(text, Path.GetDirectoryName(target)!);
            if (diagnostic is not null) lock (diagnostics) { if (diagnostics.Count < 2000 && !diagnostics.Contains(diagnostic)) diagnostics.Add(diagnostic); }
        }
        process.OutputDataReceived += (_, e) => Line(e.Data, false);
        process.ErrorDataReceived += (_, e) => Line(e.Data, true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
            await process.WaitForExitAsync(timeout.Token);
            process.WaitForExit(); // Drain final diagnostics before returning the result.
            return new(process.ExitCode, diagnostics.ToList());
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            if (!cancellationToken.IsCancellationRequested) throw new WorkspaceOperationException("The build exceeded five minutes and was stopped.");
            throw;
        }
    }

    public async Task StartAsync(WorkspaceSolution solution, WorkspaceRunRequest request, Action<WorkspaceLog> output, CancellationToken cancellationToken)
    {
        ValidateConfiguration(request.Configuration);
        var path = WorkspacePaths.Project(solution, request.ProjectPath);
        var project = solution.Projects.Single(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (!project.IsRunnable) throw new WorkspaceOperationException("Select a runnable application project.");
        if (request.Profile.Length > 0 && !project.LaunchProfiles.Any(p => p.Name == request.Profile))
            throw new WorkspaceOperationException("Select a launch profile declared by this project.");
        cancellationToken.ThrowIfCancellationRequested();
        await StopAsync(path);
        var args = new List<string> { "run", "--project", path, "--no-build", "--no-restore", "--configuration", request.Configuration };
        AddFramework(solution, path, request.Framework, args);
        if (request.Profile.Length == 0) args.Add("--no-launch-profile");
        else { args.Add("--launch-profile"); args.Add(request.Profile); }
        var extensionArgs = runCommands.Select(command => command.CreateArguments(project, request)).FirstOrDefault(value => value is not null);
        if (extensionArgs is not null) args = extensionArgs.ToList();
        var process = NewProcess(Path.GetDirectoryName(path)!, args);
        var running = new RunningProcess(process, request);
        void Line(string? text, bool error)
        {
            if (text is null) return;
            output(new(text, error));
            var match = ListeningRegex().Match(text);
            if (match.Success && LocalPreviewUrl(match.Groups[1].Value) is { } url)
            {
                lock (gate) running.Url = url;
                Changed?.Invoke();
            }
        }
        process.OutputDataReceived += (_, e) => Line(e.Data, false);
        process.ErrorDataReceived += (_, e) => Line(e.Data, true);
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => Changed?.Invoke();
        try
        {
            process.Start();
            lock (gate) processes.Add(running);
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
        }
        catch { lock (gate) processes.Remove(running); process.Dispose(); throw; }
        Changed?.Invoke();
    }

    public async Task StopAsync(string? projectPath = null)
    {
        List<RunningProcess> owned;
        lock (gate)
        {
            owned = processes.Where(p => projectPath is null || p.Request.ProjectPath.Equals(projectPath, StringComparison.OrdinalIgnoreCase)).ToList();
            processes.RemoveAll(p => owned.Contains(p));
        }
        foreach (var item in owned)
        {
            try { if (!item.Process.HasExited) item.Process.Kill(entireProcessTree: true); await item.Process.WaitForExitAsync(); }
            finally { item.Process.Dispose(); }
        }
        Changed?.Invoke();
    }

    public Task OpenBrowserAsync(string url)
    {
        var local = LocalPreviewUrl(url) ?? throw new WorkspaceOperationException("Preview requires a local HTTP or HTTPS address.");
        Process.Start(new ProcessStartInfo(local) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    public static string? LocalPreviewUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0) return null;
        if (uri.Host is "0.0.0.0" or "[::]" or "::") uri = new UriBuilder(uri) { Host = "localhost" }.Uri;
        return uri.IsLoopback ? uri.AbsoluteUri : null;
    }

    public static WorkspaceDiagnostic? ParseDiagnostic(string text, string workingDirectory)
    {
        var match = DiagnosticRegex().Match(text);
        if (!match.Success) return null;
        if (!int.TryParse(match.Groups[2].Value, out var line) ||
            (match.Groups[3].Success && !int.TryParse(match.Groups[3].Value, out _))) return null;
        try
        {
            var path = Path.GetFullPath(match.Groups[1].Value.Trim(), workingDirectory);
            return new(path, Math.Max(1, line), match.Groups[3].Success ? Math.Max(1, int.Parse(match.Groups[3].Value)) : 1,
                match.Groups[4].Value.ToLowerInvariant(), match.Groups[5].Value, match.Groups[6].Value);
        }
        catch (ArgumentException) { return null; }
    }

    private static Process NewProcess(string directory, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(DotNetCommand.Path) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["DOTNET_NOLOGO"] = "1";
        return new() { StartInfo = start };
    }
    private static void ValidateConfiguration(string value)
    {
        if (value is not ("Debug" or "Release")) throw new WorkspaceOperationException("Choose Debug or Release configuration.");
    }
    private static void AddFramework(WorkspaceSolution solution, string? projectPath, string framework, List<string> args)
    {
        if (framework.Length == 0) return;
        if (projectPath is null || !solution.Projects.Single(p => p.Path.Equals(projectPath, StringComparison.OrdinalIgnoreCase)).TargetFrameworks.Contains(framework))
            throw new WorkspaceOperationException("Choose a framework declared by the selected project.");
        args.Add("--framework"); args.Add(framework);
    }
    public async ValueTask DisposeAsync() => await StopAsync();

    [GeneratedRegex(@"Now listening on:\s*(https?://\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex ListeningRegex();
    [GeneratedRegex(@"^(.+?)\((\d+)(?:,(\d+))?(?:,[\d,]+)?\):\s*(error|warning)\s+([A-Za-z]+\d+):\s*(.*?)(?:\s+\[[^\]]+\])?$", RegexOptions.IgnoreCase)]
    private static partial Regex DiagnosticRegex();
}
#pragma warning restore CA1416
