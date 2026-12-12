using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace BlazorStudio.Core;

public partial class WorkspacePane
{
    bool outputAbove, outputCollapsed = true;
    [Parameter, EditorRequired] public WorkspaceSolution Solution { get; set; } = default!;
    [Parameter] public string? RequestedPath { get; set; }
    [Parameter] public int OpenRequestId { get; set; }
    private sealed class SourceDocument(WorkspaceDocument snapshot)
    {
        public WorkspaceDocument Snapshot { get; set; } = snapshot;
        public string Text { get; set; } = snapshot.Text;
        public string Id { get; } = "workspace-" + Guid.NewGuid().ToString("N");
        public bool Dirty => Text != Snapshot.Text;
        public bool Conflict { get; set; }
        public NativeRazorDocument? Design { get; set; }
        public NativeDesignStyles Styles { get; } = new();
        public bool StylesRestored { get; set; }
        public string StyleNotice { get; set; } = "";
    }
    readonly List<SourceDocument> documents = [];
    readonly List<WorkspaceLog> logs = [];
    readonly System.Collections.Concurrent.ConcurrentQueue<WorkspaceLog> pendingLogs = new();
    IReadOnlyList<WorkspaceDiagnostic> diagnostics = [];
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? operation;
    Task? logPump;
    Task? operationTask;
    IDisposable? closeRegistration;
    bool? reportedDirty;
    string? activePath;
    SourceDocument? Active => documents.FirstOrDefault(d => d.Snapshot.Path == activePath);
    CodeEditor? editor;
    string projectPath = "", configuration = "Debug", framework = "", profile = "", message = "Edit source, build, and preview your existing application.";
    string previewPath = "/", previewBase = "";
    string? previewAddress;
    int previewVersion, lastOpenRequest = -1;
    bool busy, failed, preview, disposed, approvedClose;
    WorkspaceDocument? diskVersion;
    TaskCompletionSource<bool>? closeDecision;
    List<SourceDocument> closingDocuments = [];
    WorkspaceProject? SelectedProject => Solution.Projects.FirstOrDefault(p => p.Path == projectPath);

