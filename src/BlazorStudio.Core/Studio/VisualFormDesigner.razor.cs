using System.Runtime.CompilerServices;
using System.Text.Json;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace BlazorStudio.Core;

/// <summary>
/// Edits the supplied document in place and notifies the host after validated changes.
/// It never opens project files, starts projects, compiles page code, or executes document scripts.
/// </summary>
public partial class VisualFormDesigner : ComponentBase, IAsyncDisposable
{
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Parameter, EditorRequired] public PageDocument Document { get; set; } = default!;
    [Parameter] public EventCallback<PageDocument> DocumentChanged { get; set; }
    [Parameter] public EventCallback<FsControl?> SelectionChanged { get; set; }
    [Parameter] public EventCallback<PageDocument> SaveRequested { get; set; }
    [Parameter] public bool ReadOnly { get; set; }
    /// <summary>Restricts creation/duplication, including composite children. Existing controls are preserved.</summary>
    [Parameter] public IReadOnlyCollection<ControlKind>? AllowedControlTypes { get; set; }
    [Parameter] public VisualDesignerOptions Options { get; set; } = new();

    // Optional IDE integration. A standalone host does not need any of these slots/callbacks.
    [Parameter] public RenderFragment? HeaderContent { get; set; }
    [Parameter] public RenderFragment? ToolboxHeaderContent { get; set; }
    [Parameter] public RenderFragment? ToolboxDivider { get; set; }
    [Parameter] public RenderFragment? ToolbarLeadingContent { get; set; }
    [Parameter] public RenderFragment? ToolbarContent { get; set; }
    [Parameter] public RenderFragment? EditorContent { get; set; }
    [Parameter] public RenderFragment? FooterContent { get; set; }
    [Parameter] public RenderFragment? PreviewContent { get; set; }
    [Parameter] public RenderFragment<ControlRenamePreview>? RefactorPreviewContent { get; set; }
    [Parameter] public EventCallback<string> EditHandlerRequested { get; set; }
    [Parameter] public EventCallback<string> PageRequested { get; set; }
    [Parameter] public EventCallback RunRequested { get; set; }
    [Parameter] public EventCallback<string> StatusChanged { get; set; }

    private readonly string instanceId = "vfd-" + Guid.NewGuid().ToString("N");
    private readonly ConditionalWeakTable<PageDocument, DesignerCommands> histories = new();
    private readonly PageDocument empty = PageDocument.CreateEmpty();
    private static readonly string[] Handles = ["nw", "n", "ne", "e", "se", "s", "sw", "w"];
    private PageDocument P => Document ?? empty;
    private DesignerCommands Commands => histories.GetValue(P, p => new(p));
    private PageDocument? observedDocument;
    private string? observedJson;
    private string? selectedId;
    private FsControl? sel => P.Controls?.FirstOrDefault(c => c.Id == selectedId);
    private FsControl? controlDraft;
    private PageDocument pageDraft = PageDocument.CreateEmpty();
    private string pageViewport = "desktop", toolboxSearch = "", status = "Ready";
    private string PageViewportWidth => pageViewport switch { "tablet" => "768px", "phone" => "390px", _ => "100%" };
    private ControlDeletionPlan? pendingDeletion;
    private FsControl? contextControl;
    private ControlRenamePreview? renamePreview;
    private string? renamedControlId, pageClassDraft;
    private bool showRenamePreview, renamingPageClass, validDocument, disposed, mounted, toolboxOpen, propertiesOpen;
    private int pageClassInputVersion;
    private string? validationError;
    private string scopedCss = "";
    private IReadOnlyList<string> cssWarnings = [];
    private ElementReference root;
    private IJSObjectReference? module;
    private DotNetObjectReference<VisualFormDesigner>? selfRef;
    private Task? initialization;
    private bool notifySelectionReset;

    protected override void OnParametersSet()
    {
        if (!ReferenceEquals(observedDocument, P))
        {
            notifySelectionReset = selectedId is not null;
            observedDocument = P;
            selectedId = null;
            pendingDeletion = null; contextControl = null; renamePreview = null;
            pageClassDraft = null; showRenamePreview = false; pageClassInputVersion++;
        }
        ValidateDocument();
        if (validDocument && observedJson != P.ToJson()) RefreshDrafts();
        scopedCss = DesignerCssScope.Create(P.Css, instanceId, out cssWarnings);
        if (ReadOnly) { pendingDeletion = null; contextControl = null; showRenamePreview = false; }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (!notifySelectionReset) return;
        notifySelectionReset = false;
        await SelectionChanged.InvokeAsync(null);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (disposed) return;
        if (firstRender)
        {
            initialization = InitializeInteropAsync();
            await initialization;
        }
        else if (module is not null && mounted)
            await module.InvokeVoidAsync("update", root, InteropOptions());
    }

    private async Task InitializeInteropAsync()
    {
        var imported = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/BlazorStudio.Core/visual-designer.js");
        if (disposed) { await imported.DisposeAsync(); return; }
        module = imported;
        selfRef = DotNetObjectReference.Create(this);
        await module.InvokeVoidAsync("mount", root, selfRef, InteropOptions());
        mounted = true;
    }

    private object InteropOptions() => new
    {
        readOnly = ReadOnly, shortcuts = Options.EnableKeyboardShortcuts,
        snap = Math.Clamp(Options.SnapSize, 1, 128), minimum = Math.Clamp(Options.MinimumControlSize, 1, 1024)
    };

    private void ValidateDocument()
    {
        try
        {
            if (Document is null) throw new InvalidDataException("Supply a page document to the designer.");
            ControlRegistry.Validate(P);
            validDocument = true; validationError = null;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        { validDocument = false; validationError = ex.Message; }
    }

    /// <summary>Returns existing structural, binding and event diagnostics without compiling or running the page.</summary>
    public IReadOnlyList<string> Validate()
    {
        ValidateDocument();
        if (!validDocument) return [validationError!];
        return BindingCatalog.Validate(P).Concat(HandlerCatalog.Validate(P)).Select(e => e.Message).ToArray();
    }

    private void RefreshDrafts()
    {
        if (!validDocument) return;
        pageDraft = P.Clone();
        controlDraft = sel is null ? null : Copy(sel);
        observedJson = P.ToJson();
    }

    private static FsControl Copy(FsControl c) => JsonSerializer.Deserialize<FsControl>(JsonSerializer.Serialize(c))!;
    private bool IsAllowed(ControlKind kind) => AllowedControlTypes is null || AllowedControlTypes.Contains(kind);

    private void EnsureAllowed(FsControl control)
    {
        var candidate = PageDocument.CreateEmpty();
        candidate.Controls.Add(Copy(control));
        candidate.AddDefaultChildren(candidate.Controls[0]);
        if (candidate.Controls.Any(c => !IsAllowed(c.Kind)))
            throw new InvalidOperationException("This control or its default children are not allowed by the host.");
    }

    private async Task Change(Action change, string message)
    {
        if (disposed || ReadOnly || !validDocument) return;
        var before = P.ToJson();
        var oldSelection = selectedId;
        try
        {
            change();
            // An input using onchange may bubble an earlier oninput event. Keep its draft
            // alive until the actual edit arrives; a no-op must not replace that draft.
            if (before == P.ToJson() && oldSelection == selectedId)
            {
                StateHasChanged();
                return;
            }
            if (sel is null) selectedId = null;
            ValidateDocument();
            RefreshDrafts();
            scopedCss = DesignerCssScope.Create(P.Css, instanceId, out cssWarnings);
            status = message;
            if (before != P.ToJson()) await DocumentChanged.InvokeAsync(P);
            if (oldSelection != selectedId) await SelectionChanged.InvokeAsync(sel);
        }
        catch (Exception ex)
        {
            status = ex.Message;
            ValidateDocument();
            RefreshDrafts();
        }
        await StatusChanged.InvokeAsync(status);
        if (!disposed) StateHasChanged();
    }

    private string NextName(string prefix)
    {
        var used = HandlerCatalog.MemberNames(P);
        for (var i = 1; ; i++)
        {
            var name = prefix + i;
            if (P.Controls.All(c => c.Name != name) && !used.Contains(name) && name != P.Name) return name;
        }
    }

    [JSInvokable]
    public Task AddControl(string kind, int x, int y)
    {
        if (P.Layout == PageLayout.Responsive)
        {
            var parent = sel?.IsContainer == true ? sel.Id : sel?.ParentId;
            return PlacePageControl(kind, null, parent, null);
        }
        return Change(() =>
        {
            if (!Enum.TryParse<ControlKind>(kind, out var type) || !Enum.IsDefined(type))
                throw new InvalidOperationException("Unknown control type.");
            var c = PageDocument.NewControl(type, NextName(type.ToString()), Math.Max(0, x), Math.Max(0, y));
            EnsureAllowed(c);
            Commands.Add(c);
            selectedId = c.Id;
        }, "Added control");
    }

    [JSInvokable]
    public Task PlacePageControl(string? kind, string? id, string? parentId, string? beforeId) => Change(() =>
    {
        if (P.Layout != PageLayout.Responsive) return;
        if (id is not null) { Commands.Move(id, parentId, beforeId); selectedId = id; return; }
        if (!Enum.TryParse<ControlKind>(kind, out var type) || !Enum.IsDefined(type))
            throw new InvalidOperationException("Unknown control type.");
        parentId ??= P.Controls.FirstOrDefault(c => c.Name == "PageContent" && c.IsContainer)?.Id;
        var control = PageDocument.NewControl(type, NextName(type.ToString()), 0, 0);
        control.ParentId = parentId;
        EnsureAllowed(control);
        Commands.Add(control, beforeId);
        selectedId = control.Id;
    }, "Placed component");

    [JSInvokable]
    public async Task Select(string? id)
    {
        if (disposed || !validDocument) return;
        var next = P.Controls.FirstOrDefault(c => c.Id == id)?.Id;
        if (next == selectedId) return;
        selectedId = next; contextControl = null; RefreshDrafts();
        await SelectionChanged.InvokeAsync(sel);
        if (!disposed) StateHasChanged();
    }

    [JSInvokable]
    public Task SetBounds(string id, int x, int y, int w, int h) => Change(() =>
    {
        var c = Copy(P.Controls.Single(c => c.Id == id));
        c.X = x; c.Y = y;
        c.Width = Math.Max(Options.MinimumControlSize, w); c.Height = Math.Max(Options.MinimumControlSize, h);
        Commands.UpdateControl(c);
    }, "Updated bounds");

    [JSInvokable]
    public async Task ControlDoubleClick(string id)
    {
        if (ReadOnly || disposed || !validDocument) return;
        await Select(id);
        if (sel is null) return;
        if (sel.Kind == ControlKind.NavLink) { await PageRequested.InvokeAsync(sel.Href); return; }
        if (sel.IsContainer || sel.Kind is ControlKind.Heading or ControlKind.Paragraph) return;
        if (ComponentCapabilities.HasClick(sel.Kind) || ComponentCapabilities.HasChange(sel.Kind))
            await EnsureHandler(sel, ComponentCapabilities.HasChange(sel.Kind));
    }

    [JSInvokable]
    public async Task KeyAction(string action, bool big)
    {
        if (disposed || pendingDeletion is not null || showRenamePreview) return;
        if (action == "save") { await RequestSaveAsync(); return; }
        if (action == "run") { await RunRequested.InvokeAsync(); return; }
        if (action == "escape") { toolboxOpen = propertiesOpen = false; await Select(null); StateHasChanged(); return; }
        if (ReadOnly) return;
        switch (action)
        {
            case "undo": await UndoDesigner(); break;
            case "redo": await RedoDesigner(); break;
            case "delete" when sel is not null: await Delete(sel); break;
            case "duplicate" when sel is not null: await Duplicate(sel); break;
            case "left" or "right" or "up" or "down" when sel is not null && P.Layout == PageLayout.LegacyAbsolute:
                var step = big ? Options.SnapSize : 1;
                await SetBounds(sel.Id, sel.X + (action == "left" ? -step : action == "right" ? step : 0),
                    sel.Y + (action == "up" ? -step : action == "down" ? step : 0), sel.Width, sel.Height);
                break;
        }
    }

    public Task RequestSaveAsync() => disposed || !validDocument ? Task.CompletedTask : SaveRequested.InvokeAsync(P);
    /// <summary>Applies page markup edited in the Razor tab. Edits from one Razor session share a single undo step.</summary>
    public Task ApplyRazorLayout(PageDocument proposed, object session, string message) =>
        Change(() => Commands.ReplaceLayout(proposed, "Edit Razor", session), message);
    public Task UndoDesigner() => Change(() => Commands.Undo(), "Undid visual edit");
    public Task RedoDesigner() => Change(() => Commands.Redo(), "Redid visual edit");
    public bool IsToolboxOpen => toolboxOpen;
    public bool IsPropertiesOpen => propertiesOpen;
    public void ToggleToolbox() { toolboxOpen = !toolboxOpen; propertiesOpen = false; StateHasChanged(); }
    public void ToggleProperties() { propertiesOpen = !propertiesOpen; toolboxOpen = false; StateHasChanged(); }

    private async Task AddAtDefault(ControlKind kind)
    {
        await AddControl(kind.ToString(), 24 + P.Controls.Count % 8 * 16, 24 + P.Controls.Count % 8 * 16);
        toolboxOpen = false;
    }
    private Task AddFromKeyboard(KeyboardEventArgs e, ControlKind kind) => e.Key is "Enter" or " " ? AddAtDefault(kind) : Task.CompletedTask;
    private Task UsePageLayout()
    {
        var proposed = P.Clone(); proposed.Layout = PageLayout.Responsive;
        return Change(() => Commands.UpdatePageSettings(proposed), "Page layout enabled; original coordinates retained.");
    }

    private Task CommitDraft()
    {
        var control = controlDraft;
        var page = pageDraft;
        return Change(() =>
        {
            if (control is not null && sel is not null && control.Id == sel.Id) Commands.UpdateControl(control);
            else if (sel is null) Commands.UpdatePageSettings(page);
        }, "Updated properties");
    }

    private Task Rename(FsControl c, string name) => Change(() =>
    {
        if (c.Name == name.Trim()) return;
        var actual = P.Controls.Single(x => x.Id == c.Id);
        renamePreview = ControlRefactoring.Preview(P, actual.Name, name.Trim());
        Commands.Rename(c.Id, name);
        renamingPageClass = false; renamedControlId = c.Id;
    }, "Renamed control. C# unchanged.");

    private Task SetParent(FsControl c, string? parentId) =>
        Change(() => Commands.SetParent(c.Id, string.IsNullOrEmpty(parentId) ? null : parentId), "Updated parent ownership");

    private Task Reorder(FsControl c, bool front) => Change(() =>
        Commands.Move(c.Id, c.ParentId, front ? null : P.Controls.First(s => s.ParentId == c.ParentId).Id), "Reordered control");

    private Task Duplicate(FsControl c) => Change(() =>
    {
        var plan = Commands.PreviewDelete(c.Id);
        if (P.Controls.Any(x => plan.ControlIds.Contains(x.Id) && !IsAllowed(x.Kind)))
            throw new InvalidOperationException("The host does not allow duplicating these control types.");
        selectedId = Commands.Duplicate(c.Id);
    }, "Duplicated component and contents. C# preserved.");

    private async Task OpenControlMenu(FsControl c)
    {
        if (ReadOnly) return;
        await Select(c.Id); contextControl = c;
    }

    private async Task Delete(FsControl? c)
    {
        if (ReadOnly || c is null) return;
        contextControl = null;
        try
        {
            var plan = Commands.PreviewDelete(c.Id);
            if (plan.ControlIds.Count > 1) { pendingDeletion = plan; return; }
            await ApplyDeletion(plan);
        }
        catch (Exception ex) { status = ex.Message; }
    }

    private Task ConfirmDelete()
    {
        var plan = pendingDeletion; pendingDeletion = null;
        return plan is null ? Task.CompletedTask : ApplyDeletion(plan);
    }

    private Task ApplyDeletion(ControlDeletionPlan plan) => Change(() =>
    {
        Commands.Delete(plan); renamePreview = null;
    }, "Control removed. Associated C# code preserved. Undo is available.");

    private async Task EnsureHandler(FsControl c, bool change)
    {
        var name = change ? c.OnChange : c.OnClick;
        if (string.IsNullOrWhiteSpace(name)) name = c.Name + (change ? "_Changed" : "_Click");
        await Change(() =>
        {
            var code = HandlerCatalog.Ensure(P, name);
            var updated = Copy(P.Controls.Single(x => x.Id == c.Id));
            if (change) updated.OnChange = name; else updated.OnClick = name;
            Commands.UpdateControl(updated);
            P.Code = code;
        }, "Event assigned. Handler code remains developer-owned.");
        if (!ReadOnly && HandlerCatalog.Inspect(P).Any(h => h.Name == name))
            await EditHandlerRequested.InvokeAsync(name);
    }

    private Task ApplyRenameRefactoring() => Change(() =>
    {
        if (renamePreview is null) return;
        if (P.Code != renamePreview.OriginalCode || (renamingPageClass
            ? P.Name != renamePreview.OldName || Options.ReservedPageNames.Contains(renamePreview.NewName, StringComparer.OrdinalIgnoreCase)
            : P.Controls.FirstOrDefault(c => c.Id == renamedControlId)?.Name != renamePreview.NewName))
            throw new InvalidOperationException("Code or control changed since preview. No C# changes were applied.");
        P.Code = renamePreview.UpdatedCode;
        if (renamingPageClass) { P.Name = renamePreview.NewName; pageClassDraft = null; }
        renamePreview = null; showRenamePreview = false;
    }, "Applied reviewed C# references. Visual history stays separate from code.");

    private void CancelRenamePreview()
    {
        showRenamePreview = false;
        if (!renamingPageClass) return;
        pageClassInputVersion++; pageClassDraft = null; renamePreview = null; renamingPageClass = false;
    }

    private void RenamePageClass(string name)
    {
        if (ReadOnly) return;
        name = name.Trim();
        if (name == P.Name) return;
        try
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$") ||
                !Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(name))
                throw new InvalidOperationException("Enter a valid C# class name.");
            if (P.Controls.Any(c => c.Name == name) || Options.ReservedPageNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("That name is already used.");
            renamePreview = PageClassRefactoring.Preview(P, name);
            renamingPageClass = true; showRenamePreview = true;
        }
        catch (Exception ex) { status = ex.Message; }
    }

    private void PageClassKeyDown(KeyboardEventArgs e) { if (e.Key == "Enter") RenamePageClass(pageClassDraft ?? P.Name); }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            if (initialization is not null) await initialization;
            if (module is not null && mounted) await module.InvokeVoidAsync("dispose", root);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException or ObjectDisposedException) { }
        finally
        {
            selfRef?.Dispose();
            try { if (module is not null) await module.DisposeAsync(); }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException or ObjectDisposedException) { }
        }
    }
}
