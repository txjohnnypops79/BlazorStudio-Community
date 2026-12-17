using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace BlazorStudio.Core.Tests;

// A real interactive Renderer exercises component lifecycle and event dispatch without a browser package.
// The browser example separately covers native DOM/drag/focus behavior.
#pragma warning disable BL0006
[TestClass]
public sealed class VisualFormDesignerTests
{
    [TestMethod]
    public async Task JsCleanupFailureStillDisposesTheDesignerModule()
    {
        await using var fixture = new Fixture();
        var mounted = await fixture.Mount(PageDocument.CreateEmpty());
        var module = fixture.Js.Modules.Single(); module.ThrowOnUnmount = true;
        await fixture.Invoke(async () => await mounted.Component.DisposeAsync());
        Assert.IsTrue(module.Disposed);
    }
    [TestMethod]
    public async Task BrowserHostCannotRunUserCodeThroughTheKeyboardShortcut()
    {
        var studio = new Studio();
        // Razor generates private injection properties. Set only the host service needed by this entry point.
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(Studio).GetProperty("Execution", flags)!.SetValue(studio, new UnavailableWorkspaceExecution());
        typeof(Studio).GetField("showWelcome", flags)!.SetValue(studio, false);
        await studio.KeyAction("run", false);
        Assert.IsFalse((bool)typeof(Studio).GetField("running", flags)!.GetValue(studio)!);
        Assert.IsFalse((bool)typeof(Studio).GetField("compiling", flags)!.GetValue(studio)!);
        StringAssert.Contains((string)typeof(Studio).GetField("status", flags)!.GetValue(studio)!, "trusted desktop host");
    }
    [TestMethod]
    public async Task MountOnlyNeedsJsAndDoesNotChangeTheInputDocument()
    {
        await using var fixture = new Fixture();
        var page = PageDocument.CreateHomePage();
        var original = page.ToJson();
        var mounted = await fixture.Mount(page);
        Assert.AreEqual(original, page.ToJson());
        Assert.HasCount(1, fixture.Js.Modules);
        Assert.AreEqual(1, fixture.Js.Modules[0].Mounts);
        Assert.HasCount(0, mounted.Component.Validate());
        await fixture.Renderer.Dispatcher.InvokeAsync(async () => await mounted.Component.DisposeAsync());
        Assert.AreEqual(1, fixture.Js.Modules[0].Unmounts);
        Assert.IsTrue(fixture.Js.Modules[0].Disposed);
        await fixture.Renderer.Dispatcher.InvokeAsync(async () => await mounted.Component.DisposeAsync());
        Assert.AreEqual(1, fixture.Js.Modules[0].Unmounts);
    }

    [TestMethod]
    public async Task AddSelectSaveDeleteUndoRedoNotifyAndPreserveSharedCSharp()
    {
        await using var fixture = new Fixture();
        var page = PageDocument.CreateEmpty();
        page.Code = "public partial class Page1 : PageBase { void SaveItem() { } }";
        var originalCode = page.Code;
        var changes = 0; var selections = new List<string?>(); PageDocument? saved = null;
        var mounted = await fixture.Mount(page, new()
        {
            [nameof(VisualFormDesigner.DocumentChanged)] = EventCallback.Factory.Create<PageDocument>(this, p => { Assert.AreSame(page, p); changes++; }),
            [nameof(VisualFormDesigner.SelectionChanged)] = EventCallback.Factory.Create<FsControl?>(this, c => selections.Add(c?.Id)),
            [nameof(VisualFormDesigner.SaveRequested)] = EventCallback.Factory.Create<PageDocument>(this, p => saved = p)
        });
        await fixture.Invoke(() => mounted.Component.AddControl("Button", 24, 32));
        var button = page.Controls.Single();
        Assert.AreEqual(1, changes);
        Assert.AreEqual(button.Id, selections.Single());
        button.OnClick = "SaveItem"; // Outside C# edits are intentionally not owned by visual history.
        await fixture.Invoke(() => mounted.Component.KeyAction("save", false));
        Assert.AreSame(page, saved);
        await fixture.Invoke(() => mounted.Component.KeyAction("delete", false));
        Assert.HasCount(0, page.Controls);
        Assert.IsNull(selections.Last());
        Assert.AreEqual(originalCode, page.Code);
        Assert.DoesNotContain(button.Name, CodeGenerator.Designer(page, false));
        await fixture.Invoke(mounted.Component.UndoDesigner);
        Assert.AreEqual(button.Id, page.Controls.Single().Id);
        Assert.AreEqual("SaveItem", page.Controls.Single().OnClick);
        await fixture.Invoke(mounted.Component.RedoDesigner);
        Assert.HasCount(0, page.Controls);
        Assert.AreEqual(originalCode, page.Code);
        using var compiled = PageCompiler.Compile(page);
        Assert.IsNotNull(compiled.PageType);
    }