    protected override void OnInitialized()
    {
        closeRegistration = CloseGuard.Register(TryCloseAsync);
        Execution.Changed += ExecutionChanged;
        logPump = PumpLogsAsync();
    }
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (approvedClose) return;
        var dirty = documents.Any(d => d.Dirty);
        if (reportedDirty == dirty) return;
        reportedDirty = dirty;
        await JS.InvokeVoidAsync("blazorStudio.setWorkspaceDirty", dirty);
    }
    protected override async Task OnParametersSetAsync()
    {
        if (projectPath.Length == 0)
        {
            projectPath = Solution.Projects.FirstOrDefault(p => p.IsRunnable && p.ProjectType == "Blazor Web App")?.Path
                ?? Solution.Projects.FirstOrDefault(p => p.IsRunnable)?.Path ?? "";
            SelectDefaultProfile();
        }
        if (lastOpenRequest == OpenRequestId) return;
        lastOpenRequest = OpenRequestId;
        if (RequestedAction is not null) await HandleFileRequestAsync(RequestedAction);
        else if (RequestedPath is not null) await OpenFileAsync(RequestedPath);
    }
    void ProjectChanged(ChangeEventArgs e) { projectPath = e.Value?.ToString() ?? ""; framework = ""; SelectDefaultProfile(); }
    void SelectDefaultProfile()
    {
        profile = SelectedProject?.LaunchProfiles.FirstOrDefault(p => p.Name.Equals("http", StringComparison.OrdinalIgnoreCase))?.Name ?? SelectedProject?.LaunchProfiles.FirstOrDefault()?.Name ?? "";
        if (SelectedProject is { } project && framework.Length == 0)
            framework = ExtensionDesigners.Select(provider => provider.PreferredFramework(project)).FirstOrDefault(value => value is not null) ?? "";
    }

    async Task OpenFileAsync(string path)
    {
        var request = ++fileOpenSequence;
        try
        {
            var document = documents.FirstOrDefault(d => d.Snapshot.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (document is null)
            {
                var snapshot = await Workspace.OpenDocumentAsync(Solution, path, lifetime.Token);
                document = documents.FirstOrDefault(d => d.Snapshot.Path.Equals(snapshot.Path, StringComparison.OrdinalIgnoreCase));
                if (document is null) { document = new(snapshot); documents.Add(document); }
            }
            if (request != fileOpenSequence || disposed) return;
            activePath = document.Snapshot.Path; preview = false; failed = false;
            message = "Editing " + document.Snapshot.Name;
            var route = WorkspaceRoutes.Read(document.Text).FirstOrDefault();
            if (route is not null) previewPath = route;
            if (CanDesignActive) await ShowDesignAsync();
            else design = false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Fail("Open failed: " + ex.Message); }
    }
    void SourceChanged(SourceDocument document, string text)
    {
        var wasDirty = document.Dirty;
        document.Text = text;
        if (document.Design?.Text != text) document.Design = null;
        if (Active == document && nativeDocument?.Text != text) nativeDocument = null;
        if (wasDirty != document.Dirty) _ = InvokeAsync(StateHasChanged);
    }
    public async Task<bool> SaveActiveAsync() => Active is null || await SaveDocumentAsync(Active);
    public async Task<bool> SaveAllAsync()
    {
        var dirty = documents.Where(d => d.Dirty).ToList();
        if (dirty.Count == 0) return true;
        try
        {
            var saved = await Workspace.ApplyFileChangesAsync(Solution, dirty.Select(d => new WorkspaceFileChange(d.Snapshot, d.Snapshot.Path, d.Text)).ToArray(), lifetime.Token);
            foreach (var snapshot in saved) { var document = dirty.Single(d => d.Snapshot.Path == snapshot.Path); document.Snapshot = snapshot; document.Conflict = false; }
            failed = false; message = $"Saved {saved.Count} project files."; return true;
        }
        catch (WorkspaceDocumentConflictException ex) { foreach (var document in dirty) document.Conflict = true; Fail(ex.Message); return false; }
        catch (Exception ex) when (ex is not OperationCanceledException) { Fail("Save failed: " + ex.Message); return false; }
    }
    async Task<bool> SaveDocumentAsync(SourceDocument document)
    {
        try
        {
            document.Snapshot = await Workspace.SaveDocumentAsync(Solution, document.Snapshot, document.Text, lifetime.Token);
            document.Conflict = false; failed = false; message = "Saved " + document.Snapshot.Name;
            return true;
        }
        catch (WorkspaceDocumentConflictException ex) { document.Conflict = true; Fail(ex.Message); return false; }
        catch (Exception ex) when (ex is not OperationCanceledException) { Fail("Save failed: " + ex.Message); return false; }
        finally { await InvokeAsync(StateHasChanged); }
    }
    async Task ReviewDiskAsync()
    {
        if (Active is null) return;
        try { diskVersion = await Workspace.OpenDocumentAsync(Solution, Active.Snapshot.Path, lifetime.Token); }
        catch (Exception ex) { Fail("Could not read disk version: " + ex.Message); }
    }
    async Task ReloadDiskVersion()
    {
        if (Active is null || diskVersion is null) return;
        Active.Snapshot = diskVersion; Active.Text = diskVersion.Text; Active.Conflict = false; diskVersion = null;
        failed = false; message = "Reloaded the current disk version.";
        nativeDocument = null;
        if (design) await ShowDesignAsync();
    }

    public async Task<bool> TryCloseAsync()
    {
        operation?.Cancel();
        if (operationTask is not null) await operationTask;
        if (!await ConfirmCloseAsync(documents.Where(d => d.Dirty).ToList())) return false;
        await Execution.StopAsync();
        approvedClose = true;
        await JS.InvokeVoidAsync("blazorStudio.setWorkspaceDirty", false);
        return true;
    }
    async Task<bool> ConfirmCloseAsync(List<SourceDocument> dirty)
    {
        if (dirty.Count == 0) return true;
        if (closeDecision is not null) return false;
        closingDocuments = dirty;
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        closeDecision = decision;
        await InvokeAsync(StateHasChanged);
        return await decision.Task;
    }
    void FinishClose(bool value) { var pending = closeDecision; closeDecision = null; closingDocuments = []; pending?.TrySetResult(value); }
    async Task SaveBeforeCloseAsync()
    {
        foreach (var document in closingDocuments) if (!await SaveDocumentAsync(document)) { FinishClose(false); return; }
        FinishClose(true);
    }
    async Task CloseDocumentAsync(SourceDocument document)
    {
        if (!await ConfirmCloseAsync(document.Dirty ? [document] : [])) return;
        documents.Remove(document);
        if (activePath == document.Snapshot.Path)
        {
            if (documents.LastOrDefault() is { } next) await ActivateAsync(next);
            else { activePath = null; nativeDocument = null; design = false; }
        }
    }

    public Task BuildAsync() => BeginOperation(false);
    public Task RunAsync() => BeginOperation(true);
    Task BeginOperation(bool run) => busy ? Task.CompletedTask : operationTask = BuildOrRunAsync(run);
    async Task BuildOrRunAsync(bool run)
    {
        if (busy || !Execution.Available) return;
        if (run && SelectedProject?.IsRunnable != true) { Fail("Select an application project to run."); return; }
        busy = true; failed = false;
        // Keep the canvas spacious until a build actually has output to show.
        outputCollapsed = false;
        operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        try
        {
            if (!await SaveAllAsync()) return;
            ClearOutput();
            await Execution.StopAsync(projectPath.Length == 0 ? null : projectPath);
            message = "Building " + (SelectedProject?.Name ?? Solution.Name) + "…";
            await InvokeAsync(StateHasChanged);
            var result = await Execution.BuildAsync(Solution, projectPath.Length == 0 ? null : projectPath, configuration, framework, QueueLog, operation.Token);
            diagnostics = result.Diagnostics;
            if (result.ExitCode != 0) { Fail("Build failed. Select a diagnostic to open its source location."); return; }
            message = "Build succeeded.";
            if (run)
            {
                await Execution.StartAsync(Solution, new(projectPath, profile, configuration, framework), QueueLog, operation.Token);
                message = "Application started. Watch output for its local address.";
                preview = true;
            }
        }
        catch (OperationCanceledException) { message = "Build cancelled. Source edits remain saved."; }
        catch (Exception ex) { Fail("Workspace operation failed: " + ex.Message); }
        finally { busy = false; operation.Dispose(); operation = null; if (!disposed) await InvokeAsync(StateHasChanged); }
    }
    public async Task StopAsync() { await Execution.StopAsync(); previewAddress = null; message = "Applications stopped."; await InvokeAsync(StateHasChanged); }
    void ExecutionChanged() => _ = InvokeAsync(() =>
    {
        if (!Execution.Running.Any(r => !r.HasExited && r.Url == previewBase)) previewBase = Execution.Running.FirstOrDefault(r => !r.HasExited && r.Url is not null)?.Url ?? "";
        StateHasChanged();
    });
    void ShowPreview()
    {
        try { previewAddress = WorkspaceRoutes.PreviewAddress(previewBase, previewPath); previewVersion++; failed = false; }
        catch (Exception ex) { Fail(ex.Message); }
    }
    async Task OpenBrowserAsync()
    {
        try { await Execution.OpenBrowserAsync(WorkspaceRoutes.PreviewAddress(previewBase, previewPath)); }
        catch (Exception ex) { Fail(ex.Message); }
    }
    async Task OpenDiagnosticAsync(WorkspaceDiagnostic diagnostic)
    {
        await OpenFileAsync(diagnostic.File); ShowCode(); await InvokeAsync(StateHasChanged);
        await Task.Delay(50, lifetime.Token);
        if (Active?.Snapshot.Path.Equals(diagnostic.File, StringComparison.OrdinalIgnoreCase) == true && editor is not null)
            await editor.RevealLineAsync(diagnostic.Line, diagnostic.Column);
    }
    void Fail(string text) { failed = true; message = text; }
    void ClearOutput() { logs.Clear(); diagnostics = []; while (pendingLogs.TryDequeue(out _)) { } }
    void QueueLog(WorkspaceLog line)
    {
        pendingLogs.Enqueue(line);
        while (pendingLogs.Count > 4000) pendingLogs.TryDequeue(out _);
    }
    async Task PumpLogsAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token))
            {
                if (pendingLogs.IsEmpty) continue;
                await InvokeAsync(() =>
                {
                    for (var count = 0; count < 300 && pendingLogs.TryDequeue(out var line); count++) logs.Add(line with { Text = line.Text.Length > 12000 ? line.Text[..12000] + "…" : line.Text });
                    if (logs.Count > 2000) logs.RemoveRange(0, logs.Count - 2000);
                    StateHasChanged();
                });
            }
        }
        catch (OperationCanceledException) { }
    }
    static string Language(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    { ".cs" => "csharp", ".razor" or ".cshtml" => "razor", ".css" or ".scss" => "css", ".js" or ".ts" => "javascript", ".json" => "json", ".xml" or ".xaml" or ".csproj" or ".slnx" or ".props" or ".targets" or ".resx" or ".svg" => "xml", ".html" => "html", ".md" => "markdown", _ => "plaintext" };

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        closeRegistration?.Dispose();
        Execution.Changed -= ExecutionChanged;
        lifetime.Cancel(); operation?.Cancel(); closeDecision?.TrySetResult(false);
        if (operationTask is not null) await operationTask;
        await Execution.StopAsync();
        if (logPump is not null) await logPump;
        lifetime.Dispose();
    }
}
