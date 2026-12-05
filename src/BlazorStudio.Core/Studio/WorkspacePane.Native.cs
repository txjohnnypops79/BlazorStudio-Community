using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components;

namespace BlazorStudio.Core;

public partial class WorkspacePane
{
    [Parameter] public WorkspaceFileRequest? RequestedAction { get; set; }
    [Parameter] public EventCallback FilesChanged { get; set; }
    NativeRazorDocument? nativeDocument;
    string designHtml = "";
    bool design;
    int fileOpenSequence, designSequence;
    int revealLine, revealRequest;
    static string FileActionTitle(WorkspaceFileAction action) => action switch { WorkspaceFileAction.AddPage => "Add Blazor page", WorkspaceFileAction.AddComponent => "Add Blazor component", WorkspaceFileAction.Rename => "Rename component", WorkspaceFileAction.Delete => "Delete component files", _ => action.ToString() };
    string? fileName, fileRoute;
    bool addCss = true, fileOperation;
    WorkspaceFileRequest? fileDialog;
    List<WorkspaceDocument> fileFamily = [];
    string fileError = "";

    async Task ShowDesignAsync()
    {
        if (ActiveExtensionDesigner is not null) { designSequence++; nativeDocument = null; design = true; preview = false; message = "Designing " + Active!.Snapshot.Name; return; }
        if (Active is not { } active || !active.Snapshot.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)) return;
        var request = ++designSequence;
        var text = active.Text;
        try
        {
            var model = active.Design is { } cached && cached.Text == text ? cached : await NativeRazorDocument.OpenAsync(text, active.Snapshot.Path, lifetime.Token);
            await RestoreStylesAsync(active);
            try { var registrations = await CustomComponentRegistrations.LoadAsync(Solution, Workspace, active.Snapshot.Path, model, lifetime.Token); model.SetComponents(registrations.Registry); }
            catch (Exception ex) when (ex is not OperationCanceledException) { model.SetComponents(new()); model.Notices.Add("Component registry unavailable; source is preserved: " + ex.Message); }
            var html = await NativeRazorPresentation.BuildAsync(model, Solution, Workspace, active.Styles, lifetime.Token);
            if (request != designSequence || Active != active || active.Text != text || disposed) return;
            active.Design = model; nativeDocument = model; designHtml = html;
            design = true; preview = false;
            message = "Designing " + active.Snapshot.Name + ". Static HTML and registered components are editable; component execution stays in application Preview.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { design = false; Fail("Design unavailable: " + ex.Message); }
    }
    async Task RefreshDesignViewAsync()
    {
        if (nativeDocument is not { } model || Active is not { } active) return;
        var request = ++designSequence;
        var html = await NativeRazorPresentation.BuildAsync(model, Solution, Workspace, active.Styles, lifetime.Token);
        if (!disposed && request == designSequence && Active == active && nativeDocument == model) designHtml = html;
    }
    void ShowCode() { designSequence++; design = false; preview = false; }
    void ShowPreviewMode() { designSequence++; preview = true; }
    async Task ActivateAsync(SourceDocument document)
    {
        activePath = document.Snapshot.Path; preview = false;
        if (CanDesignActive) await ShowDesignAsync(); else design = false;
    }
    async Task NativeChangedAsync(NativeRazorEdit edit)
    {
        var document = documents.FirstOrDefault(d => d.Snapshot.Path == edit.Path);
        if (document is null) throw new WorkspaceOperationException("This file was closed before the edit completed.");
        if (document.Text != edit.Before) { document.Design = null; throw new WorkspaceOperationException("Source changed during visual editing. Your newer source was preserved; reopen Design."); }
        SourceChanged(document, edit.After);
        if (Active != document || nativeDocument?.Path != edit.Path) return;
        var model = nativeDocument;
        var html = await NativeRazorPresentation.BuildAsync(model, Solution, Workspace, document.Styles, lifetime.Token);
        if (Active == document && nativeDocument == model) designHtml = html;
    }
    async Task SaveActiveRequestedAsync() { await SaveAllAsync(); }
    Task OpenNativeCodeAsync(int offset)
    {
        var line = Active?.Text[..Math.Min(offset, Active.Text.Length)].Count(c => c == '\n') + 1 ?? 1;
        revealLine = line; revealRequest++; ShowCode(); return InvokeAsync(StateHasChanged);
    }
    Task OpenNativeHandlerAsync((string Id, string? Name) request) => OpenEventHandlerAsync(request.Id, request.Name);
    Task OpenComponentHandlerAsync((string Id, string Event, string? Name) request) => OpenEventHandlerAsync(request.Id, request.Name, request.Event);
    async Task OpenEventHandlerAsync(string id, string? name, string? eventName = null)
    {
        if (nativeDocument is null || Active is not { } active) return;
        try
        {
            var path = active.Snapshot.Path + ".cs";
            var behind = documents.FirstOrDefault(d => d.Snapshot.Path == path);
            if (behind is null && File.Exists(path)) { behind = new(await Workspace.OpenDocumentAsync(Solution, path, lifetime.Token)); documents.Add(behind); }
            var razorBefore = active.Text; var codeBefore = behind?.Text;
            var requestedName = string.IsNullOrWhiteSpace(name) ? null : name;
            var bindingName = eventName ?? NativeRazorEvents.DefaultEvent(nativeDocument.Find(id)) ?? "@onclick";
            var handler = eventName is null ? NativeRazorEvents.EnsureDefaultHandler(nativeDocument, id, behind?.Text, requestedName) : NativeRazorEvents.EnsureComponentHandler(nativeDocument, id, behind?.Text, eventName, requestedName);
            // User code is outside visual history: undoing a binding never deletes its method.
            var updated = handler.RazorText == nativeDocument.Text ? nativeDocument : await NativeRazorDocument.OpenAsync(handler.RazorText, active.Snapshot.Path, nativeDocument.Components, lifetime.Token);
            if (updated.Attribute(updated.Find(id), bindingName).Length == 0)
            {
                if (eventName is null) await updated.SetAttributeAsync(id, bindingName, handler.Name);
                else await updated.SetComponentEventAsync(id, eventName, handler.Name);
            }
            if (active.Text != razorBefore || behind?.Text != codeBefore) throw new WorkspaceOperationException("Source changed while preparing the handler. Your newer edits remain open; retry the event assignment.");
            active.Text = updated.Text;
            active.Design = updated;
            if (behind is not null && handler.CodeBehindText is not null) behind.Text = handler.CodeBehindText;
            if (Active != active) return;
            nativeDocument = updated;
            if (behind is not null && handler.InCodeBehind) activePath = behind.Snapshot.Path;
            ShowCode(); message = "Handler: " + handler.Name + ". C# is preserved on control deletion. Live events require an interactive render mode on this page or its router.";
            revealLine = handler.Line; revealRequest++;
            await InvokeAsync(StateHasChanged);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Fail("Handler: " + ex.Message); }
    }
    async Task HandleFileRequestAsync(WorkspaceFileRequest request)
    {
        if (busy || fileOperation) { Fail("Wait for the current operation to finish."); return; }
        try
        {
            if (request.Action is WorkspaceFileAction.Design or WorkspaceFileAction.Source or WorkspaceFileAction.CodeBehind)
            {
                var path = request.Path;
                if (request.Action == WorkspaceFileAction.CodeBehind)
                {
                    if (File.Exists(path + ".cs")) path += ".cs";
                    else { await OpenFileAsync(path); ShowCode(); message = "No separate code-behind file was found. The original source remains available in Code."; return; }
                }
                await OpenFileAsync(path);
                if (request.Action != WorkspaceFileAction.Design) ShowCode();
                return;
            }
            if (request.Action is WorkspaceFileAction.AddPage or WorkspaceFileAction.AddComponent && documents.Any(d => d.Dirty)) throw new WorkspaceOperationException("Save your open source edits before adding a component, so name and route checks use the current project.");
            fileDialog = request; fileName = "NewPage"; fileRoute = "/new-page"; fileError = ""; fileFamily = [];
            if (request.Action is WorkspaceFileAction.Rename or WorkspaceFileAction.Delete)
            {
                if (!request.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)) throw new WorkspaceOperationException("Rename/delete currently supports Razor file families only.");
                var familyPaths = new[] { request.Path, request.Path + ".cs", request.Path + ".css", Path.ChangeExtension(request.Path, ".Designer.cs") }.Where(File.Exists).ToArray();
                if (documents.Any(d => familyPaths.Contains(d.Snapshot.Path, StringComparer.OrdinalIgnoreCase) && d.Dirty))
                    throw new WorkspaceOperationException("Save or close the edited files in this component before renaming or deleting it.");
                foreach (var path in familyPaths) fileFamily.Add(await Workspace.OpenDocumentAsync(Solution, path, lifetime.Token));
                fileName = Path.GetFileNameWithoutExtension(request.Path);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { fileDialog = null; Fail(ex.Message); }
    }
    async Task ConfirmFileOperationAsync()
    {
        if (fileDialog is not { } request || fileOperation) return;
        fileOperation = true; fileError = "";
        try
        {
            IReadOnlyList<WorkspaceFileChange> changes;
            string? open = null;
            if (request.Action is WorkspaceFileAction.AddPage or WorkspaceFileAction.AddComponent)
            {
                var folder = Directory.Exists(request.Path) ? request.Path : Path.GetDirectoryName(request.Path)!;
                changes = await NativeRazorFiles.CreateAsync(Solution, request.ProjectPath, folder, fileName ?? "", request.Action == WorkspaceFileAction.AddPage ? fileRoute : null, addCss, lifetime.Token);
                open = changes[0].Destination;
            }
            else if (request.Action == WorkspaceFileAction.Delete) changes = fileFamily.Select(f => new WorkspaceFileChange(f, null, "")).ToArray();
            else
            {
                if (!NativeRazorFiles.ValidName(fileName ?? "")) throw new WorkspaceOperationException("Use a valid uppercase C# component name.");
                var oldName = Path.GetFileNameWithoutExtension(request.Path);
                if (fileName == oldName) { fileDialog = null; return; }
                var project = Solution.Projects.Single(p => p.Path == request.ProjectPath);
                if (NativeRazorFiles.Flatten(project.Children).Any(n => !n.IsDirectory && n.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) && Path.GetFileNameWithoutExtension(n.Path).Equals(fileName, StringComparison.OrdinalIgnoreCase))) throw new WorkspaceOperationException("That component name already exists.");
                if (fileFamily.Any(f => f.Path.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase))) throw new WorkspaceOperationException("This component has generated designer C#. Rename it in source until its generated contract is supported.");
                var target = Path.Combine(Path.GetDirectoryName(request.Path)!, fileName + ".razor");
                changes = fileFamily.Select(f => new WorkspaceFileChange(f, target + f.Path[request.Path.Length..], f.Path.EndsWith(".razor.cs", StringComparison.OrdinalIgnoreCase) ? NativeRazorFiles.RenamePartial(f.Text, oldName, fileName!) : f.Text)).ToArray();
                open = target;
            }
            await Workspace.ApplyFileChangesAsync(Solution, changes, lifetime.Token);
            foreach (var file in fileFamily) documents.RemoveAll(d => d.Snapshot.Path == file.Path);
            fileDialog = null; nativeDocument = null;
            await FilesChanged.InvokeAsync();
            if (open is not null) await OpenFileAsync(open);
            else if (Active is null) { activePath = documents.FirstOrDefault()?.Snapshot.Path; design = false; }
            message = request.Action == WorkspaceFileAction.Rename ? "Renamed component files. Cross-file component references and CSS class names are not rewritten; build to find references needing updates." : "Project files updated.";
            failed = false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { fileError = ex.Message; }
        finally { fileOperation = false; }
    }
}