    [TestMethod]
    public async Task DisposalDuringModuleImportDoesNotAttachListenersAfterUnmount()
    {
        await using var fixture = new Fixture();
        fixture.Js.DelayImport = true;
        var mounting = fixture.Mount(PageDocument.CreateEmpty());
        await fixture.Js.ImportStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var disposal = fixture.Invoke(async () => await fixture.Renderer.LastComponent!.DisposeAsync());
        fixture.Js.CompleteImport.SetResult(fixture.Js.Modules.Single());
        await disposal;
        await mounting;
        Assert.AreEqual(0, fixture.Js.Modules.Single().Mounts);
        Assert.IsTrue(fixture.Js.Modules.Single().Disposed);
    }

    [TestMethod]
    public async Task TwoInstancesKeepSelectionAllowedTypesAndHistoryIndependent()
    {
        await using var fixture = new Fixture();
        var first = PageDocument.CreateEmpty(); var second = PageDocument.CreateEmpty();
        var a = await fixture.Mount(first);
        var b = await fixture.Mount(second, new()
        {
            [nameof(VisualFormDesigner.AllowedControlTypes)] = new[] { ControlKind.TextBox }
        });
        await fixture.Invoke(() => a.Component.AddControl("Button", 0, 0));
        await fixture.Invoke(() => b.Component.AddControl("Button", 0, 0));
        Assert.HasCount(1, first.Controls); Assert.HasCount(0, second.Controls);
        await fixture.Invoke(() => b.Component.AddControl("TextBox", 0, 0));
        await fixture.Invoke(a.Component.UndoDesigner);
        Assert.HasCount(0, first.Controls); Assert.HasCount(1, second.Controls);
        Assert.AreNotEqual(fixture.Js.Modules[0].Root.Id, fixture.Js.Modules[1].Root.Id);
        await fixture.Invoke(async () => await a.Component.DisposeAsync());
        Assert.AreEqual(1, fixture.Js.Modules[0].Unmounts);
        Assert.AreEqual(0, fixture.Js.Modules[1].Unmounts);
        await fixture.Invoke(() => b.Component.AddControl("TextBox", 0, 0));
        Assert.HasCount(2, second.Controls);
    }

    [TestMethod]
    public async Task ReadOnlyRejectsInteropAndPropertyEventsButAllowsSelection()
    {
        await using var fixture = new Fixture();
        var page = PageDocument.CreateSample(); var original = page.ToJson();
        var changes = 0; FsControl? selected = null;
        var mounted = await fixture.Mount(page, new()
        {
            [nameof(VisualFormDesigner.ReadOnly)] = true,
            [nameof(VisualFormDesigner.DocumentChanged)] = EventCallback.Factory.Create<PageDocument>(this, _ => changes++),
            [nameof(VisualFormDesigner.SelectionChanged)] = EventCallback.Factory.Create<FsControl?>(this, c => selected = c)
        });
        var button = page.Controls.First(c => c.Kind == ControlKind.Button);
        await fixture.Invoke(() => mounted.Component.Select(button.Id));
        Assert.AreEqual(button.Id, selected?.Id);
        await fixture.Invoke(() => mounted.Component.AddControl("Button", 0, 0));
        await fixture.Invoke(() => mounted.Component.SetBounds(button.Id, 999, 999, 99, 99));
        await fixture.Invoke(() => mounted.Component.KeyAction("delete", false));
        await fixture.Invoke(() => mounted.Component.ControlDoubleClick(button.Id));
        await fixture.Renderer.Send(mounted.Id, "data-property", "text", "oninput", new ChangeEventArgs { Value = "Attempted readonly edit" });
        await fixture.Renderer.Send(mounted.Id, "data-designer-fields", "properties", "oninput", new ChangeEventArgs());
        await fixture.Renderer.Send(mounted.Id, "placeholder", "Your name", "oninput", new ChangeEventArgs { Value = "Direct canvas event" });
        Assert.AreEqual(original, page.ToJson());
        Assert.AreEqual(0, changes);
    }

