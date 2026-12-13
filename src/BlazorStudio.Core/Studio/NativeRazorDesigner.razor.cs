using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace BlazorStudio.Core;

public partial class NativeRazorDesigner
{
    [Parameter, EditorRequired] public NativeRazorDocument Document { get; set; } = default!;
    [Parameter] public string Html { get; set; } = "";
    [Parameter] public EventCallback<NativeRazorEdit> Changed { get; set; }
    [Parameter] public EventCallback SaveRequested { get; set; }
    [Parameter] public EventCallback ViewChanged { get; set; }
    [Parameter] public EventCallback<(string Id, string? Name)> HandlerRequested { get; set; }
    [Parameter] public EventCallback<int> CodeRequested { get; set; }
    [Parameter] public EventCallback RegisterRequested { get; set; }
    [Parameter] public EventCallback StylesRequested { get; set; }
    [Parameter] public EventCallback<(string Id, string Event, string? Name)> ComponentHandlerRequested { get; set; }
    static readonly string[] Palette = ["div", "section", "h1", "h2", "p", "span", "button", "input", "label", "textarea", "select", "option", "a", "ul", "li", "table", "thead", "tbody", "tr", "th", "td", "img", "hr"];
    ElementReference root, frame;
    IJSObjectReference? module;
    DotNetObjectReference<NativeRazorDesigner>? reference;
    Task<IJSObjectReference>? loading;
    string? selected, rendered, handlerName;
    string error = "";
    string toolSearch = "";
    string propertySearch = "";
    bool showElements, focusCanvas;
    string? reveal;
    bool PropertyMatches(string text) => text.Contains(propertySearch.Trim(), StringComparison.OrdinalIgnoreCase);
    static string PropertyGroup(string name) => name switch
    {
        "id" or "class" or "title" => "Identity",
        "role" or "aria-label" or "hidden" => "Accessibility",
        "style" => "CSS",
        _ => "Content"
    };
    IEnumerable<NativeRazorElement> SelectionPath()
    {
        var path = new Stack<NativeRazorElement>();
        for (var current = Selected; current is not null; current = Document.ParentElement(current.Id)) path.Push(current);
        return path;
    }
    async Task RevealElementAsync(string id) { reveal = id; await SelectNative(id); }
    bool Matches(string name) => name.Contains(toolSearch.Trim(), StringComparison.OrdinalIgnoreCase);
    bool working, disposed;
    List<string> selectedIds = [];
    int snapGrid;
    string arrangement = "left";
    bool panning;
    string viewport = "page";
    int Width { get => field; set => field = Math.Clamp(value, 240, 4096); } = 1024;
    int Height { get => field; set => field = Math.Clamp(value, 160, 4096); } = 768;
    async Task SwitchBranchAsync(NativeRazorDocument.DesignRegion region, ChangeEventArgs args)
    {
        if (working || !int.TryParse(args.Value?.ToString(), out var choice)) return;
        working = true;
        try { Document.ChooseBranch(region, choice); await SelectNative(null); await ViewChanged.InvokeAsync(); }
        catch (Exception ex) { error = ex.Message; }
        finally { working = false; }
    }
    readonly Dictionary<string, string> eventNames = new();
    static readonly (string Name, string Label, string Hint)[] LayoutFields =
    [ ("left", "X · left", "24px"), ("top", "Y · top", "24px"), ("width", "CSS width", "320px or 100%"), ("height", "CSS height", "auto"), ("z-index", "Layer · z-index", "auto") ];
    sealed record LayerChange(int ZIndex, bool NeedsPosition, bool Inline);
    Task SetLayoutFieldAsync(string id, string name, string value) => EditAsync(async () =>
    {
        var values = new Dictionary<string, string> { [name] = value };
        if (module is not null && !string.IsNullOrWhiteSpace(value) && name is "z-index" or "width" or "height")
        {
            var layout = await module.InvokeAsync<LayerChange>("layer", root, id, true);
            if (name == "z-index" && value != "auto" && layout.NeedsPosition) values["position"] = "relative";
            if (name is "width" or "height" && layout.Inline) values["display"] = "inline-block";
        }
        await NativeRazorLayout.SetAsync(Document, id, values);
    }, true);
    Task ChangeLayerAsync(string id, bool front) => EditAsync(async () =>
    {
        if (module is null) return;
        var change = await module.InvokeAsync<LayerChange>("layer", root, id, front);
        var values = new Dictionary<string, string> { ["z-index"] = change.ZIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (change.NeedsPosition) values["position"] = "relative";
        await NativeRazorLayout.SetAsync(Document, id, values);
    }, true);
    [JSInvokable] public Task PositionNative(string id, double left, double top, double? right, double? bottom) =>
        EditAsync(() => NativeRazorLayout.PositionAsync(Document, id, left, top, right, bottom), true);
    [JSInvokable] public Task ResizeNative(string id, double width, double height, double? left, double? top, bool inline) =>
        EditAsync(() => NativeRazorLayout.ResizeAsync(Document, id, width, height, left, top, inline), true);
    string EventName(NativeRazorElement element, string name) => eventNames.GetValueOrDefault(name) ?? Document.Attribute(element, name);
    async Task ClearEventAsync(string id, string name) { await EditAsync(() => Document.SetComponentEventAsync(id, name, null), true); eventNames.Remove(name); }
    NativeRazorElement? Selected => Document.TryFind(selected);
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (disposed) return;
        try
        {
            if (module is null)
            {
                loading ??= JS.InvokeAsync<IJSObjectReference>("import", "./_content/BlazorStudio.Core/native-razor-designer.js").AsTask();
                module = await loading;
                if (disposed) return;
                reference = DotNetObjectReference.Create(this);
                await module.InvokeVoidAsync("mount", root, frame, reference);
            }
            if (disposed) return;
            if (rendered != Html) { rendered = Html; await module.InvokeVoidAsync("render", root, Html, selected, selectedIds); }
            else await module.InvokeVoidAsync("select", root, selected, selectedIds);
            if (reveal is { } target)
            {
                reveal = null;
                if (!await module.InvokeAsync<bool>("reveal", root, target))
                { error = "This element is in a hidden design branch or code-only region. Choose its design branch, or use Open in Code."; await InvokeAsync(StateHasChanged); }
            }
        }
        catch (Exception ex) when (ex is JSDisconnectedException or TaskCanceledException) { }
    }
    [JSInvokable] public Task SelectNative(string? id) { selectedIds = id is null ? [] : [id]; selected = id; eventNames.Clear(); handlerName = Selected is { } element ? Document.Attribute(element, NativeRazorEvents.DefaultEvent(element) ?? "@onclick") : ""; return InvokeAsync(StateHasChanged); }
    [JSInvokable] public Task SelectManyNative(string[] ids)
    {
        selectedIds = ids.Distinct().Take(200).Where(id => Document.TryFind(id) is not null).ToList();
        selected = selectedIds.LastOrDefault(); eventNames.Clear();
        return InvokeAsync(StateHasChanged);
    }
    [JSInvokable] public Task DesignerNotice(string message) { error = message; return InvokeAsync(StateHasChanged); }
    [JSInvokable] public Task MoveSelectionNative(string[] ids, string? parent, string? before) => EditAsync(() => Document.MoveManyAsync(ids, parent, before));
    [JSInvokable] public Task LayoutSelectionNative(NativeRazorLayout.Placement[] placements) => EditAsync(() => PlaceSelectionAsync(placements), true);
    async Task PlaceSelectionAsync(NativeRazorLayout.Placement[] placements)
    {
        selectedIds = (await NativeRazorLayout.PlaceManyAsync(Document, placements)).ToList();
        selected = selectedIds.LastOrDefault();
    }
    Task ArrangeAsync() => EditAsync(async () =>
    {
        if (module is null) return;
        var placements = await module.InvokeAsync<NativeRazorLayout.Placement[]>("arrange", root, selectedIds, arrangement);
        await PlaceSelectionAsync(placements);
    }, true);
    [JSInvokable] public Task DropNative(string? id, string? parent, string? before, string? tag) =>
        tag is null ? EditAsync(() => Document.MoveAsync(id!, parent, before)) : InsertToolAsync(tag, parent, before);

