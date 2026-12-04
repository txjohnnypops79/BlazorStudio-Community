using System.Text.Json;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;
using BlazorStudio.Designer;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

[assembly: DoNotParallelize]
namespace BlazorStudio.Designer.Tests;

#pragma warning disable BL0006
[TestClass]
public sealed class EmbeddedDesignerTests
{
    [TestMethod]
    public async Task FailedJsCleanupStillReleasesTheModuleAndDotNetReference()
    {
        await using var fixture = new Fixture();
        var mounted = await fixture.Mount(Empty()); var module = fixture.Js.Modules.Single();
        module.ThrowOnUnmount = true;
        await fixture.Invoke(async () => await mounted.Component.DisposeAsync());
        Assert.IsTrue(module.Disposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = module.Reference!.Value);
    }
    [TestMethod]
    public async Task InvalidReplacementCannotSaveThePreviousDocumentUnderANewKey()
    {
        await using var fixture = new Fixture(); var saves = new List<DesignerSaveContext>();
        var mounted = await fixture.Mount(Empty(), new() { ["DocumentKey"] = "first", ["SaveRequested"] = Callback<DesignerSaveContext>(saves.Add) });
        await fixture.Renderer.Parameters(mounted.Id, new() { ["DocumentKey"] = "second", ["Document"] = new DesignerDefinition { Controls = null! } });
        await fixture.Invoke(mounted.Component.SaveAsync);
        Assert.IsEmpty(saves);
        StringAssert.Contains(await fixture.Renderer.Text(mounted.Id), "invalid");
    }
    [TestMethod]
    public async Task DelayedPermissionCannotApplyAnOldEditToTheNewDocument()
    {
        await using var fixture = new Fixture(); var policy = new PendingEditPolicy();
        var changes = new List<DesignerDefinition>();
        var mounted = await fixture.Mount(Empty(), new() { ["Permissions"] = policy, ["DocumentChanged"] = Callback<DesignerDefinition>(changes.Add) });
        policy.DelayNextEdit = true;
        var adding = fixture.Invoke(() => mounted.Component.AddAsync("builtin:Button"));
        await policy.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Renderer.Parameters(mounted.Id, new() { ["Document"] = new DesignerDefinition { Title = "New document" } });
        policy.Release.SetResult(true); await adding;
        Assert.IsEmpty(changes);
        StringAssert.Contains(await fixture.Renderer.Text(mounted.Id), "New document");
    }
    [TestMethod]
    public async Task ChangingDocumentKeyDuringLoadDoesNotNotifyTheHostWithThePreviousDocument()
    {
        await using var fixture = new Fixture();
        var store = new SwitchingStore(); var loaded = new List<DesignerDefinition>();
        var mounting = fixture.Mount(null, new() { ["DocumentKey"] = "first", ["Persistence"] = store, ["Loaded"] = Callback<DesignerDefinition>(loaded.Add) });
        await store.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Renderer.Parameters(fixture.Renderer.LastId, new() { ["DocumentKey"] = "second" });
        store.Release.SetResult(new() { Title = "Previous document" });
        var mounted = await mounting.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Invoke(() => Task.CompletedTask);
        Assert.HasCount(1, loaded);
        Assert.AreEqual("Current document", loaded.Single().Title);
        StringAssert.Contains(await fixture.Renderer.Text(mounted.Id), "Current document");
    }