    [TestMethod]
    public async Task NativeDragAttributesAndNestedTabAndEventIdsAreInstanceScoped()
    {
        await using var fixture = new Fixture();
        var first = PageTemplates.ComponentGallery();
        var second = first.Clone(); // Same saved IDs: DOM IDs still need distinct prefixes.
        var a = await fixture.Mount(first);
        var b = await fixture.Mount(second);
        await fixture.Invoke(() => a.Component.Select(first.Controls.First(c => c.Kind == ControlKind.Button).Id));
        await fixture.Invoke(() => b.Component.Select(second.Controls.First(c => c.Kind == ControlKind.Button).Id));
        var firstIds = await fixture.Renderer.Attributes(a.Id, "id");
        var secondIds = await fixture.Renderer.Attributes(b.Id, "id");
        Assert.IsTrue(firstIds.Any(id => id.EndsWith("event-handler-options")));
        Assert.IsTrue(firstIds.Any(id => id.Contains("tab-")));
        Assert.IsFalse(firstIds.Intersect(secondIds).Any());
        var dragValues = await fixture.Renderer.Attributes(a.Id, "draggable");
        Assert.IsNotEmpty(dragValues);
        Assert.IsTrue(dragValues.All(value => value is "true" or "false"));
    }

    [TestMethod]
    public async Task PropertyEventsNotifyAndUndoWithoutChangingBusinessCode()
    {
        await using var fixture = new Fixture();
        var page = PageDocument.CreateSample(); var code = page.Code;
        var mounted = await fixture.Mount(page);
        var button = page.Controls.First(c => c.Kind == ControlKind.Button);
        var text = button.Text;
        await fixture.Invoke(() => mounted.Component.Select(button.Id));
        await fixture.Renderer.Send(mounted.Id, "data-property", "text", "oninput", new ChangeEventArgs { Value = "Save changes" });
        await fixture.Renderer.Send(mounted.Id, "data-designer-fields", "properties", "oninput", new ChangeEventArgs());
        Assert.AreEqual("Save changes", page.Controls.Single(c => c.Id == button.Id).Text);
        await fixture.Invoke(mounted.Component.UndoDesigner);
        Assert.AreEqual(text, page.Controls.Single(c => c.Id == button.Id).Text);
        Assert.AreEqual(code, page.Code);
    }

    [TestMethod]
    public async Task ReplacingDocumentResetsSelectionAndUsesItsOwnHistory()
    {
        await using var fixture = new Fixture();
        var first = PageDocument.CreateEmpty(); var second = PageDocument.CreateHomePage();
        var mounted = await fixture.Mount(first);
        await fixture.Invoke(() => mounted.Component.AddControl("Button", 0, 0));
        var originalSecond = second.ToJson();
        await fixture.Renderer.Parameters(mounted.Id, new() { [nameof(VisualFormDesigner.Document)] = second });
        await fixture.Invoke(mounted.Component.UndoDesigner);
        Assert.AreEqual(originalSecond, second.ToJson());
        Assert.HasCount(1, first.Controls);
        await fixture.Renderer.Parameters(mounted.Id, new() { [nameof(VisualFormDesigner.Document)] = first });
        await fixture.Invoke(mounted.Component.UndoDesigner);
        Assert.HasCount(0, first.Controls);
        Assert.AreEqual(1, fixture.Js.Modules.Single().Mounts);
    }

    [TestMethod]
    public async Task ResponsivePlacementValidatesOwnershipAndDoesNotCreateForbiddenChildren()
    {
        await using var fixture = new Fixture();
        var page = PageDocument.CreateHomePage();
        var mounted = await fixture.Mount(page, new()
        {
            [nameof(VisualFormDesigner.AllowedControlTypes)] = new[] { ControlKind.Button, ControlKind.Tabs }
        });
        var count = page.Controls.Count;
        await fixture.Invoke(() => mounted.Component.PlacePageControl("Tabs", null, null, null));
        Assert.HasCount(count, page.Controls); // Its TabPage children were not allowed.
        var parent = page.Controls.Single(c => c.Name == "PageContent");
        await fixture.Invoke(() => mounted.Component.PlacePageControl("Button", null, parent.Id, null));
        var added = page.Controls.Last();
        Assert.AreEqual(parent.Id, added.ParentId);
        var json = page.ToJson();
        await fixture.Invoke(() => mounted.Component.PlacePageControl(null, parent.Id, added.Id, null));
        Assert.AreEqual(json, page.ToJson());
        await fixture.Invoke(mounted.Component.UndoDesigner);
        Assert.HasCount(count, page.Controls);
    }

