using System.Text.Json;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Designer;
using BlazorStudio.Forms;

[assembly: DoNotParallelize]
namespace BlazorStudio.Forms.Tests;

[TestClass]
public sealed class FormServiceTests
{
    [TestMethod]
    public void RequireAnyDoesNotAcceptWhitespaceAsACompletedField()
    {
        var definition = FormFixture.Definition();
        definition.Fields[0].Rules.Clear();
        definition.Rules.Add(new() { Kind = FormComparison.RequireAny, Fields = ["item"], Message = "Enter an item." });
        var input = FormFixture.Input(); input.Values["item"] = DesignerValues.Json("   ");
        var choices = new Dictionary<string, IReadOnlyList<FormOption>> { ["location"] = [new("main", "Main")] };
        Assert.IsTrue(FormValidation.Validate(definition, input, choices, true).Any(i => i.Code == "form-rule"));
    }

    [TestMethod]
    public async Task MustBeTrueCannotBeBypassedByOmittingOrClearingTheCheckbox()
    {
        using var fixture = new FormFixture();
        var definition = FormFixture.Definition();
        var checkbox = new FsControl { Name = "Consent", Kind = ControlKind.CheckBox };
        definition.Layout.Controls.Add(checkbox);
        definition.Fields.Add(new() { Key = "consent", ControlId = checkbox.Id, Label = "Consent", Type = FormFieldType.Boolean, Rules = [new() { Kind = FormRuleKind.MustBeTrue }] });
        var draft = await fixture.Service.SaveDraftAsync(definition, null);
        await fixture.Service.PublishAsync(definition.Id, draft.Token);
        foreach (var value in new[] { DesignerValues.Json(null), DesignerValues.Json(false) })
        {
            var input = FormFixture.Input(); input.Values["consent"] = value;
            await Assert.ThrowsExactlyAsync<FormValidationException>(() => fixture.Service.ExecuteAsync(definition.Id, 2, "SubmitForm", input, Guid.NewGuid()));
        }
        await Assert.ThrowsExactlyAsync<FormValidationException>(() => fixture.Service.ExecuteAsync(definition.Id, 2, "SubmitForm", FormFixture.Input(), Guid.NewGuid()));
        var accepted = FormFixture.Input(); accepted.Values["consent"] = DesignerValues.Json(true);
        Assert.IsNotNull((await fixture.Service.ExecuteAsync(definition.Id, 2, "SubmitForm", accepted, Guid.NewGuid())).Response);
        await fixture.Service.ExecuteAsync(definition.Id, 2, "SaveDraft", FormFixture.Input(), Guid.NewGuid());
    }
    [TestMethod]
    public void ContractForwardingPreservesTypesAndSerializerSecuritySettingsAreFrozen()
    {
        Assert.AreEqual(typeof(FormDefinition),Type.GetType("BlazorStudio.Forms.FormDefinition, BlazorStudio.Forms",throwOnError:true));
        Assert.AreEqual("BlazorStudio.Contracts",typeof(FormDefinition).Assembly.GetName().Name);
        Assert.ThrowsExactly<InvalidOperationException>(()=>FormJson.Options.UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip);
    }
    [TestMethod]
    public async Task SavePublishLoadAndDefinitionChangesRequireNoApplicationBuild()
    {
        using var f = new FormFixture(); var definition = FormFixture.Definition();
        var draft = await f.Service.SaveDraftAsync(definition, null);
        Assert.AreEqual("TenantA", draft.TenantId); Assert.AreEqual("author", draft.OwnerId); Assert.AreEqual(FormState.Draft, draft.Current.State);
        await Assert.ThrowsExactlyAsync<FormAccessException>(() => f.Service.LoadPublishedAsync(definition.Id));
        var published = await f.Service.PublishAsync(definition.Id, draft.Token);
        Assert.AreEqual(2, (await f.Service.LoadPublishedAsync(definition.Id)).Definition.Revision);
        var changed = definition.Clone(); changed.Name = "Changed without deployment";
        var nextDraft = await f.Service.SaveDraftAsync(changed, published.Token);
        Assert.AreEqual(2,(await f.Service.LoadDraftAsync(definition.Id)).ActivePublishedRevision);
        Assert.HasCount(3,await f.Service.LoadHistoryAsync(definition.Id));
        Assert.AreEqual(definition.Name, (await f.Service.LoadPublishedAsync(definition.Id)).Definition.Name);
        await f.Service.PublishAsync(definition.Id, nextDraft.Token);
        Assert.AreEqual(changed.Name, (await f.Service.LoadPublishedAsync(definition.Id)).Definition.Name);
        Assert.AreEqual(4, (await f.Service.LoadDraftAsync(definition.Id)).Definition.Revision);
        Assert.AreEqual(0, definition.Revision); Assert.AreEqual(FormState.Draft, definition.State);
    }
    [TestMethod]
    public async Task BrowserCannotSelfPublishByChangingDefinitionStateOrRevision()
    {
        using var f = new FormFixture(); var definition=FormFixture.Definition(); definition.State=FormState.Published; definition.Revision=123;
        var draft=await f.Service.SaveDraftAsync(definition,null);
        Assert.AreEqual(1,draft.Current.Number); Assert.AreEqual(FormState.Draft,draft.Current.State); Assert.IsNull(draft.PublishedRevision);
    }
    [TestMethod]
    public async Task StaleAndConcurrentDraftWritesCannotOverwriteEachOther()
    {
        using var f = new FormFixture(); var definition=FormFixture.Definition(); var saved=await f.Service.SaveDraftAsync(definition,null);
        var outcomes=await Task.WhenAll(Enumerable.Range(0,2).Select(async i=> { try { var copy=definition.Clone(); copy.Name="Writer "+i; await f.Service.SaveDraftAsync(copy,saved.Token); return true; } catch(FormConflictException) { return false; } }));
        Assert.AreEqual(1,outcomes.Count(v=>v)); Assert.AreEqual(2,(await f.Service.LoadDraftAsync(definition.Id)).Definition.Revision);
        await Assert.ThrowsExactlyAsync<FormConflictException>(()=>f.Service.PublishAsync(definition.Id,saved.Token));
    }
    [TestMethod]
    public async Task TenantIsolationAndOwnerPermissionsApplyToEveryServiceOperation()
    {
        using var f = new FormFixture(); var definition=FormFixture.Definition(); var saved=await f.Service.SaveDraftAsync(definition,null); await f.Service.PublishAsync(definition.Id,saved.Token);
        var result=await f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),Guid.NewGuid());
        f.Actor.Value=new("TenantB","author",["Author","Publisher","User"]);
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.LoadDraftAsync(definition.Id));
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.LoadHistoryAsync(definition.Id));
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.LoadPublishedAsync(definition.Id));
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.PublishAsync(definition.Id,saved.Token));
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),Guid.NewGuid()));
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.LoadOwnResponseAsync(definition.Id,result.Response!.Id));
        f.Actor.Value=new("TenantA","different-user",["User"]);
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.LoadDraftAsync(definition.Id));
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.LoadOwnResponseAsync(definition.Id,result.Response!.Id));
        Assert.AreEqual(2,(await f.Service.LoadPublishedAsync(definition.Id)).Definition.Revision);
    }
    [TestMethod]
    public async Task AuthorizationIsRecheckedForPublishingAndSubmitting()
    {
        using var f=new FormFixture(); var definition=FormFixture.Definition(); var saved=await f.Service.SaveDraftAsync(definition,null);
        f.Actor.Value=new("TenantA","author",["Author"]);
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.PublishAsync(definition.Id,saved.Token));
        f.Actor.Value=new("TenantA","author",["Author","Publisher","User"]); await f.Service.PublishAsync(definition.Id,saved.Token);
        f.Policy.DenySubmit=true; await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),Guid.NewGuid()));
        f.Actor.Value=null; await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.LoadPublishedAsync(definition.Id));
    }
    [TestMethod]
    public async Task ServerRejectsInvalidTypesUnknownFieldsMissingRequiredAndUnauthorizedChoices()
    {
        using var f=new FormFixture(); var definition=await f.Publish();
        var missing=await Assert.ThrowsExactlyAsync<FormValidationException>(()=>f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",FormInput.Empty(),Guid.NewGuid())); Assert.IsTrue(missing.Issues.Any(i=>i.Code=="required"));
        var input=FormFixture.Input(); input.Values["quantity"]=DesignerValues.Json("3");
        await Assert.ThrowsExactlyAsync<FormValidationException>(()=>f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",input,Guid.NewGuid()));
        input=FormFixture.Input(); input.Values["admin"]=DesignerValues.Json(true);
        await Assert.ThrowsExactlyAsync<FormValidationException>(()=>f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",input,Guid.NewGuid()));
        input=FormFixture.Input(); input.Values["location"]=DesignerValues.Json("other-company-location");
        await Assert.ThrowsExactlyAsync<FormValidationException>(()=>f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",input,Guid.NewGuid()));
        Assert.IsTrue(f.SourceCalls.All(a=>a.TenantId=="TenantA"));
    }
    [TestMethod]
    public async Task DraftResponsesReloadAndSubmittedResponsesAreImmutableAndIdempotent()
    {
        using var f=new FormFixture(); var definition=await f.Publish(); var id=Guid.NewGuid();
        var draft=await f.Service.ExecuteAsync(definition.Id,2,"SaveDraft",FormInput.Empty(),id);
        Assert.AreEqual(ResponseState.Draft,draft.Response!.State);
        var loaded=await f.Service.LoadOwnResponseAsync(definition.Id,id); Assert.AreEqual(id,loaded.Id);
        var submitted=await f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),id,draft.Response.Token);
        Assert.AreEqual(ResponseState.Submitted,submitted.Response!.State); Assert.AreEqual(draft.Response.CreatedAt,submitted.Response.CreatedAt);
        var retry=await f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),id);
        Assert.AreEqual(submitted.Response.Token,retry.Response!.Token);
        var changed=FormFixture.Input(); changed.Values["item"]=DesignerValues.Json("Altered");
        await Assert.ThrowsExactlyAsync<FormConflictException>(()=>f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",changed,id,submitted.Response.Token));
    }
    [TestMethod]
    public async Task PublishRaceRejectsAnOldRuntimeSubmissionAndOldRevisionsRemainReadableInHistory()
    {
        using var f=new FormFixture(); var definition=await f.Publish(); var loaded=await f.Service.LoadDraftAsync(definition.Id);
        var draft=await f.Service.SaveDraftAsync(loaded.Definition,loaded.Token); await f.Service.PublishAsync(definition.Id,draft.Token);
        await Assert.ThrowsExactlyAsync<FormConflictException>(()=>f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),Guid.NewGuid()));
        Assert.AreEqual(4,(await f.Service.LoadPublishedAsync(definition.Id)).Definition.Revision);
    }
    [TestMethod]
    public async Task UnregisteredActionCannotInvokeCodeOrNavigateToAnUnapprovedUrl()
    {
        using var f=new FormFixture(); var definition=await f.Publish();
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.ExecuteAsync(definition.Id,2,"DeleteEverything()",FormFixture.Input(),Guid.NewGuid()));
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>f.Service.ExecuteAsync(definition.Id,2,"GoHome",FormFixture.Input(),Guid.NewGuid()));
        Assert.ThrowsExactly<ArgumentException>(()=>new FormActionRegistry().Add("Bad","Bad",FormActionKind.NavigateToApprovedRoute,"https://evil.invalid"));
    }
    [TestMethod]
    public async Task AuthoritativeDataSourceIsRefetchedOnSubmit()
    {
        using var f=new FormFixture(); var definition=await f.Publish(); await f.Service.LoadPublishedAsync(definition.Id); f.SourceAvailable=false;
        await Assert.ThrowsExactlyAsync<FormValidationException>(()=>f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),Guid.NewGuid()));
    }
    [TestMethod]
    public async Task FileProviderSurvivesNewInstancesAndChecksResponseOwnershipAtomically()
    {
        using var f=new FormFixture(); var definition=await f.Publish(); var response=await f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),Guid.NewGuid());
        var reloaded=new FileFormStore(f.Directory);
        Assert.AreEqual(definition.Id,(await reloaded.GetAsync("TenantA",definition.Id))!.Id);
        Assert.IsNull(await reloaded.GetAsync("TenantB",definition.Id)); Assert.IsNull(await reloaded.GetResponseAsync("TenantB",response.Response!.Id));
        var forged=response.Response with { UserId="different",Token=Guid.NewGuid().ToString("N") };
        await Assert.ThrowsExactlyAsync<FormAccessException>(()=>reloaded.WriteResponseAsync(forged,null));
    }
    [TestMethod]
    public void StrictSchemaRejectsUnknownVersionsCodeDuplicateKeysComponentsActionsAndMalformedTrees()
    {
        using var f=new FormFixture();
        Assert.ThrowsExactly<JsonException>(()=>FormDefinition.FromJson("{\"Code\":\"Run()\"}"));
        Assert.ThrowsExactly<InvalidDataException>(()=>FormDefinition.FromJson("{\"Name\":\"a\",\"Name\":\"b\"}"));
        var variants=new List<FormDefinition>();
        var version=FormFixture.Definition(); version.SchemaVersion=2; variants.Add(version);
        var action=FormFixture.Definition(); action.Actions.Add("RunAnything"); variants.Add(action);
        var component=FormFixture.Definition(); component.Layout.Controls[0].CustomComponent=new() { ComponentId="System.Diagnostics.Process" }; variants.Add(component);
        var script=FormFixture.Definition(); script.Layout.Controls[0].Style="position:fixed;inset:0"; variants.Add(script);
        var cycle=FormFixture.Definition(); cycle.Layout.Controls[0].ParentId=cycle.Layout.Controls[0].Id; variants.Add(cycle);
        var invalidKey=FormFixture.Definition(); invalidKey.Fields[0].Key="User.IsAdmin"; variants.Add(invalidKey);
        var source=FormFixture.Definition(); source.Fields.Last().DataSourceId="SQL SELECT *"; variants.Add(source);
        foreach(var item in variants) Assert.IsNotEmpty(f.Schema.Inspect(item));
    }
    [TestMethod]
    public void TypedBindingsSupportTextNumbersBooleanDateDropdownAndCollections()
    {
        Assert.IsTrue(FormSchema.ValidType(FormFieldType.Text,DesignerValues.Json("safe <script> text")));
        Assert.IsTrue(FormSchema.ValidType(FormFieldType.Integer,DesignerValues.Json(12)));
        Assert.IsTrue(FormSchema.ValidType(FormFieldType.Decimal,DesignerValues.Json(12.25m)));
        Assert.IsTrue(FormSchema.ValidType(FormFieldType.Boolean,DesignerValues.Json(false)));
        Assert.IsTrue(FormSchema.ValidType(FormFieldType.Date,DesignerValues.Json("2026-11-13")));
        Assert.IsTrue(FormSchema.ValidType(FormFieldType.Choice,DesignerValues.Json("main")));
        Assert.IsTrue(FormSchema.ValidType(FormFieldType.TextCollection,DesignerValues.Json(new[] { "a","b" })));
        Assert.IsFalse(FormSchema.ValidType(FormFieldType.Date,DesignerValues.Json("2026-02-31")));
        Assert.IsFalse(FormSchema.ValidType(FormFieldType.Integer,DesignerValues.Json(1.5m)));
        Assert.IsFalse(FormSchema.ValidType(FormFieldType.TextCollection,DesignerValues.Json(new[] { "a","a" })));
    }
    [TestMethod]
    public void FieldAndFormRulesApplyWithoutEvaluatingExpressions()
    {
        var definition=FormFixture.Definition(); definition.Rules.Add(new() { Kind=FormComparison.NumericLessOrEqual,Fields=["quantity","limit"],Message="Too many units" });
        definition.Fields.Add(new() { Key="limit",Label="Limit",Type=FormFieldType.Integer });
        var input=FormFixture.Input(); input.Values["quantity"]=DesignerValues.Json(20); input.Values["limit"]=DesignerValues.Json(10);
        var issues=FormValidation.Validate(definition,input,new Dictionary<string,IReadOnlyList<FormOption>> { ["location"]=[new("main","Main")] },true);
        Assert.IsTrue(issues.Any(i=>i.Code=="form-rule"));
        input.Values["quantity"]=DesignerValues.Json(-1);
        Assert.IsTrue(FormValidation.Validate(definition,input,new Dictionary<string,IReadOnlyList<FormOption>> { ["location"]=[new("main","Main")] },true).Any(i=>i.Field=="quantity"));
    }
    [TestMethod]
    public async Task PublishingBetweenValidationAndPersistenceRejectsTheStaleResponse()
    {
        using var f=new FormFixture(); var definition=await f.Publish(); var current=await f.Service.LoadDraftAsync(definition.Id); var draft=await f.Service.SaveDraftAsync(current.Definition,current.Token);
        var validator=new CallbackValidator(async()=> { await f.Service.PublishAsync(definition.Id,draft.Token); return Array.Empty<FormIssue>(); });
        var service=new FormService(f.Store,f.Actor,f.Policy,f.Schema,f.Actions,f.Sources,f.Limits,[validator],new(TimeProvider.System));
        var responseId=Guid.NewGuid();
        await Assert.ThrowsExactlyAsync<FormConflictException>(()=>service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),responseId));
        Assert.IsNull(await f.Store.GetResponseAsync("TenantA",responseId));
    }
    [TestMethod]
    public async Task HostBusinessValidationCannotBeBypassedByPassingFieldValidation()
    {
        using var f=new FormFixture(); var definition=await f.Publish();
        var validator=new CallbackValidator(()=>Task.FromResult<IReadOnlyList<FormIssue>>([new("business","Receiving is closed.")]));
        var service=new FormService(f.Store,f.Actor,f.Policy,f.Schema,f.Actions,f.Sources,f.Limits,[validator],new(TimeProvider.System));
        var exception=await Assert.ThrowsExactlyAsync<FormValidationException>(()=>service.ExecuteAsync(definition.Id,2,"SubmitForm",FormFixture.Input(),Guid.NewGuid()));
        Assert.AreEqual("business",exception.Issues.Single().Code);
    }
    [TestMethod]
    public void AssetPathsCannotInvokeArbitraryHostUrlsOrTraverseDirectories()
    {
        using var f=new FormFixture();
        foreach(var path in new[] { "/admin/delete?yes=1","/images/../admin","/images/%2e%2e/admin","//evil.invalid/image","https://evil.invalid" })
        { var definition=FormFixture.Definition(); definition.Layout.Controls.Add(new() { Name="Image1",Kind=ControlKind.Image,Src=path }); Assert.IsNotEmpty(f.Schema.Inspect(definition)); }
    }
    [TestMethod]
    public async Task OversizedInputCannotBePersisted()
    {
        using var f=new FormFixture(); var definition=await f.Publish(); var input=FormFixture.Input(); input.Values["item"]=DesignerValues.Json(new string('x',70000));
        await Assert.ThrowsExactlyAsync<FormValidationException>(()=>f.Service.ExecuteAsync(definition.Id,2,"SubmitForm",input,Guid.NewGuid()));
    }
    sealed class CallbackValidator(Func<Task<IReadOnlyList<FormIssue>>> callback):IFormSubmissionValidator
    { public Task<IReadOnlyList<FormIssue>> ValidateAsync(FormActor actor,FormDefinition definition,FormInput input,CancellationToken cancellationToken=default)=>callback(); }
}

