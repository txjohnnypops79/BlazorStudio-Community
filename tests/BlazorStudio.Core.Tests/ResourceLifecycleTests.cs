using System.Reflection;
using System.Runtime.Loader;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace BlazorStudio.Core.Tests;

#pragma warning disable BL0006
[TestClass]
[DoNotParallelize] // These tests inspect process-wide assembly contexts, so other preview compilations must not overlap.
public sealed class ResourceLifecycleTests
{
    [TestMethod]
    public async Task EditorClosingDuringCreationReleasesItsReferenceEvenIfJsCleanupFails()
    {
        await using var fixture = new Fixture(); fixture.Js.DelayEditor = true; fixture.Js.FailEditorDispose = true;
        var mounting = fixture.Renderer.Mount<CodeEditor>(new() { ["Id"] = "pending-editor" });
        await fixture.Js.EditorStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var editor = (CodeEditor)fixture.Renderer.Last!;
        await fixture.Invoke(async () => await editor.DisposeAsync());
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = fixture.Js.EditorReference!.Value);
        fixture.Js.EditorComplete.SetResult(); await mounting;
        Assert.IsFalse((bool)typeof(CodeEditor).GetField("_created", Hidden)!.GetValue(editor)!);
        await fixture.Invoke(async () => await editor.DisposeAsync());
        Assert.AreEqual(1, fixture.Js.EditorDisposals);
    }

    [TestMethod]
    public async Task NativeDesignerReleasesModuleAndReferenceWhenUnmountFails()
    {
        await using var fixture = new Fixture();
        var mounted = await fixture.Renderer.Mount<HeadlessNativeDesigner>([]);
        fixture.Js.Module.FailUnmount = true;
        await fixture.Invoke(async () => await mounted.Component.DisposeAsync());
        Assert.IsTrue(fixture.Js.Module.Disposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = fixture.Js.Module.NativeReference!.Value);
    }

    [TestMethod]
    public async Task DeletingAControlWithCodeAsksFirstAndUndoRestoresIt()
    {
        const string source = "<div><p>Static</p><button disabled=\"@busy\">@if (busy) { <span>Wait</span> } Login</button></div>\n@code { bool busy; }";
        var document = await NativeRazorDocument.OpenAsync(source, "Login.razor");
        await using var fixture = new Fixture();
        var (designer, _) = await fixture.Renderer.Mount<HeadlessNativeDesigner>(new() { [nameof(NativeRazorDesigner.Document)] = document });
        object? Pending() => typeof(NativeRazorDesigner).GetField("pendingDelete", Hidden)!.GetValue(designer);
        Task Call(string name) => (Task)typeof(NativeRazorDesigner).GetMethod(name, Hidden)!.Invoke(designer, null)!;

        // Static markup is deleted at once.
        await fixture.Invoke(() => designer.SelectNative(document.Elements.Single(e => e.Tag == "p").Id));
        await fixture.Invoke(designer.DeleteNative);
        Assert.IsNull(Pending());
        Assert.DoesNotContain("<p>Static</p>", document.Text);
        await fixture.Invoke(document.UndoAsync);
        Assert.AreEqual(source, document.Text);

        // Code waits for confirmation. Cancel keeps everything.
        await fixture.Invoke(() => designer.SelectNative(document.Elements.Single(e => e.Tag == "button").Id));
        await fixture.Invoke(designer.DeleteNative);
        Assert.IsNotNull(Pending());
        Assert.AreEqual(source, document.Text);
        await fixture.Invoke(() => Call("CancelDelete"));
        Assert.IsNull(Pending());
        Assert.AreEqual(source, document.Text);

        // Confirm removes the control with its code, and one Undo brings both back.
        await fixture.Invoke(() => designer.SelectNative(document.Elements.Single(e => e.Tag == "button").Id));
        await fixture.Invoke(designer.DeleteNative);
        await fixture.Invoke(() => Call("ConfirmDeleteAsync"));
        Assert.DoesNotContain("<button", document.Text);
        StringAssert.Contains(document.Text, "@code { bool busy; }");
        await fixture.Invoke(document.UndoAsync);
        Assert.AreEqual(source, document.Text);
    }

    [TestMethod]
    public async Task StudioReleasesShellReturnedAfterTheComponentCloses()
    {
        await using var fixture = new Fixture(); fixture.Js.DelayShell = true;
        var mounting = fixture.Renderer.Mount<HeadlessStudio>([]);
        await fixture.Js.ShellStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Invoke(async () => await ((Studio)fixture.Renderer.Last!).DisposeAsync());
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = fixture.Js.StudioReference!.Value);
        fixture.Js.ShellComplete.SetResult(); await mounting;
        await fixture.Invoke(() => Task.CompletedTask);
        Assert.IsTrue(fixture.Js.Module.Disposed);
        Assert.AreEqual(1, fixture.Js.Module.Unmounts);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreviewStartupFailureOrNavigationUnloadsTheCompilation(bool failStartup)
    {
        await using var fixture = new Fixture(); fixture.Js.DelayScript = true;
        var mounted = await fixture.Renderer.Mount<HeadlessStudio>([]);
        typeof(Studio).GetField("showWelcome", Hidden)!.SetValue(mounted.Component, false);
        var before = AssemblyLoadContext.All.ToHashSet(); var unloaded = false;
        fixture.Js.BeforeScript = () =>
        {
            var context = AssemblyLoadContext.All.Single(c => c.Name == "BlazorStudioPreview" && !before.Contains(c));
            context.Unloading += _ => unloaded = true;
        };
        var running = fixture.Invoke(() => mounted.Component.KeyAction("run", false));
        await Task.WhenAny(running, fixture.Js.ScriptStarted.Task).WaitAsync(TimeSpan.FromSeconds(15));
        if (running.IsCompleted)
        {
            await running;
            Assert.Fail("Preview did not reach script startup: " + typeof(Studio).GetField("status", Hidden)!.GetValue(mounted.Component) + " " +
                string.Join("; ", ((System.Collections.IEnumerable)typeof(Studio).GetField("output", Hidden)!.GetValue(mounted.Component)!).Cast<object>()));
        }
        if (failStartup) fixture.Js.ScriptComplete.SetException(new JSException("Browser startup failed"));
        else
        {
            await fixture.Invoke(async () => await mounted.Component.DisposeAsync());
            fixture.Js.ScriptComplete.SetResult();
        }
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(unloaded, "A preview that never became active must request assembly unloading.");
        Assert.IsNull(typeof(Studio).GetField("previewCompilation", Hidden)!.GetValue(mounted.Component));
        Assert.IsFalse((bool)typeof(Studio).GetField("running", Hidden)!.GetValue(mounted.Component)!);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PageFinishingItsLoadAfterDisposalDoesNotCallTheHost(bool failLoad)
    {
        await using var fixture = new Fixture();
        var notifications = 0;
        var mounting = fixture.Renderer.Mount<PendingPage>(new() { ["OnRuntimeError"] = (Action<string>)(_ => notifications++) });
        await fixture.Renderer.Dispatcher.InvokeAsync(() => Task.CompletedTask);
        var page = (PendingPage)fixture.Renderer.Last!;
        await page.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Invoke(() => { page.Dispose(); return Task.CompletedTask; });
        if (failLoad) page.Complete.SetException(new InvalidOperationException("Late application error"));
        else page.Complete.SetResult();
        await mounting;
        Assert.AreEqual(0, notifications); Assert.IsNull(page.OnRuntimeError); Assert.IsNull(page.OnNavigate);
    }

    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    // Keep lifecycle tests independent of the IDE layout and unrelated tools. The real startup/disposal methods still run.
    public sealed class HeadlessStudio : Studio { protected override void BuildRenderTree(RenderTreeBuilder builder) { } }
    public sealed class HeadlessNativeDesigner : NativeRazorDesigner { protected override void BuildRenderTree(RenderTreeBuilder builder) { } }
    public sealed class PendingPage : PageBase
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task OnLoadAsync() { Started.SetResult(); return Complete.Task; }
        protected override void BuildRenderTree(RenderTreeBuilder builder) { }
    }
    sealed class Fixture : IAsyncDisposable
    {
        readonly ServiceProvider provider;
        public FakeJs Js { get; } = new(); public TestRenderer Renderer { get; }
        public Fixture()
        {
            provider = new ServiceCollection().AddLogging().AddSingleton<IJSRuntime>(Js)
                .AddSingleton<IProjectFiles, NoFiles>().AddSingleton<IWorkspaceExecution, DotNetWorkspaceExecution>()
                .AddSingleton<IWorkspaceService>(new DotNetWorkspaceService(Path.GetTempPath(), new NoDialog(), true)).BuildServiceProvider();
            Renderer = new(provider);
        }
        public Task Invoke(Func<Task> action) => Renderer.Dispatcher.InvokeAsync(action);
        public async ValueTask DisposeAsync()
        {
            await Renderer.DisposeAsync(); await provider.DisposeAsync();
            Assert.IsEmpty(Renderer.Errors, string.Join("\n", Renderer.Errors));
        }
    }
    sealed class TestRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        public List<Exception> Errors { get; } = []; public IComponent? Last;
        protected override void HandleException(Exception exception) => Errors.Add(exception);
        protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;
        public Task<(T Component, int Id)> Mount<T>(Dictionary<string, object?> values) where T : IComponent => Dispatcher.InvokeAsync(async () =>
        {
            var component = (T)InstantiateComponent(typeof(T)); Last = component;
            var id = AssignRootComponentId(component);
            await RenderRootComponentAsync(id, ParameterView.FromDictionary(values)); return (component, id);
        });
    }
    sealed class FakeJs : IJSRuntime
    {
        public bool DelayEditor, FailEditorDispose, DelayShell, DelayScript;
        public int EditorDisposals; public Action? BeforeScript;
        public FakeModule Module { get; } = new();
        public DotNetObjectReference<CodeEditor>? EditorReference;
        public DotNetObjectReference<Studio>? StudioReference;
        public TaskCompletionSource EditorStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource EditorComplete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ShellStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ShellComplete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ScriptStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ScriptComplete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask<T> InvokeAsync<T>(string name, object?[]? args) => InvokeAsync<T>(name, CancellationToken.None, args);
        public ValueTask<T> InvokeAsync<T>(string name, CancellationToken token, object?[]? args)
        {
            if (name == "import") return ValueTask.FromResult((T)(object)Module);
            if (name == "blazorStudio.init")
            {
                StudioReference = (DotNetObjectReference<Studio>)args![0]!; ShellStarted.TrySetResult();
                return DelayShell ? new(Wait<T>(ShellComplete.Task, Module)) : ValueTask.FromResult((T)(object)Module);
            }
            if (name == "fsEditor.create")
            {
                EditorReference = (DotNetObjectReference<CodeEditor>)args![4]!; EditorStarted.TrySetResult();
                if (DelayEditor) return new(Wait<T>(EditorComplete.Task));
            }
            if (name == "fsEditor.dispose") { EditorDisposals++; if (FailEditorDispose) throw new JSDisconnectedException("Browser closed"); }
            if (name == "blazorStudioRuntime.loadUserScript")
            {
                BeforeScript?.Invoke(); ScriptStarted.TrySetResult();
                if (DelayScript) return new(Wait<T>(ScriptComplete.Task));
            }
            return ValueTask.FromResult(default(T)!);
        }
        static async Task<T> Wait<T>(Task task, object? result = null) { await task; return result is null ? default! : (T)result; }
    }
    sealed class FakeModule : IJSObjectReference
    {
        public bool FailUnmount, Disposed; public int Unmounts;
        public DotNetObjectReference<NativeRazorDesigner>? NativeReference;
        public ValueTask<T> InvokeAsync<T>(string name, object?[]? args) => InvokeAsync<T>(name, CancellationToken.None, args);
        public ValueTask<T> InvokeAsync<T>(string name, CancellationToken token, object?[]? args)
        {
            if (name == "mount") NativeReference = (DotNetObjectReference<NativeRazorDesigner>)args![2]!;
            if (name == "dispose") { Unmounts++; if (FailUnmount) throw new JSException("DOM is no longer available"); }
            return ValueTask.FromResult(default(T)!);
        }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
    sealed class NoFiles : IProjectFiles
    {
        public Task<OpenedProject?> OpenAsync() => Task.FromResult<OpenedProject?>(null);
        public Task<string?> SaveAsync(string json, string? currentPath, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> ExportAsync(string pageName, IReadOnlyDictionary<string, string> files) => Task.FromResult<string?>(null);
    }
    sealed class NoDialog : IWorkspaceDialog
    {
        public bool IsAvailable => false;
        public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
#pragma warning restore BL0006