    [TestMethod]
    public async Task ButtonMovesDownInsideACardAndColumnSpanStaysBetweenOneAndTwelve()
    {
        await using var fixture = new Fixture();
        var page = PageDocument.CreateEmpty();
        var mounted = await fixture.Mount(page);
        await fixture.Invoke(() => mounted.Component.PlacePageControl("Card", null, null, null));
        var card = page.Controls.Single(c => c.Kind == ControlKind.Card);
        await fixture.Invoke(() => mounted.Component.PlacePageControl("Button", null, card.Id, null));
        await fixture.Invoke(() => mounted.Component.PlacePageControl("TextBox", null, card.Id, null));
        var button = page.Controls.Single(c => c.Kind == ControlKind.Button);
        var input = page.Controls.Single(c => c.Kind == ControlKind.TextBox);
        Assert.AreEqual(card.Id, button.ParentId);
        Assert.AreEqual(card.Id, input.ParentId);
        Assert.IsTrue(button.ColumnSpan is >= 2 and <= 4);
        Assert.IsTrue(input.ColumnSpan is >= 4 and <= 6);
        await fixture.Invoke(() => mounted.Component.PlacePageControl(null, button.Id, card.Id, null));
        CollectionAssert.AreEqual(new[] { input.Id, button.Id }, page.Controls.Where(c => c.ParentId == card.Id).Select(c => c.Id).ToArray());
        await fixture.Invoke(() => mounted.Component.PlacePageControl(null, button.Id, card.Id, input.Id));
        CollectionAssert.AreEqual(new[] { button.Id, input.Id }, page.Controls.Where(c => c.ParentId == card.Id).Select(c => c.Id).ToArray());
        Assert.IsTrue(page.Controls.Where(c => c.ParentId == card.Id).All(c => c.ColumnSpan is >= 1 and <= 12));
    }

    [TestMethod]
    public async Task InvalidInputRendersAnErrorAndDoesNotRecurseOrMutate()
    {
        await using var fixture = new Fixture();
        var page = PageDocument.CreateEmpty();
        var control = PageDocument.NewControl(ControlKind.Panel, "Panel1", 0, 0);
        control.ParentId = control.Id; page.Controls.Add(control);
        var json = page.ToJson();
        var mounted = await fixture.Mount(page);
        Assert.IsNotEmpty(mounted.Component.Validate());
        await fixture.Invoke(() => mounted.Component.AddControl("Button", 0, 0));
        Assert.AreEqual(json, page.ToJson());
        Assert.HasCount(0, fixture.Renderer.Errors);
    }

    [TestMethod]
    public void LegacyAssemblyQualifiedTypesResolveToTheirForwardedImplementations()
    {
        Assert.AreEqual(typeof(FsControl), Type.GetType("BlazorStudio.Core.Runtime.FsControl, BlazorStudio.Core", throwOnError:true));
        Assert.AreEqual(typeof(PageDocument), Type.GetType("BlazorStudio.Core.Services.PageDocument, BlazorStudio.Core", throwOnError:true));
    }

    [TestMethod]
    public async Task ExtractedCanvasPreservesLegacyResizeHandles()
    {
        await using var fixture = new Fixture();
        var page = PageDocument.CreateSample();
        var mounted = await fixture.Mount(page);
        await fixture.Invoke(() => mounted.Component.Select(page.Controls.First().Id));
        CollectionAssert.AreEquivalent(new[] { "nw", "n", "ne", "e", "se", "s", "sw", "w" }, await fixture.Renderer.Attributes(mounted.Id, "data-dir"));
    }

    [TestMethod]
    public void PreviewCssIsScopedAndNeverChangesTheSavedOrGeneratedCss()
    {
        const string css = "body, nav, :root { color:red } @media (max-width:600px) { .card:is(.a,.b), [data-x='a,b'] { color:blue } } @import url('evil.css'); @keyframes spin { to { opacity:0 } }";
        var scoped = DesignerCssScope.Create(css, "vfd-test", out var warnings);
        StringAssert.Contains(scoped, "[data-designer-scope=\"vfd-test\"] [data-designer-preview] body");
        StringAssert.Contains(scoped, "[data-designer-scope=\"vfd-test\"] [data-designer-preview] nav");
        StringAssert.Contains(scoped, ".card:is(.a,.b)");
        Assert.DoesNotContain("@import", scoped); Assert.DoesNotContain("@keyframes", scoped);
        Assert.HasCount(2, warnings);
        var page = PageDocument.CreateHomePage();
        var original = page.ToJson(); var export = page.Css;
        DesignerCssScope.Create(page.Css, "another-instance", out var defaultsWarnings);
        Assert.HasCount(0, defaultsWarnings);
        Assert.AreEqual(original, page.ToJson()); Assert.AreEqual(export, page.Css);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider provider;
        public FakeJs Js { get; } = new();
        public TestRenderer Renderer { get; }
        public Fixture()
        {
            provider = new ServiceCollection().AddLogging().AddSingleton<IJSRuntime>(Js).BuildServiceProvider();
            Renderer = new TestRenderer(provider);
        }
        public Task Invoke(Func<Task> action) => Renderer.Dispatcher.InvokeAsync(action);
        public async Task<(VisualFormDesigner Component, int Id)> Mount(PageDocument document, Dictionary<string, object?>? values = null)
        {
            values ??= new();
            values[nameof(VisualFormDesigner.Document)] = document;
            return await Renderer.Mount(values);
        }
        public async ValueTask DisposeAsync()
        {
            await Renderer.DisposeAsync();
            await provider.DisposeAsync();
            Assert.HasCount(0, Renderer.Errors);
        }
    }