internal sealed class FormFixture : IDisposable
{
    public string Directory { get; }=Path.Combine(Path.GetTempPath(),"BlazorStudioFormsTests",Guid.NewGuid().ToString("N"));
    public ActorProvider Actor { get; }=new(); public PolicyProvider Policy { get; }=new();
    public FormService Service { get; } public FormSchema Schema { get; } public FormComponentCatalog Catalog { get; }
    public FormActionRegistry Actions { get; }=new FormActionRegistry().Add("SubmitForm","Submit",FormActionKind.SubmitForm).Add("SaveDraft","Save draft",FormActionKind.SaveDraft).Add("Cancel","Clear",FormActionKind.Cancel).Add("GoHome","Go home",FormActionKind.NavigateToApprovedRoute,"/home");
    public FormDataSourceRegistry Sources { get; }=new(); public bool SourceAvailable=true; public List<FormActor> SourceCalls { get; }=[];
    public FormRuntimeOptions Limits { get; }=new() { AllowedComponentIds=Enum.GetValues<ControlKind>().Select(DesignerCatalogBuilder.BuiltinId).ToArray() };
    public IFormStore Store { get; }
    public FormFixture()
    {
        Sources.Add("locations",(context,ct)=> { SourceCalls.Add(context.Actor); return Task.FromResult<IReadOnlyList<FormOption>>(SourceAvailable?[new("main","Main")]:[]); });
        Catalog=new(new DesignerCatalogBuilder().Build(),Actions); Schema=new(Catalog,Actions,Sources,Limits); Store=new FileFormStore(Directory);
        Service=new(Store,Actor,Policy,Schema,Actions,Sources,Limits,[],new(TimeProvider.System));
    }
    public async Task<FormDefinition> Publish()
    { var definition=Definition(); var saved=await Service.SaveDraftAsync(definition,null); await Service.PublishAsync(definition.Id,saved.Token); return definition; }
    public static FormDefinition Definition()
    {
        var text=new FsControl { Name="Item",Kind=ControlKind.TextBox }; var number=new FsControl { Name="Quantity",Kind=ControlKind.NumberInput }; var dropdown=new FsControl { Name="Location",Kind=ControlKind.Dropdown };
        return new() { Name="Receiving",Layout=new() { Controls=[text,number,dropdown] }, Fields=[new() { Key="item",ControlId=text.Id,Label="Item",Type=FormFieldType.Text,Rules=[new() { Kind=FormRuleKind.Required }] },new() { Key="quantity",ControlId=number.Id,Label="Quantity",Type=FormFieldType.Integer,Rules=[new() { Kind=FormRuleKind.Required },new() { Kind=FormRuleKind.Minimum,Number=1 }] },new() { Key="location",ControlId=dropdown.Id,Label="Location",Type=FormFieldType.Choice,DataSourceId="locations",Rules=[new() { Kind=FormRuleKind.Required }] }] };
    }
    public static FormInput Input()=>new(new() { ["item"]=DesignerValues.Json("Drill"),["quantity"]=DesignerValues.Json(3),["location"]=DesignerValues.Json("main") });
    public void Dispose() { var full=Path.GetFullPath(Directory); var parent=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"BlazorStudioFormsTests"))+Path.DirectorySeparatorChar; if(!full.StartsWith(parent,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(); if(System.IO.Directory.Exists(full)) System.IO.Directory.Delete(full,true); }
    public sealed class ActorProvider : IFormActorProvider { public FormActor? Value=new("TenantA","author",["Author","Publisher","User"]); public ValueTask<FormActor?> GetActorAsync(CancellationToken cancellationToken=default)=>ValueTask.FromResult(Value); }
    public sealed class PolicyProvider : IFormAuthorization
    { public bool DenySubmit; public ValueTask<bool> IsAllowedAsync(FormActor actor,FormOperation operation,StoredForm? form,CancellationToken cancellationToken=default)=>ValueTask.FromResult(operation switch { FormOperation.Design or FormOperation.ReadDraft => actor.Roles.Contains("Author")&&(form is null||form.OwnerId==actor.UserId),FormOperation.Publish=>actor.Roles.Contains("Publisher")&&(form is null||form.OwnerId==actor.UserId),FormOperation.Submit=>actor.Roles.Contains("User")&&!DenySubmit,_=>actor.Roles.Contains("User") }); }
}
