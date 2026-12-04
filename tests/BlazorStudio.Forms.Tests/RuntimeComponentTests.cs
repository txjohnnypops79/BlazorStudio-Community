using BlazorStudio.Forms;
using BlazorStudio.Designer;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BlazorStudio.Forms.Tests;

#pragma warning disable BL0006
[TestClass]
public sealed class RuntimeComponentTests
{
    [TestMethod]
    public async Task SwitchingFormsDuringSubmissionLoadsTheNewFormAndIgnoresTheOldNotification()
    {
        using var fixture = new FormFixture(); var first = await fixture.Publish();
        var next = FormFixture.Definition(); next.Name = "Next receiving form";
        var draft = await fixture.Service.SaveDraftAsync(next, null);
        await fixture.Service.PublishAsync(next.Id, draft.Token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<FormIssue>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var validator = new PendingValidator(started, release);
        var service = new FormService(fixture.Store, fixture.Actor, fixture.Policy, fixture.Schema, fixture.Actions, fixture.Sources, fixture.Limits, [validator], new(TimeProvider.System));
        await using var provider = Services(fixture, service);
        await using var renderer = new InteractiveRenderer(provider);
        var notifications = 0;
        var mounted = await renderer.Mount(new() { ["FormId"] = first.Id, ["ResponseSaved"] = EventCallback.Factory.Create<FormResponse>(this, _ => notifications++) });
        foreach (var value in FormFixture.Input().Values) await renderer.Dispatcher.InvokeAsync(() => mounted.Component.SetValueAsync(value.Key, value.Value));
        var submitting = renderer.Dispatcher.InvokeAsync(() => mounted.Component.ExecuteAsync("SubmitForm"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await renderer.Parameters(mounted.Id, new() { ["FormId"] = next.Id });
        release.SetResult([]); await submitting.WaitAsync(TimeSpan.FromSeconds(5));
        StringAssert.Contains(await renderer.Text(mounted.Id), "Next receiving form");
        Assert.AreEqual(0, notifications);
        Assert.IsEmpty(renderer.Errors);
    }
    [TestMethod]
    public async Task SwitchingFormsDuringASlowLoadDoesNotDisplayOrSubmitThePreviousForm()
    {
        using var fixture = new FormFixture();
        var first = FormFixture.Definition(); first.Name = "Previous form";
        var next = FormFixture.Definition(); next.Name = "Current form";
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<FormOption>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delay = false;
        fixture.Sources.Add("slow-locations", (_, _) =>
        {
            if (!delay) return Task.FromResult<IReadOnlyList<FormOption>>([new("main", "Main")]);
            started.TrySetResult(); return release.Task;
        });
        first.Fields.Last().DataSourceId = "slow-locations";
        foreach (var definition in new[] { first, next })
        {
            var draft = await fixture.Service.SaveDraftAsync(definition, null);
            await fixture.Service.PublishAsync(definition.Id, draft.Token);
        }
        delay = true;
        await using var provider = Services(fixture);
        await using var renderer = new InteractiveRenderer(provider);
        var mounting = renderer.Mount(new() { ["FormId"] = first.Id });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var switching = renderer.Parameters(renderer.LastId, new() { ["FormId"] = next.Id });
        await renderer.Dispatcher.InvokeAsync(() => { });
        release.SetResult([new("main", "Main")]);
        var mounted = await mounting.WaitAsync(TimeSpan.FromSeconds(5));
        await switching.WaitAsync(TimeSpan.FromSeconds(5));
        var text = await renderer.Text(mounted.Id);
        StringAssert.Contains(text, "Current form");
        Assert.DoesNotContain("Previous form", text);
        Assert.IsEmpty(renderer.Errors);
    }
    [TestMethod]
    public async Task RendererLoadsPublishedFieldsAndServerValidationRunsBeforeSubmission()
    {
        using var fixture=new FormFixture(); var definition=await fixture.Publish();
        await using var provider=Services(fixture); await using var renderer=new InteractiveRenderer(provider);
        var mounted=await renderer.Mount(new() { ["FormId"]=definition.Id });
        StringAssert.Contains(await renderer.Text(mounted.Id),"Receiving");
        await renderer.Dispatcher.InvokeAsync(()=>mounted.Component.ExecuteAsync("SubmitForm"));
        StringAssert.Contains(await renderer.Text(mounted.Id),"Enter Item");
        foreach(var value in FormFixture.Input().Values) await renderer.Dispatcher.InvokeAsync(()=>mounted.Component.SetValueAsync(value.Key,value.Value));
        await renderer.Dispatcher.InvokeAsync(()=>mounted.Component.ExecuteAsync("SubmitForm"));
        StringAssert.Contains(await renderer.Text(mounted.Id),"Submitted successfully");
        Assert.IsEmpty(renderer.Errors);
    }
    [TestMethod]
    public async Task NativeTextAndNumberInputEventsUpdateSubmittedDataBeforeBlur()
    {
        using var fixture=new FormFixture(); var definition=await fixture.Publish(); FormResponse? saved=null;
        await using var provider=Services(fixture); await using var renderer=new InteractiveRenderer(provider);
        var mounted=await renderer.Mount(new() { ["FormId"]=definition.Id,["ResponseSaved"]=EventCallback.Factory.Create<FormResponse>(this,r=>saved=r) });
        await renderer.Input(mounted.Id,"item",new ChangeEventArgs { Value="Drill" });
        await renderer.Input(mounted.Id,"quantity",new ChangeEventArgs { Value="3" });
        await renderer.Dispatcher.InvokeAsync(()=>mounted.Component.SetValueAsync("location",DesignerValues.Json("main")));
        await renderer.Dispatcher.InvokeAsync(()=>mounted.Component.ExecuteAsync("SubmitForm"));
        Assert.IsNotNull(saved); StringAssert.Contains(saved.DataJson,"Drill");
        Assert.AreEqual(3,FormJson.Read<FormInput>(saved.DataJson).Values["quantity"].GetInt32());
        Assert.IsEmpty(renderer.Errors);
    }
    [TestMethod]
    public async Task HtmlRendererEncodesLabelsAndDoesNotActivateUnavailableComponents()
    {
        using var fixture=new FormFixture(); var definition=FormFixture.Definition(); definition.Fields[0].Label="<script>alert(1)</script>";
        var draft=await fixture.Service.SaveDraftAsync(definition,null); await fixture.Service.PublishAsync(definition.Id,draft.Token);
        await using var provider=Services(fixture); await using var renderer=new HtmlRenderer(provider,NullLoggerFactory.Instance);
        var html=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<FormRuntime>(ParameterView.FromDictionary(new Dictionary<string,object?> { ["FormId"]=definition.Id }))).ToHtmlString());
        StringAssert.Contains(html,"&lt;script&gt;"); Assert.DoesNotContain("<script>alert",html);
        Assert.DoesNotContain(" disabled",html,"An editable published form must mount with enabled native inputs.");
        Assert.IsFalse(typeof(FormRuntime).Assembly.GetReferencedAssemblies().Any(a=>a.Name!.Contains("CodeAnalysis")||a.Name=="BlazorStudio.Core"));
    }
    [TestMethod]
    public async Task UnauthorizedRuntimeDisplaysAContainedErrorInsteadOfMountingInputs()
    {
        using var fixture=new FormFixture(); var definition=await fixture.Publish(); fixture.Actor.Value=null;
        await using var provider=Services(fixture); await using var renderer=new InteractiveRenderer(provider);
        var mounted=await renderer.Mount(new() { ["FormId"]=definition.Id });
        StringAssert.Contains(await renderer.Text(mounted.Id),"access was denied"); Assert.IsEmpty(renderer.Errors);
    }
    [TestMethod]
    public async Task TwoRuntimeInstancesKeepSubmissionValuesIndependent()
    {
        using var fixture=new FormFixture(); var definition=await fixture.Publish();
        await using var provider=Services(fixture); await using var renderer=new InteractiveRenderer(provider);
        var first=await renderer.Mount(new() { ["FormId"]=definition.Id }); var second=await renderer.Mount(new() { ["FormId"]=definition.Id });
        foreach(var value in FormFixture.Input().Values) await renderer.Dispatcher.InvokeAsync(()=>first.Component.SetValueAsync(value.Key,value.Value));
        await renderer.Dispatcher.InvokeAsync(()=>first.Component.ExecuteAsync("SubmitForm"));
        await renderer.Dispatcher.InvokeAsync(()=>second.Component.ExecuteAsync("SubmitForm"));
        StringAssert.Contains(await renderer.Text(first.Id),"Submitted successfully"); StringAssert.Contains(await renderer.Text(second.Id),"Enter Item");
        Assert.IsEmpty(renderer.Errors);
    }
    [TestMethod]
    public async Task DefaultServiceRegistrationDeniesUnauthenticatedUse()
    {
        using var fixture=new FormFixture(); var definition=await fixture.Publish();
        await using var services=new ServiceCollection().AddBlazorDesigner().AddBlazorForms(fixture.Limits)
            .AddSingleton<IFormStore>(fixture.Store).BuildServiceProvider();
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>services.GetRequiredService<FormService>().LoadPublishedAsync(definition.Id));
    }
    [TestMethod]
    public void PerActorRequestBudgetIsBoundedAndCannotBeBypassedWithFormIds()
    {
        var limiter=new FormRequestLimiter(TimeProvider.System); var actor=new FormActor("tenant","actor",[]);
        for(var i=0;i<120;i++) limiter.Check(actor);
        Assert.ThrowsExactly<InvalidOperationException>(()=>limiter.Check(actor));
        limiter.Check(actor with { UserId="other" });
    }
    sealed class PendingValidator(TaskCompletionSource started, TaskCompletionSource<IReadOnlyList<FormIssue>> release) : IFormSubmissionValidator
    {
        public Task<IReadOnlyList<FormIssue>> ValidateAsync(FormActor actor, FormDefinition definition, FormInput input, CancellationToken cancellationToken = default)
        { started.TrySetResult(); return release.Task; }
    }
    static ServiceProvider Services(FormFixture fixture, FormService? service = null)=>new ServiceCollection().AddLogging().AddSingleton(service ?? fixture.Service).AddSingleton(fixture.Schema).AddSingleton(fixture.Catalog).AddSingleton(fixture.Actions).BuildServiceProvider();
    sealed class InteractiveRenderer(IServiceProvider services):Renderer(services,NullLoggerFactory.Instance)
    {
        public int LastId { get; private set; }
        public override Dispatcher Dispatcher {get;}=Dispatcher.CreateDefault(); public List<Exception> Errors {get;}=[];
        protected override void HandleException(Exception exception)=>Errors.Add(exception);
        protected override Task UpdateDisplayAsync(in RenderBatch batch)=>Task.CompletedTask;
        public Task<(FormRuntime Component,int Id)> Mount(Dictionary<string,object?> values)=>Dispatcher.InvokeAsync(async()=> { var component=(FormRuntime)InstantiateComponent(typeof(FormRuntime)); var id=AssignRootComponentId(component); LastId=id; await RenderRootComponentAsync(id,ParameterView.FromDictionary(values)); return(component,id); });
        public Task Parameters(int id, Dictionary<string, object?> values) => Dispatcher.InvokeAsync(() => RenderRootComponentAsync(id, ParameterView.FromDictionary(values)));
        IEnumerable<RenderTreeFrame> Frames(int id) { var frames=GetCurrentRenderTreeFrames(id); foreach(var frame in frames.Array.Take(frames.Count)) { yield return frame; if(frame.FrameType==RenderTreeFrameType.Component) foreach(var nested in Frames(frame.ComponentId)) yield return nested; } }
        public Task<string> Text(int id)=>Dispatcher.InvokeAsync(()=>string.Join(" ",Frames(id).Where(f=>f.FrameType==RenderTreeFrameType.Text).Select(f=>f.TextContent)));
        public Task Input(int id,string suffix,ChangeEventArgs args)=>Dispatcher.InvokeAsync(async()=>
        {
            var frames=Frames(id).ToArray(); ulong handler=0;
            for(var i=0;i<frames.Length;i++)
            {
                if(frames[i].FrameType!=RenderTreeFrameType.Element) continue;
                var attributes=frames.Skip(i+1).TakeWhile(f=>f.FrameType==RenderTreeFrameType.Attribute).ToArray();
                if(attributes.Any(a=>a.AttributeName=="id"&&a.AttributeValue?.ToString()?.EndsWith(suffix,StringComparison.Ordinal)==true)) { handler=attributes.Single(a=>a.AttributeName=="oninput").AttributeEventHandlerId; break; }
            }
            Assert.AreNotEqual(0UL,handler); await DispatchEventAsync(handler,null,args);
        });
    }
}
#pragma warning restore BL0006