    private sealed class TestRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        public List<Exception> Errors { get; } = [];
        public VisualFormDesigner? LastComponent { get; private set; }
        protected override void HandleException(Exception exception) => Errors.Add(exception);
        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
        public Task<(VisualFormDesigner Component, int Id)> Mount(Dictionary<string, object?> values) => Dispatcher.InvokeAsync(async () =>
        {
            var component = (VisualFormDesigner)InstantiateComponent(typeof(VisualFormDesigner));
            LastComponent = component;
            var id = AssignRootComponentId(component);
            await RenderRootComponentAsync(id, ParameterView.FromDictionary(values));
            return (component, id);
        });
        public Task Parameters(int id, Dictionary<string, object?> values) =>
            Dispatcher.InvokeAsync(() => RenderRootComponentAsync(id, ParameterView.FromDictionary(values)));

        public Task<string[]> Attributes(int id, string name) => Dispatcher.InvokeAsync(() =>
        {
            var values = new List<string>();
            void Visit(int componentId)
            {
                var frames = GetCurrentRenderTreeFrames(componentId);
                foreach (var frame in frames.Array.Take(frames.Count))
                {
                    if (frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == name)
                        values.Add(frame.AttributeValue?.ToString() ?? "");
                    if (frame.FrameType == RenderTreeFrameType.Component) Visit(frame.ComponentId);
                }
            }
            Visit(id);
            return values.ToArray();
        });

        public Task Send(int id, string attribute, string value, string eventName, EventArgs args) => Dispatcher.InvokeAsync(async () =>
        {
            ulong? Find(int componentId)
            {
                var frames = GetCurrentRenderTreeFrames(componentId);
                for (var i = 0; i < frames.Count; i++)
                {
                    if (frames.Array[i].FrameType == RenderTreeFrameType.Component)
                    { var nested = Find(frames.Array[i].ComponentId); if (nested is not null) return nested; }
                    if (frames.Array[i].FrameType != RenderTreeFrameType.Element) continue;
                    var attributes = frames.Array.Skip(i + 1).TakeWhile(f => f.FrameType == RenderTreeFrameType.Attribute).ToArray();
                    if (attributes.Any(f => f.AttributeName == attribute && (f.AttributeValue?.ToString() ?? "") == value))
                        return attributes.Single(f => f.AttributeName == eventName).AttributeEventHandlerId;
                }
                return null;
            }
            var handler = Find(id);
            Assert.IsNotNull(handler, "No matching component event: " + attribute + "=" + value);
            await DispatchEventAsync(handler.Value, null, args);
        });
    }

    private sealed class FakeJs : IJSRuntime
    {
        public List<FakeModule> Modules { get; } = [];
        public bool DelayImport;
        public TaskCompletionSource<bool> ImportStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IJSObjectReference> CompleteImport { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, CancellationToken.None, args);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Assert.AreEqual("import", identifier);
            var module = new FakeModule(); Modules.Add(module);
            ImportStarted.TrySetResult(true);
            if (DelayImport) return new ValueTask<TValue>(WaitForImport<TValue>());
            return ValueTask.FromResult((TValue)(object)module);
        }
        private async Task<TValue> WaitForImport<TValue>() => (TValue)(object)await CompleteImport.Task;
    }

    private sealed class FakeModule : IJSObjectReference
    {
        public int Mounts, Unmounts;
        public bool Disposed;
        public bool ThrowOnUnmount;
        public ElementReference Root;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, CancellationToken.None, args);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            if (identifier == "mount") { Mounts++; Root = (ElementReference)args![0]!; }
            if (identifier == "dispose") { Unmounts++; if (ThrowOnUnmount) throw new JSException("DOM is no longer available"); }
            return ValueTask.FromResult(default(TValue)!);
        }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
#pragma warning restore BL0006