    [TestMethod]
    public async Task SwitchingDocumentsDuringSaveValidationCannotSaveOldContentUnderTheNewKey()
    {
        await using var fixture = new Fixture();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<DesignerIssue>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saves = new List<DesignerSaveContext>();
        var mounted = await fixture.Mount(Empty(), new()
        {
            ["DocumentKey"] = "first",
            ["SaveRequested"] = Callback<DesignerSaveContext>(saves.Add),
            ["ValidateDocument"] = (Func<DesignerDefinition, CancellationToken, Task<IReadOnlyList<DesignerIssue>>>)((_, _) => { started.SetResult(); return release.Task; })
        });
        var saving = fixture.Invoke(mounted.Component.SaveAsync);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Renderer.Parameters(mounted.Id, new() { ["DocumentKey"] = "second", ["Document"] = new DesignerDefinition { Title = "Current document" } });
        release.SetResult([]); await saving;
        Assert.IsEmpty(saves);
        StringAssert.Contains(await fixture.Renderer.Text(mounted.Id), "Current document");
    }
    static readonly IDesignerComponentCatalog Catalog = new DesignerCatalogBuilder().AddAction("notify", "Notify")
        .Add<ApprovedWidget>("test:widget", "Approved widget", r =>
        { r.Parameter("Caption").DefaultValue = DesignerValues.Json("Warehouse"); r.Parameter("Count").Minimum = 0; r.Parameter("Count").Maximum = 50; }).Build();
    static DesignerDefinition Empty() => new() { Title = "Test page" };
    static DesignerDefinition Custom() => new() { Controls = [new FsControl { Name = "Widget1", Kind = ControlKind.Panel, CustomComponent = new() { ComponentId = "test:widget", Parameters = new() { ["Caption"] = DesignerValues.Json("Warehouse"), ["Count"] = DesignerValues.Json(3) }, Events = new() { ["Changed"] = "notify" } } }] };
    static EventCallback<T> Callback<T>(Action<T> action) => EventCallback.Factory.Create(new object(), action);