    Task InsertToolAsync(string key, string? parent, string? before = null) => EditAsync(() =>
    {
        if (key.StartsWith("component:", StringComparison.Ordinal)) return Document.AddComponentAsync(parent, key[10..], before);
        if (key.StartsWith("tool:", StringComparison.Ordinal) && Enum.TryParse<ControlKind>(key[5..], out var kind))
            return Document.AddToolAsync(parent, kind, before);
        return Document.AddAsync(parent, key, before);
    });
    [JSInvokable] public Task DeleteNative() => selectedIds.Count == 0 ? Task.CompletedTask : EditAsync(() => Document.DeleteManyAsync(selectedIds));
    [JSInvokable] public Task UnsupportedDrop()
    {
        error = "This preview has no editable drop location. Choose an HTML container inside the template.";
        return InvokeAsync(StateHasChanged);
    }
    [JSInvokable] public Task DoubleClickNative(string id)
    {
        var element = Document.Find(id);
        if (element.Component is { } component && component.Events.FirstOrDefault(e => e.Diagnostic is null) is { } evt)
            return ComponentHandlerRequested.InvokeAsync((id, evt.Name, (string?)null));
        if (element.Component is null && NativeRazorEvents.DefaultEvent(element) is not null && !element.Attributes.Any(a => a.Name?.StartsWith("@bind", StringComparison.Ordinal) == true))
            return HandlerRequested.InvokeAsync((id, (string?)null));
        return CodeRequested.InvokeAsync(element.Syntax.Start);
    }
    async Task EditAsync(Func<Task> action, bool retainSelection = false)
    {
        if (working) return;
        working = true; error = "";
        var model = Document;
        var before = model.Text;
        try { await action(); if (!retainSelection) { selected = null; selectedIds.Clear(); } await Changed.InvokeAsync(new NativeRazorEdit(model.Path, before, model.Text)); }
        catch (Exception ex) { error = ex.Message; }
        finally { working = false; await InvokeAsync(StateHasChanged); }
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            if (module is null && loading is not null) module = await loading;
            if (module is not null) await module.InvokeVoidAsync("dispose", root);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException or ObjectDisposedException) { }
        finally
        {
            reference?.Dispose();
            try { if (module is not null) await module.DisposeAsync(); }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException or ObjectDisposedException) { }
        }
    }
}