    [TestMethod]
    public void ForwardedDesignerTypesAndDependencyFreeContractsKeepTheirIdentity()
    {
        Assert.AreEqual(typeof(FsControl),Type.GetType("BlazorStudio.Core.Runtime.FsControl, BlazorStudio.Designer",throwOnError:true));
        Assert.AreEqual(typeof(DesignerDefinition),Type.GetType("BlazorStudio.Designer.DesignerDefinition, BlazorStudio.Designer",throwOnError:true));
        Assert.AreEqual("BlazorStudio.Contracts",typeof(DesignerDefinition).Assembly.GetName().Name);
        Assert.IsFalse(typeof(DesignerDefinition).Assembly.GetReferencedAssemblies().Any(a=>a.Name!.StartsWith("Microsoft.AspNetCore",StringComparison.Ordinal)||a.Name!.Contains("CodeAnalysis")));
    }
    [TestMethod]
    public async Task MountAndIdempotentDisposalNeedNoIdeServices()
    {
        await using var f = new Fixture(); var input = Empty(); var original = input.ToJson();
        var mounted = await f.Mount(input);
        Assert.AreEqual(original, input.ToJson()); Assert.AreEqual(1, f.Js.Modules.Single().Mounts);
        await f.Invoke(async () => await mounted.Component.DisposeAsync());
        await f.Invoke(async () => await mounted.Component.DisposeAsync());
        Assert.AreEqual(1, f.Js.Modules.Single().Unmounts); Assert.IsTrue(f.Js.Modules.Single().Disposed);
        Assert.IsFalse(typeof(EmbeddedFormDesigner).Assembly.GetReferencedAssemblies().Any(a => a.Name!.Contains("CodeAnalysis") || a.Name == "BlazorStudio.Core"));
    }
    [TestMethod]
    public async Task DisposalDuringImportDoesNotMountOrLeak()
    {
        await using var f = new Fixture(); f.Js.Delayed = true;
        var mounting = f.Mount(Empty()); await f.Js.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var disposal = f.Invoke(async () => await ((EmbeddedFormDesigner)f.Renderer.Last!).DisposeAsync());
        f.Js.Complete.SetResult(f.Js.Modules.Single()); await disposal; await mounting;
        Assert.AreEqual(0, f.Js.Modules.Single().Mounts); Assert.IsTrue(f.Js.Modules.Single().Disposed);
    }
    [TestMethod]
    public async Task SharedInputIsClonedAndTwoInstancesHaveIndependentHistorySelectionAndLifecycle()
    {
        await using var f = new Fixture(); var document = Empty(); DesignerDefinition? first = null, second = null; string? selection = null;
        var a = await f.Mount(document, new() { ["DocumentChanged"] = Callback<DesignerDefinition>(d => first = d), ["SelectionChanged"] = Callback<string?>(id => selection = id) });
        var b = await f.Mount(document, new() { ["DocumentChanged"] = Callback<DesignerDefinition>(d => second = d) });
        await f.Invoke(() => a.Component.PlacePageControl("Button", null, null, null));
        Assert.HasCount(1, first!.Controls); Assert.AreEqual(first.Controls[0].Id, selection); Assert.IsNull(second); Assert.IsEmpty(document.Controls);
        first.Controls[0].Text = "Consumer mutation";
        await f.Invoke(a.Component.UndoAsync); Assert.IsEmpty(first.Controls); Assert.IsNull(selection);
        await f.Invoke(a.Component.RedoAsync); Assert.AreNotEqual("Consumer mutation", first.Controls[0].Text);
        await f.Invoke(() => b.Component.AddAsync("builtin:TextBox"));
        Assert.AreNotEqual(f.Js.Modules[0].Root.Id, f.Js.Modules[1].Root.Id);
        await f.Invoke(async () => await a.Component.DisposeAsync());
        await f.Invoke(() => b.Component.AddAsync("builtin:Button")); Assert.HasCount(2, second!.Controls);
        Assert.AreEqual(0, f.Js.Modules[1].Unmounts);
    }
    [TestMethod]
    public async Task PropertiesSelectionDeletionAndHistoryNotifyAndPreserveSiblingData()
    {
        await using var f = new Fixture(); DesignerDefinition? current = null;
        var a = await f.Mount(Custom(), new() { ["ComponentCatalog"] = Catalog, ["DocumentChanged"] = Callback<DesignerDefinition>(d => current = d) });
        await f.Invoke(() => a.Component.AddAsync("builtin:Button"));
        var button = current!.Controls.Last(); var widgetJson = JsonSerializer.Serialize(current.Controls[0]);
        button.Text = "Save stock"; await f.Invoke(() => a.Component.UpdateControlAsync(button));
        Assert.AreEqual("Save stock", current.Controls.Last().Text);
        await f.Invoke(() => a.Component.Select(button.Id)); await f.Invoke(a.Component.DeleteAsync);
        Assert.HasCount(1, current.Controls); Assert.AreEqual(widgetJson, JsonSerializer.Serialize(current.Controls[0]));
        await f.Invoke(a.Component.UndoAsync); Assert.AreEqual("Save stock", current.Controls.Last().Text);
        await f.Invoke(a.Component.UndoAsync); Assert.AreNotEqual("Save stock", current.Controls.Last().Text);
    }
    [TestMethod]
    public async Task ReplacingInputResetsHistoryAndKeepsCallerOwnedDataIntact()
    {
        await using var f = new Fixture(); var a = await f.Mount(Empty());
        await f.Invoke(() => a.Component.AddAsync("builtin:Button"));
        var replacement = Custom(); var json = replacement.ToJson();
        await f.Renderer.Parameters(a.Id, new() { ["Document"] = replacement, ["ComponentCatalog"] = Catalog });
        await f.Invoke(a.Component.UndoAsync); Assert.AreEqual(json, replacement.ToJson());
        Assert.AreEqual(1, f.Js.Modules.Single().Mounts);
    }
    [TestMethod]
    public async Task ReadOnlyAndAllowedComponentsAreEnforcedOnDotNetInterop()
    {
        await using var f = new Fixture(); int changes = 0;
        var a = await f.Mount(Empty(), new() { ["ReadOnly"] = true, ["DocumentChanged"] = Callback<DesignerDefinition>(_ => changes++) });
        await f.Invoke(() => a.Component.AddControl("Button", 0, 0)); await f.Invoke(() => a.Component.KeyAction("delete", false)); Assert.AreEqual(0, changes);
        await f.Renderer.Parameters(a.Id, new() { ["ReadOnly"] = false, ["AllowedComponents"] = new[] { "builtin:TextBox", "builtin:Tabs" } });
        await f.Invoke(() => a.Component.AddAsync("builtin:Button")); await f.Invoke(() => a.Component.AddAsync("builtin:Tabs")); Assert.AreEqual(0, changes);
        await f.Invoke(() => a.Component.AddAsync("builtin:TextBox")); Assert.AreEqual(1, changes);
    }
    [TestMethod]
    public async Task PermissionsAreRecheckedBeforeEditsAndSave()
    {
        await using var f = new Fixture(); var policy = new Policy(); int changes = 0, saves = 0;
        var a = await f.Mount(Empty(), new() { ["Permissions"] = policy, ["DocumentChanged"] = Callback<DesignerDefinition>(_ => changes++), ["SaveRequested"] = Callback<DesignerSaveContext>(_ => saves++) });
        policy.Denied = DesignerOperation.Add; await f.Invoke(() => a.Component.AddAsync("builtin:Button")); Assert.AreEqual(0, changes);
        policy.Denied = null; await f.Invoke(() => a.Component.AddAsync("builtin:Button")); Assert.AreEqual(1, changes);
        policy.Denied = DesignerOperation.Save; await f.Invoke(a.Component.SaveAsync); Assert.AreEqual(0, saves);
    }
    [TestMethod]
    public async Task PersistenceFailuresKeepEditsAndAllowRetryAndCallbacksOwnPersistence()
    {
        await using var f = new Fixture(); var store = new Store { ThrowOnSave = true }; var failures = new List<DesignerFailure>(); DesignerDefinition? saved = null;
        var a = await f.Mount(null, new() { ["DocumentKey"] = "one", ["Persistence"] = store, ["Error"] = Callback<DesignerFailure>(failures.Add), ["Saved"] = Callback<DesignerDefinition>(d => saved = d) });
        await f.Invoke(() => a.Component.AddAsync("builtin:Button")); await f.Invoke(a.Component.SaveAsync);
        Assert.IsNull(saved); Assert.AreEqual("save", failures.Single().Operation);
        store.ThrowOnSave = false; await f.Invoke(a.Component.SaveAsync); Assert.HasCount(1, saved!.Controls);
        int callbacks = 0; await f.Renderer.Parameters(a.Id, new() { ["SaveRequested"] = Callback<DesignerSaveContext>(_ => callbacks++) });
        await f.Invoke(a.Component.SaveAsync); Assert.AreEqual(1, callbacks); Assert.AreEqual(2, store.SaveAttempts);
    }
    [TestMethod]
    public async Task HostValidationCanBlockSaveWithoutDiscardingEdits()
    {
        await using var f = new Fixture(); int saves = 0;
        var a = await f.Mount(Empty(), new() { ["SaveRequested"] = Callback<DesignerSaveContext>(_ => saves++), ["ValidateDocument"] = (Func<DesignerDefinition, CancellationToken, Task<IReadOnlyList<DesignerIssue>>> )((_, _) => Task.FromResult<IReadOnlyList<DesignerIssue>>([new("business-rule", "Choose a location.")])) });
        await f.Invoke(() => a.Component.AddAsync("builtin:Button")); await f.Invoke(a.Component.SaveAsync); Assert.AreEqual(0, saves);
        StringAssert.Contains(await f.Renderer.Text(a.Id), "Resolve validation errors");
    }
    [TestMethod]
    public async Task MissingRegistrationIsAnInertPlaceholderAndRoundTripsData()
    {
        await using var f = new Fixture(); var input = Custom(); DesignerDefinition? saved = null;
        var a = await f.Mount(input, new() { ["SaveRequested"] = Callback<DesignerSaveContext>(c => saved = c.Document) });
        StringAssert.Contains(await f.Renderer.Text(a.Id), "Unavailable component"); await f.Invoke(a.Component.SaveAsync);
        Assert.AreEqual(input.ToJson(), saved!.ToJson());
        var view = await f.Renderer.Mount<DesignerDefinitionView>(new() { ["Document"] = input });
        StringAssert.Contains(await f.Renderer.Text(view.Id), "Unavailable component");
    }
    [TestMethod]
    public async Task ApprovedRuntimeRenderingUsesHostServicesTypedParametersChildrenAndCallbacks()
    {
        await using var f = new Fixture(); DesignerActionContext? called = null; var input = Custom();
        input.Controls.Add(new() { Name = "Child1", Kind = ControlKind.Label, ParentId = input.Controls[0].Id, Text = "Nested content" });
        var a = await f.Renderer.Mount<DesignerDefinitionView>(new() { ["Document"] = input, ["ComponentCatalog"] = Catalog, ["ActionInvoked"] = Callback<DesignerActionContext>(c => called = c) });
        var text = await f.Renderer.Text(a.Id); StringAssert.Contains(text, "Warehouse:3:injected"); StringAssert.Contains(text, "Nested content");
        await f.Renderer.Send(a.Id, "data-widget", "approved", "onclick", new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        Assert.AreEqual("notify", called!.ActionId); Assert.AreEqual(4, called.Value!.Value.GetInt32());
        Assert.AreEqual(3, input.Controls[0].CustomComponent!.Parameters["Count"].GetInt32());
    }
    [TestMethod]
    public async Task RuntimePolicyBlocksActionAndHostFailuresStayInsideTheView()
    {
        await using var f = new Fixture(); var policy = new Policy { Denied = DesignerOperation.Execute }; int called = 0;
        var a = await f.Renderer.Mount<DesignerDefinitionView>(new() { ["Document"] = Custom(), ["ComponentCatalog"] = Catalog, ["Permissions"] = policy, ["ActionInvoked"] = Callback<DesignerActionContext>(_ => { called++; throw new IOException(); }) });
        await f.Renderer.Send(a.Id, "data-widget", "approved", "onclick", new MouseEventArgs()); Assert.AreEqual(0, called);
        policy.Denied = null; await f.Renderer.Send(a.Id, "data-widget", "approved", "onclick", new MouseEventArgs()); Assert.AreEqual(1, called);
        StringAssert.Contains(await f.Renderer.Text(a.Id), "host action failed");
    }
    [TestMethod]
    public void DiscoveryDoesNotInstantiateComponentsAndValidatesSupportedTypes()
    {
        var old = ApprovedWidget.Constructions;
        var c = new DesignerCatalogBuilder().Add<ApprovedWidget>("widget", "Widget").Build().Components.Last();
        Assert.AreEqual(old, ApprovedWidget.Constructions); Assert.IsTrue(c.AllowsChildContent);
        Assert.AreEqual(DesignerValueKind.Integer, c.Parameter("Count").Kind); Assert.AreEqual(typeof(int), c.Events.Single().ArgumentType);
        Assert.ThrowsExactly<InvalidDataException>(() => DesignerValues.Validate(Catalog.Components.Last().Parameter("Count"), DesignerValues.Json(-1)));
        Assert.ThrowsExactly<InvalidDataException>(() => DesignerValues.Validate(c.Parameter("Count"), DesignerValues.Json("3")));
    }
    [TestMethod]
    public void StrictCodeFreeJsonAndValidatorRejectExecutableOrUnsafeDefinitions()
    {
        Assert.ThrowsExactly<JsonException>(() => DesignerDefinition.FromJson("{\"Code\":\"malicious\"}"));
        Assert.ThrowsExactly<JsonException>(() => DesignerDefinition.FromJson("{\"Js\":\"alert(1)\"}"));
        foreach (var control in new FsControl[] {
            new() { Name="Unsafe", Kind=ControlKind.NavLink, Href="javascript:alert(1)" },
            new() { Name="Unsafe", Kind=ControlKind.Image, Src="//tracker.invalid/x" },
            new() { Name="Unsafe", Kind=ControlKind.Breadcrumbs, Items=["Bad|https://evil.invalid"] },
            new() { Name="Unsafe", Kind=ControlKind.Label, Style="position:fixed;inset:0" },
            new() { Name="Unsafe", Kind=ControlKind.Label, Binding=new() { Source="User.Secret" } },
            new() { Name="Unsafe", Kind=ControlKind.Button, OnClick="RunAnything()" }
        }) Assert.IsTrue(DesignerDefinitionValidator.Validate(new() { Controls=[control] }, Catalog).Any(i => i.IsError));
        Assert.IsFalse(DesignerDefinitionValidator.Validate(Custom(), Catalog).Any(i => i.IsError));
    }
    [TestMethod]
    public async Task DisposingWhileHostLoadIsPendingSuppressesLateDocumentCallbacks()
    {
        await using var f = new Fixture(); var store=new PendingStore(); int loaded=0;
        var mounting=f.Mount(null,new() { ["DocumentKey"]="pending", ["Persistence"]=store, ["Loaded"]=Callback<DesignerDefinition>(_=>loaded++) });
        await store.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await f.Invoke(async()=>await ((EmbeddedFormDesigner)f.Renderer.Last!).DisposeAsync());
        store.Complete.SetResult(Empty()); await mounting;
        Assert.AreEqual(0,loaded); Assert.AreEqual(1,f.Js.Modules.Single().Unmounts);
    }
    [TestMethod]
    public async Task LoadingFailureAndPermissionOutageDoNotCrashTheHost()
    {
        await using var f = new Fixture(); var errors = new List<DesignerFailure>();
        var a = await f.Mount(null, new() { ["DocumentKey"]="one", ["Persistence"]=new FailingStore(), ["Error"]=Callback<DesignerFailure>(errors.Add) });
        Assert.AreEqual("load", errors.Single().Operation);
        await f.Renderer.Parameters(a.Id,new() { ["Document"]=Empty(), ["Permissions"]=new FailingPolicy() });
        Assert.IsTrue(errors.Any(e=>e.Operation=="permission"));
    }
    [TestMethod]
    public async Task ComponentLifecycleFailureIsContainedByTheRuntimeErrorBoundary()
    {
        await using var f = new Fixture(); var catalog = new DesignerCatalogBuilder().Add<BrokenWidget>("broken","Broken").Build();
        var doc = new DesignerDefinition { Controls=[new() { Name="Broken1", Kind=ControlKind.Panel, CustomComponent=new() { ComponentId="broken" } }] };
        var view=await f.Renderer.Mount<DesignerDefinitionView>(new() { ["Document"]=doc, ["ComponentCatalog"]=catalog });
        StringAssert.Contains(await f.Renderer.Text(view.Id),"Check the host's services and configuration");
    }
    [TestMethod]
    public async Task NonNullableParameterWithoutASavedValueStillHasAnEditableInput()
    {
        await using var f = new Fixture();
        var parameter=new DesignerCatalogBuilder().Add<TypedWidget>("typed","Typed").Build().Components.Last().Parameter("Enabled");
        var editor=await f.Renderer.Mount<EmbeddedParameterEditor>(new() { ["Parameter"]=parameter, ["Value"]=DesignerValues.Json(null) });
        StringAssert.Contains(await f.Renderer.Text(editor.Id),"True");
        StringAssert.Contains(await f.Renderer.Text(editor.Id),"False");
    }
    [TestMethod]
    public void TypedParameterValidationSupportsNullableDecimalBooleanAndEnums()
    {
        var registration=new DesignerCatalogBuilder().Add<TypedWidget>("typed","Typed").Build().Components.Last();
        Assert.AreEqual(typeof(decimal?),registration.Parameter("Price").ValueType);
        DesignerValues.Validate(registration.Parameter("Price"),DesignerValues.Json(null));
        Assert.AreEqual(12.25m,DesignerValues.ToObject(registration.Parameter("Price"),DesignerValues.Json(12.25m)));
        Assert.IsTrue((bool)DesignerValues.ToObject(registration.Parameter("Enabled"),DesignerValues.Json(true))!);
        Assert.AreEqual(StockState.Ready,DesignerValues.ToObject(registration.Parameter("State"),DesignerValues.Json("Ready")));
        Assert.ThrowsExactly<InvalidDataException>(()=>DesignerValues.Validate(registration.Parameter("State"),DesignerValues.Json("Unknown")));
    }
    [TestMethod]
    public async Task ScopedStylesAndRuntimeIdsDoNotOverlapBetweenInstances()
    {
        await using var f = new Fixture(); var doc = new DesignerDefinition { Controls = [new() { Name="SharedName", Kind=ControlKind.TextBox }] };
        var a = await f.Renderer.Mount<DesignerDefinitionView>(new() { ["Document"]=doc }); var b = await f.Renderer.Mount<DesignerDefinitionView>(new() { ["Document"]=doc });
        Assert.IsFalse((await f.Renderer.Attributes(a.Id, "id")).Intersect(await f.Renderer.Attributes(b.Id, "id")).Any());
        var css = DesignerCssScope.Create("body,nav,:root{color:red}", "one", out _);
        Assert.AreEqual(3, css.Split("[data-designer-scope=\"one\"]").Length - 1);
    }

    public sealed class HostMessage { public string Text => "injected"; }
    public enum StockState { Pending,Ready }
    public sealed class TypedWidget : ComponentBase
    { [Parameter] public decimal? Price { get;set; } [Parameter] public bool Enabled { get;set; } [Parameter] public StockState State { get;set; } }
    public sealed class BrokenWidget : ComponentBase { protected override void OnInitialized()=>throw new InvalidOperationException("Missing host configuration"); }
    public sealed class ApprovedWidget : ComponentBase
    {
        public static int Constructions;
        public ApprovedWidget() => Constructions++;
        [Inject] public HostMessage Message { get; set; } = default!;
        [Parameter] public string Caption { get; set; } = "";
        [Parameter] public int Count { get; set; }
        [Parameter] public EventCallback<int> Changed { get; set; }
        [Parameter] public RenderFragment? ChildContent { get; set; }
        protected override void BuildRenderTree(RenderTreeBuilder b)
        { b.OpenElement(0,"button"); b.AddAttribute(1,"data-widget","approved"); b.AddAttribute(2,"onclick", EventCallback.Factory.Create(this, () => Changed.InvokeAsync(Count+1))); b.AddContent(3,Caption+":"+Count+":"+Message.Text); b.CloseElement(); b.AddContent(4,ChildContent); }
    }
    sealed class Policy : IDesignerPermissionService
    { public DesignerOperation? Denied; public ValueTask<bool> IsAllowedAsync(DesignerAccessContext context, CancellationToken cancellationToken=default) => ValueTask.FromResult(context.Operation != Denied); }
    sealed class PendingEditPolicy : IDesignerPermissionService
    {
        public bool DelayNextEdit;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask<bool> IsAllowedAsync(DesignerAccessContext context, CancellationToken cancellationToken = default)
        {
            if (context.Operation != DesignerOperation.Edit || !DelayNextEdit) return ValueTask.FromResult(true);
            DelayNextEdit = false; Started.SetResult(); return new(Release.Task);
        }
    }
    sealed class FailingPolicy : IDesignerPermissionService
    { public ValueTask<bool> IsAllowedAsync(DesignerAccessContext context,CancellationToken cancellationToken=default)=>throw new IOException(); }
    sealed class FailingStore : IDesignerDocumentStore
    { public Task<DesignerDefinition?> LoadAsync(string key,CancellationToken cancellationToken=default)=>throw new IOException(); public Task SaveAsync(string key,DesignerDefinition document,CancellationToken cancellationToken=default)=>throw new IOException(); }
    sealed class PendingStore : IDesignerDocumentStore
    {
        public TaskCompletionSource<bool> Started { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<DesignerDefinition?> Complete { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<DesignerDefinition?> LoadAsync(string key,CancellationToken cancellationToken=default) { Started.SetResult(true); return Complete.Task; }
        public Task SaveAsync(string key,DesignerDefinition document,CancellationToken cancellationToken=default)=>Task.CompletedTask;
    }
    sealed class SwitchingStore : IDesignerDocumentStore
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<DesignerDefinition?> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<DesignerDefinition?> LoadAsync(string key, CancellationToken cancellationToken = default)
        {
            if (key != "first") return Task.FromResult<DesignerDefinition?>(new() { Title = "Current document" });
            Started.TrySetResult(); return Release.Task;
        }
        public Task SaveAsync(string key, DesignerDefinition document, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    sealed class Store : IDesignerDocumentStore
    {
        public bool ThrowOnSave; public int SaveAttempts;
        public Task<DesignerDefinition?> LoadAsync(string key, CancellationToken cancellationToken=default) => Task.FromResult<DesignerDefinition?>(Empty());
        public Task SaveAsync(string key, DesignerDefinition document, CancellationToken cancellationToken=default) { SaveAttempts++; if (ThrowOnSave) throw new IOException(); return Task.CompletedTask; }
    }
    sealed class BoundaryLogger : IErrorBoundaryLogger { public ValueTask LogErrorAsync(Exception exception) => ValueTask.CompletedTask; }
    sealed class Fixture : IAsyncDisposable
    {
        readonly ServiceProvider provider;
        public FakeJs Js { get; } = new(); public TestRenderer Renderer { get; }
        public Fixture() { provider = new ServiceCollection().AddLogging().AddSingleton<IJSRuntime>(Js).AddSingleton<HostMessage>().AddSingleton<IErrorBoundaryLogger,BoundaryLogger>().BuildServiceProvider(); Renderer=new(provider); }
        public Task Invoke(Func<Task> action)=>Renderer.Dispatcher.InvokeAsync(action);
        public Task<(EmbeddedFormDesigner Component,int Id)> Mount(DesignerDefinition? document,Dictionary<string,object?>? args=null)
        { args??=new(); if(document is not null) args["Document"]=document; return Renderer.Mount<EmbeddedFormDesigner>(args); }
        public async ValueTask DisposeAsync() { await Renderer.DisposeAsync(); await provider.DisposeAsync(); Assert.HasCount(0,Renderer.Errors,string.Join("\n",Renderer.Errors)); }
    }
    sealed class TestRenderer(IServiceProvider provider) : Renderer(provider,NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; }=Dispatcher.CreateDefault(); public List<Exception> Errors { get; }=[]; public IComponent? Last;
        public int LastId { get; private set; }
        protected override void HandleException(Exception exception)=>Errors.Add(exception);
        protected override Task UpdateDisplayAsync(in RenderBatch batch)=>Task.CompletedTask;
        public Task<(T Component,int Id)> Mount<T>(Dictionary<string,object?> args) where T:IComponent=>Dispatcher.InvokeAsync(async()=> { var component=(T)InstantiateComponent(typeof(T)); Last=component; var id=AssignRootComponentId(component); LastId=id; await RenderRootComponentAsync(id,ParameterView.FromDictionary(args)); return(component,id); });
        public Task Parameters(int id,Dictionary<string,object?> args)=>Dispatcher.InvokeAsync(()=>RenderRootComponentAsync(id,ParameterView.FromDictionary(args)));
        IEnumerable<RenderTreeFrame> Frames(int id)
        { var frames=GetCurrentRenderTreeFrames(id); foreach(var frame in frames.Array.Take(frames.Count)) { yield return frame; if(frame.FrameType==RenderTreeFrameType.Component) foreach(var nested in Frames(frame.ComponentId)) yield return nested; } }
        public Task<string> Text(int id)=>Dispatcher.InvokeAsync(()=>string.Join(" ",Frames(id).Where(f=>f.FrameType is RenderTreeFrameType.Text or RenderTreeFrameType.Markup).Select(f=>f.FrameType==RenderTreeFrameType.Text?f.TextContent:f.MarkupContent)));
        public Task<string[]> Attributes(int id,string name)=>Dispatcher.InvokeAsync(()=>Frames(id).Where(f=>f.FrameType==RenderTreeFrameType.Attribute&&f.AttributeName==name).Select(f=>f.AttributeValue?.ToString()??"").ToArray());
        public Task Send(int id,string attr,string value,string eventName,EventArgs args)=>Dispatcher.InvokeAsync(async()=> {
            var all=Frames(id).ToArray(); ulong eventId=0;
            for(int i=0;i<all.Length;i++) { if(all[i].FrameType!=RenderTreeFrameType.Element) continue; var attrs=all.Skip(i+1).TakeWhile(f=>f.FrameType==RenderTreeFrameType.Attribute).ToArray(); if(attrs.Any(f=>f.AttributeName==attr&&f.AttributeValue?.ToString()==value)) { eventId=attrs.Single(f=>f.AttributeName==eventName).AttributeEventHandlerId; break; } }
            Assert.AreNotEqual(0UL,eventId); await DispatchEventAsync(eventId,null,args);
        });
    }
    sealed class FakeJs : IJSRuntime
    {
        public bool Delayed; public List<FakeModule> Modules { get; }=[];
        public TaskCompletionSource<bool> Started { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IJSObjectReference> Complete { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask<T> InvokeAsync<T>(string name,object?[]? args)=>InvokeAsync<T>(name,CancellationToken.None,args);
        public ValueTask<T> InvokeAsync<T>(string name,CancellationToken token,object?[]? args) { Assert.AreEqual("import",name); var module=new FakeModule(); Modules.Add(module); Started.TrySetResult(true); return Delayed?new(Wait<T>()):ValueTask.FromResult((T)(object)module); }
        async Task<T> Wait<T>()=>(T)(object)await Complete.Task;
    }
    sealed class FakeModule : IJSObjectReference
    {
        public int Mounts,Unmounts; public bool Disposed; public ElementReference Root;
        public bool ThrowOnUnmount;
        public DotNetObjectReference<EmbeddedFormDesigner>? Reference;
        public ValueTask<T> InvokeAsync<T>(string name,object?[]? args)=>InvokeAsync<T>(name,CancellationToken.None,args);
        public ValueTask<T> InvokeAsync<T>(string name,CancellationToken token,object?[]? args) { if(name=="mount") { Mounts++; Root=(ElementReference)args![0]!; Reference=(DotNetObjectReference<EmbeddedFormDesigner>)args[1]!; } if(name=="dispose") { Unmounts++; if(ThrowOnUnmount) throw new JSDisconnectedException("Browser closed"); } return ValueTask.FromResult(default(T)!); }
        public ValueTask DisposeAsync() { Disposed=true; return ValueTask.CompletedTask; }
    }
}
#pragma warning restore BL0006
