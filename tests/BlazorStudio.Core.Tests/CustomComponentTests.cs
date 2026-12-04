using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class CustomComponentTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "BlazorStudioCustomTests", Guid.NewGuid().ToString("N"));
    DotNetWorkspaceService Service => new(root, new NoDialog(), true);
    string Home => Path.Combine(root, "App", "Components", "Pages", "Home.razor");
    string Component(string name) => Path.Combine(root, "Controls", name + ".razor");
    WorkspaceProject Owner(WorkspaceSolution solution) => solution.Projects.Single(p => p.Name == "StudioSample.App");
    async Task<CustomComponentDescriptor> Discover(WorkspaceSolution solution, string name) => await CustomComponentDiscovery.DiscoverAsync(solution, Service, Owner(solution).Path, Component(name));

    [TestMethod]
    public async Task ExplicitSourceDiscoveryFindsTypedMetadataWithoutExecutingCode()
    {
        var solution = await Fixture(); Assert.HasCount(2, solution.Projects);
        var tile = await Discover(solution, "StockTile");
        Assert.AreEqual("StudioSample.Controls.StockTile", tile.TypeName);
        Assert.AreEqual("StudioSample.Controls", tile.AssemblyName);
        Assert.AreEqual(ComponentParameterKind.String, tile.Parameters.Single(p => p.Name == "Title").Kind);
        Assert.IsTrue(tile.Parameters.Single(p => p.Name == "Title").EditorRequired);
        Assert.AreEqual(40, tile.Parameters.Single(p => p.Name == "Title").MaximumLength);
        Assert.AreEqual(1m, tile.Parameters.Single(p => p.Name == "Count").Minimum);
        Assert.AreEqual(5, tile.Parameters.Single(p => p.Name == "Count").DefaultValue!.Value.GetInt32());
        Assert.AreEqual(1.25m, tile.Parameters.Single(p => p.Name == "Amount").DefaultValue!.Value.GetDecimal());
        Assert.AreEqual("Warning", tile.Parameters.Single(p => p.Name == "Tone").DefaultValue!.Value.GetString());
        CollectionAssert.AreEquivalent(new[] { "Note", "OptionalCount", "OptionalAmount", "OptionalFlag", "OptionalTone" }, tile.Parameters.Where(p => p.Nullable).Select(p => p.Name).ToArray());
        var picker = await Discover(solution, "ChoicePicker");
        Assert.AreEqual("int", picker.Events.Single(e => e.Name == "ValueChanged").ArgumentType);
        Assert.IsNull(picker.Events.Single(e => e.Name == "Confirmed").ArgumentType);
        var frame = await Discover(solution, "ChildFrame"); Assert.IsTrue(frame.AllowsChildren);
        var service = await Discover(solution, "ServiceLabel"); Assert.IsTrue(service.Preview.RequiresServices);
        // A deliberately throwing initializer is inspected as syntax, never invoked.
        var code = await File.ReadAllTextAsync(Component("StockTile"));
        await File.WriteAllTextAsync(Component("StockTile"), code.Replace("= \"Stock tile\";", "= ThrowIfExecuted();\nprivate static string ThrowIfExecuted() => throw new System.Exception(\"DO NOT EXECUTE\");"));
        tile = await Discover(solution, "StockTile");
        Assert.IsTrue(tile.Diagnostics.Any(d => d.Contains("not executed")));
        Assert.IsNull(tile.Parameters.Single(p => p.Name == "Title").DefaultValue);
        var localPath = Path.Combine(root, "App", "Components", "LocalNote.razor");
        await File.AppendAllTextAsync(localPath, "\n@code { [Inject] public object? ExtraService { get; set; } }\n");
        var local = await CustomComponentDiscovery.DiscoverAsync(solution, Service, Owner(solution).Path, localPath);
        Assert.IsTrue(local.Preview.RequiresServices);
        // The explicit code-behind must be read even if it appeared after the explorer snapshot.
        await File.WriteAllTextAsync(localPath + ".cs", "using Microsoft.AspNetCore.Components; namespace StudioSample.App.Components; public partial class LocalNote { [Parameter] public int ExtraCount { get; set; } = 3; }");
        local = await CustomComponentDiscovery.DiscoverAsync(solution, Service, Owner(solution).Path, localPath);
        Assert.AreEqual(3, local.Parameters.Single(p => p.Name == "ExtraCount").DefaultValue!.Value.GetInt32());
        Assert.IsNotNull(local.CodeBehindHash);
        await File.WriteAllTextAsync(Component("StockTile"), code.Replace("StockTone.Warning", "(StockTone)3"));
        tile = await Discover(solution, "StockTile");
        Assert.IsNull(tile.Parameters.Single(p => p.Name == "Tone").DefaultValue);
        Assert.IsTrue(tile.Diagnostics.Any(d => d.Contains("combined enum default")));
    }

    [TestMethod]
    public async Task ManifestRegistrationRoundTripsAndDetectsExternalChanges()
    {
        var solution = await Fixture(); var service = Service;
        var model = await NativeRazorDocument.OpenAsync((await File.ReadAllTextAsync(Home)), Home);
        var state = await CustomComponentRegistrations.LoadAsync(solution, service, Home, model);
        var tile = await Discover(solution, "StockTile");
        state = await CustomComponentRegistrations.SaveAsync(solution, service, state, tile);
        var localPath = Path.Combine(root, "App", "Components", "LocalNote.razor");
        var local = await CustomComponentDiscovery.DiscoverAsync(solution, service, Owner(solution).Path, localPath);
        state = await CustomComponentRegistrations.SaveAsync(solution, service, state, local);
        var reopened = await CustomComponentRegistrations.LoadAsync(solution, service, Home, model);
        Assert.HasCount(2, reopened.Registry.Components);
        Assert.AreEqual(tile.Id, reopened.Registry.Get(tile.Id).Id);
        Assert.IsNotNull(reopened.Registry.Resolve("LocalNote"));
        Assert.IsNotNull(reopened.Registry.Resolve("StockTile"));
        var otherScope = new CustomComponentRegistry([tile]); Assert.IsNull(otherScope.Resolve("StockTile"));
        Assert.IsNotNull(otherScope.Resolve(tile.TypeName));
        await File.AppendAllTextAsync(state.Path, "\n ");
        await Assert.ThrowsAsync<WorkspaceDocumentConflictException>(() => CustomComponentRegistrations.SaveAsync(solution, service, state, tile));
        StringAssert.EndsWith(await File.ReadAllTextAsync(state.Path), "\n ");
    }

    [TestMethod]
    public async Task TypedEditsGenerateLiteralsAndPreserveDynamicRazorAndUserCode()
    {
        var solution = await Fixture(); var tile = await Discover(solution, "StockTile");
        var registry = new CustomComponentRegistry([tile]);
        const string source = "@page \"/test\"\n<section><h1>Keep</h1>@if (true) { <p>Opaque</p> }</section>\n@code { void Keep() {} }";
        var document = await NativeRazorDocument.OpenAsync(source, Home, registry);
        await document.AddComponentAsync(document.Elements[0].Id, tile.Id);
        var element = document.Elements.Single(e => e.Component is not null);
        var id = element.Id;
        foreach (var change in new (string Name, object? Value)[] { ("Title", "A \"quote\" @value <safe>"), ("Count", 18), ("Amount", -12.75m), ("Enabled", false), ("Tone", "Good"), ("OptionalCount", null), ("OptionalAmount", 2.75m), ("OptionalFlag", true), ("OptionalTone", "Warning"), ("Note", null) })
        {
            await document.SetParameterAsync(id, change.Name, ComponentParameterValues.Value(change.Value));
            var value = document.GetParameter(id, change.Name);
            Assert.IsFalse(value.IsExpression, value.Diagnostic);
            Assert.AreEqual(ComponentParameterValues.Value(change.Value).ToString(), value.Value!.Value.ToString());
        }
        StringAssert.Contains(document.Text, "@if (true) { <p>Opaque</p> }");
        StringAssert.Contains(document.Text, "@code { void Keep() {} }");
        var saved = document.Text;
        var reopened = await NativeRazorDocument.OpenAsync(saved, Home, registry);
        Assert.AreEqual(saved, reopened.Text);
        Assert.AreEqual(18, reopened.GetParameter(id, "Count").Value!.Value.GetInt32());
        await reopened.SetParameterAsync(id, "Count", null, reset: true); Assert.IsFalse(reopened.GetParameter(id, "Count").IsSet);
        await reopened.UndoAsync(); Assert.AreEqual(saved, reopened.Text);
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => reopened.SetParameterAsync(id, "Title", null, reset: true));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => reopened.SetParameterAsync(id, "Count", ComponentParameterValues.Value("18")));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => reopened.SetParameterAsync(id, "Count", ComponentParameterValues.Value(1000)));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => reopened.SetParameterAsync(id, "Tone", ComponentParameterValues.Value("Injected.Code()")));
        var alternateCase = await NativeRazorDocument.OpenAsync($"<{tile.TypeName} title=\"Original\" count=\"5\" />", Home, registry);
        await alternateCase.SetParameterAsync(alternateCase.Elements[0].Id, "Title", ComponentParameterValues.Value("Updated"));
        Assert.DoesNotContain("title=", alternateCase.Text);
        StringAssert.Contains(alternateCase.Text, "Title=\"Updated\"");
    }

    [TestMethod]
    public async Task ChildContentSupportsNestingWhileExpressionsAndTemplatesRemainProtected()
    {
        var solution = await Fixture(); var frame = await Discover(solution, "ChildFrame"); var tile = await Discover(solution, "StockTile"); var generic = await Discover(solution, "TemplateList");
        Assert.IsTrue(generic.Generic); Assert.IsFalse(generic.CanAdd); Assert.IsTrue(generic.ChildContent.Any(c => c.Templated));
        var registry = new CustomComponentRegistry([frame, tile, generic]);
        var document = await NativeRazorDocument.OpenAsync($"<{frame.TypeName} /><p>Move me</p>", Home, registry);
        var parent = document.Elements[0];
        await document.AddAsync(parent.Id, "h2");
        Assert.IsNotNull(document.Find(parent.Id).EndTag);
        await document.AddComponentAsync(parent.Id, tile.Id);
        await document.MoveAsync(document.Elements.Single(e => e.Tag == "p").Id, parent.Id);
        StringAssert.Contains(document.RenderHtml(), "Move me");
        StringAssert.Contains(document.RenderHtml(), "safe preview");
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => document.AddComponentAsync(null, generic.Id));
        var bound = await NativeRazorDocument.OpenAsync($"<{tile.TypeName} Title=\"@title\" Count=\"5\" />\n@code {{ string title = \"keep\"; }}", Home, registry);
        Assert.IsTrue(bound.GetParameter(bound.Elements[0].Id, "Title").IsExpression);
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => bound.SetParameterAsync(bound.Elements[0].Id, "Title", ComponentParameterValues.Value("replace")));
        StringAssert.Contains(bound.Text, "Title=\"@title\"");
        var named = await NativeRazorDocument.OpenAsync($"<{frame.TypeName}><ChildContent><p>Keep template</p></ChildContent></{frame.TypeName}>", Home, registry);
        Assert.IsTrue(named.Elements[0].HasOpaqueContent);
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => named.DeleteAsync(named.Elements[0].Id));
    }

    [TestMethod]
    public async Task ComponentCallbacksValidateSignaturesAndDeletionNeverRemovesMethods()
    {
        var solution = await Fixture(); var picker = await Discover(solution, "ChoicePicker");
        var document = await NativeRazorDocument.OpenAsync($"<{picker.TypeName} />\n@code {{ private int selected; private void Shared(int value) {{ selected = value; }} string Keep() => \"business\"; }}", Home, new CustomComponentRegistry([picker]));
        var id = document.Elements[0].Id;
        var handler = NativeRazorEvents.EnsureComponentHandler(document, id, null, "ValueChanged", "Shared");
        Assert.AreEqual(document.Text, handler.RazorText);
        await document.SetComponentEventAsync(id, "ValueChanged", handler.Name);
        Assert.AreEqual("Shared", document.Attribute(document.Find(id), "ValueChanged"));
        await document.SetComponentEventAsync(id, "ValueChanged", null);
        StringAssert.Contains(document.Text, "private void Shared(int value)");
        handler = NativeRazorEvents.EnsureComponentHandler(document, id, "namespace StudioSample.App.Components.Pages; public partial class Home { string Keep() => \"yes\"; }", "Confirmed", "ConfirmedChoice");
        StringAssert.Contains(handler.CodeBehindText!, "private void ConfirmedChoice()");
        Assert.Throws<WorkspaceOperationException>(() => NativeRazorEvents.EnsureComponentHandler(document, id, "partial class Home { void Wrong(string value) {} }", "ValueChanged", "Wrong"));
        handler = NativeRazorEvents.EnsureComponentHandler(document, id, "partial class Home { string Keep() => \"yes\"; }", "ValueChanged", "OnNewValue");
        StringAssert.Contains(handler.CodeBehindText!, "private void OnNewValue(int value)");
        await document.DeleteAsync(id);
        StringAssert.Contains(document.Text, "private void Shared(int value)"); StringAssert.Contains(document.Text, "string Keep() => \"business\"");
        await document.UndoAsync(); StringAssert.Contains(document.Text, picker.TypeName);
    }

    [TestMethod]
    public async Task ApprovedManualLibraryMetadataNeedsExistingDependencyAndCannotExecutePreview()
    {
        var solution = await Fixture(); var owner = Owner(solution); var service = Service;
        var document = await NativeRazorDocument.OpenAsync(await File.ReadAllTextAsync(Home), Home);
        var state = await CustomComponentRegistrations.LoadAsync(solution, service, Home, document);
        var descriptor = new CustomComponentDescriptor { Id = "approved:badge", TypeName = "Approved.Controls.Badge", AssemblyName = "Approved.Controls", PackageId = "Approved.Controls", Approved = true, DisplayName = "Badge" };
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => CustomComponentRegistrations.SaveAsync(solution, service, state, descriptor));
        var xml = await File.ReadAllTextAsync(owner.Path);
        await File.WriteAllTextAsync(owner.Path, xml.Replace("</Project>", "<ItemGroup><Reference Include=\"Approved.Controls\" /></ItemGroup></Project>"));
        solution = await service.OpenAsync(owner.Path);
        state = await CustomComponentRegistrations.LoadAsync(solution, service, Home, document);
        state = await CustomComponentRegistrations.SaveAsync(solution, service, state, descriptor);
        Assert.AreEqual("Placeholder", state.Registry.Get(descriptor.Id).Preview.Strategy);
        descriptor.Preview.Strategy = "Execute";
        Assert.Throws<WorkspaceOperationException>(() => CustomComponentRegistry.ValidateDescriptor(descriptor));
        descriptor.Preview.Strategy = "Placeholder"; descriptor.TypeName = "Bad.Type;System.IO.File.Delete(x)";
        Assert.Throws<WorkspaceOperationException>(() => CustomComponentRegistry.ValidateDescriptor(descriptor));
    }

    [TestMethod]
    public async Task StaleRegistrationsBecomeCodeOnlyUntilExplicitMetadataRefresh()
    {
        var solution = await Fixture(); var service = Service;
        var model = await NativeRazorDocument.OpenAsync(await File.ReadAllTextAsync(Home), Home);
        var state = await CustomComponentRegistrations.LoadAsync(solution, service, Home, model);
        var descriptor = await Discover(solution, "StockTile");
        state = await CustomComponentRegistrations.SaveAsync(solution, service, state, descriptor);
        await File.AppendAllTextAsync(Component("StockTile"), "\n@* external source change *@");
        state = await CustomComponentRegistrations.LoadAsync(solution, service, Home, model);
        Assert.IsTrue(state.Registry.Get(descriptor.Id).IsStale);
        Assert.IsFalse(state.Registry.Get(descriptor.Id).CanAdd);
        Assert.IsNull(state.Registry.Resolve(descriptor.TypeName));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => CustomComponentRegistrations.SaveAsync(solution, service, state, descriptor));
        state = await CustomComponentRegistrations.SaveAsync(solution, service, state, await Discover(solution, "StockTile"));
        Assert.IsFalse(state.Registry.Get(descriptor.Id).IsStale);
        Assert.AreEqual(descriptor.Id, state.Registry.Get(descriptor.Id).Id);
    }

    [TestMethod]
    public async Task PlaceholdersEscapeMetadataAndRejectAmbiguousNamesAndUnsafeTypes()
    {
        var solution = await Fixture(); var descriptor = await Discover(solution, "StockTile");
        descriptor.Preview.Label = "<script>never()</script>";
        var model = await NativeRazorDocument.OpenAsync("<main></main>", Home, new CustomComponentRegistry([descriptor]));
        await model.AddComponentAsync(model.Elements[0].Id, descriptor.Id);
        Assert.DoesNotContain("<script>", model.RenderHtml()); StringAssert.Contains(model.RenderHtml(), "&lt;script&gt;");
        var second = new CustomComponentDescriptor { Id = "another", TypeName = "Other.Components.StockTile", AssemblyName = "Other", Approved = true };
        var registry = new CustomComponentRegistry([descriptor, second], ["StudioSample.Controls", "Other.Components"]);
        Assert.IsNull(registry.Resolve("StockTile")); Assert.IsNotNull(registry.Resolve(descriptor.TypeName));
        second.Events.Add(new("Changed", "object;Run()"));
        Assert.Throws<WorkspaceOperationException>(() => CustomComponentRegistry.ValidateDescriptor(second));
        var frame = await Discover(solution, "ChildFrame");
        model = await NativeRazorDocument.OpenAsync($"<{frame.TypeName} /><p>Move</p>", Home, new CustomComponentRegistry([frame]));
        await model.MoveAsync(model.Elements.Single(e => e.Tag == "p").Id, model.Elements[0].Id);
        StringAssert.Contains(model.Text, "<p>Move</p>"); Assert.AreEqual(frame.TypeName, model.Elements[0].Tag);
    }

    [TestMethod]
    public async Task RealRclAndCurrentProjectComponentsSaveReopenBuildAndRun()
    {
        var solution = await Fixture(); var service = Service; var owner = Owner(solution);
        var snapshot = await service.OpenDocumentAsync(solution, Home);
        var code = await service.OpenDocumentAsync(solution, Home + ".cs");
        var model = await NativeRazorDocument.OpenAsync(snapshot.Text, Home);
        var registration = await CustomComponentRegistrations.LoadAsync(solution, service, Home, model);
        foreach (var name in new[] { "StockTile", "ChoicePicker", "ChildFrame", "ServiceLabel" }) registration = await CustomComponentRegistrations.SaveAsync(solution, service, registration, await Discover(solution, name));
        var local = await CustomComponentDiscovery.DiscoverAsync(solution, service, owner.Path, Path.Combine(root, "App", "Components", "LocalNote.razor"));
        registration = await CustomComponentRegistrations.SaveAsync(solution, service, registration, local);
        model.SetComponents(registration.Registry);
        Assert.IsNotNull(model.Elements.Single(e => e.Tag == "LocalNote").Component);
        var section = model.Elements.Single(e => e.Tag == "main").Id;
        foreach (var descriptor in registration.Registry.Components.Where(c => c.Id != local.Id)) await model.AddComponentAsync(section, descriptor.Id);
        var tile = model.Elements.Single(e => e.Component?.DisplayName == "StockTile");
        await model.SetParameterAsync(tile.Id, "Title", ComponentParameterValues.Value("Saved RCL tile"));
        await model.SetParameterAsync(tile.Id, "Count", ComponentParameterValues.Value(24));
        await model.SetParameterAsync(tile.Id, "Tone", ComponentParameterValues.Value("Good"));
        await model.SetParameterAsync(tile.Id, "OptionalTone", ComponentParameterValues.Value(null));
        await model.SetParameterAsync(tile.Id, "OptionalCount", ComponentParameterValues.Value(null));
        await model.SetParameterAsync(tile.Id, "OptionalFlag", ComponentParameterValues.Value(false));
        await model.SetParameterAsync(tile.Id, "OptionalAmount", ComponentParameterValues.Value(3.25m));
        await model.SetParameterAsync(tile.Id, "Amount", ComponentParameterValues.Value(-12.75m));
        await model.SetParameterAsync(tile.Id, "Note", ComponentParameterValues.Value("A \"quote\" and @literal"));
        var picker = model.Elements.Single(e => e.Component?.DisplayName == "ChoicePicker");
        var existing = NativeRazorEvents.EnsureComponentHandler(model, picker.Id, code.Text, "ValueChanged", "OnSelected");
        Assert.IsFalse(existing.InCodeBehind);
        await model.SetComponentEventAsync(picker.Id, "ValueChanged", existing.Name);
        picker = model.Elements.Single(e => e.Component?.DisplayName == "ChoicePicker");
        var created = NativeRazorEvents.EnsureComponentHandler(model, picker.Id, code.Text, "Confirmed", "ConfirmedChoice");
        await model.SetComponentEventAsync(picker.Id, "Confirmed", created.Name);
        await model.AddAsync(model.Elements.Single(e => e.Component?.DisplayName == "ChildFrame").Id, "p");
        await service.ApplyFileChangesAsync(solution, [new(snapshot, Home, model.Text), new(code, code.Path, created.CodeBehindText!)]);
        solution = await service.OpenAsync(owner.Path);
        snapshot = await service.OpenDocumentAsync(solution, Home); model = await NativeRazorDocument.OpenAsync(snapshot.Text, Home);
        registration = await CustomComponentRegistrations.LoadAsync(solution, service, Home, model); model.SetComponents(registration.Registry);
        Assert.HasCount(5, registration.Registry.Components);
        Assert.AreEqual(24, model.GetParameter(model.Elements.Single(e => e.Component?.DisplayName == "StockTile").Id, "Count").Value!.Value.GetInt32());
        var projection = model.RenderHtml(); StringAssert.Contains(projection, "safe preview"); Assert.DoesNotContain("Real RCL dependency injection", projection);
        await using var execution = new DotNetWorkspaceExecution(); var logs = new ConcurrentQueue<WorkspaceLog>();
        var build = await execution.BuildAsync(solution, owner.Path, "Debug", "", logs.Enqueue, CancellationToken.None);
        Assert.AreEqual(0, build.ExitCode, string.Join("\n", logs.Select(l => l.Text)));
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var properties = Path.Combine(root, "App", "Properties"); Directory.CreateDirectory(properties);
        await File.WriteAllTextAsync(Path.Combine(properties, "launchSettings.json"), JsonSerializer.Serialize(new { profiles = new { http = new { commandName = "Project", applicationUrl = $"http://127.0.0.1:{port}", environmentVariables = new { ASPNETCORE_ENVIRONMENT = "Development" } } } }));
        solution = await service.OpenAsync(owner.Path); await execution.StartAsync(solution, new(owner.Path, "http"), logs.Enqueue, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        while (execution.Running.Single().Url is null) { Assert.IsFalse(execution.Running.Single().HasExited, string.Join("\n", logs.Select(l => l.Text))); await Task.Delay(100, timeout.Token); }
        using var http = new HttpClient(); var html = await http.GetStringAsync(execution.Running.Single().Url!, timeout.Token);
        foreach (var value in new[] { "Saved RCL tile", "Existing local component", "Custom frame", "Real RCL dependency injection", "Choose 1" }) StringAssert.Contains(html, value);
        await execution.StopAsync();
        var before = model.Text;
        await model.DeleteAsync(model.Elements.Single(e => e.Component?.DisplayName == "ChoicePicker").Id);
        StringAssert.Contains(model.Text, "private void OnSelected(int value)");
        StringAssert.Contains((await service.OpenDocumentAsync(solution, code.Path)).Text, "ConfirmedChoice()");
        await model.UndoAsync(); Assert.AreEqual(before, model.Text);
    }

    async Task<WorkspaceSolution> Fixture()
    {
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/CustomComponentsAcceptance")); Directory.CreateDirectory(root);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Where(f => !Path.GetRelativePath(source, f).Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj")))
        { var target = Path.Combine(root, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
        return await Service.OpenAsync(Path.Combine(root, "App", "StudioSample.App.csproj"));
    }
    public void Dispose()
    {
        var full = Path.GetFullPath(root);
        if (!full.StartsWith(Path.Combine(Path.GetTempPath(), "BlazorStudioCustomTests") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Invalid cleanup target.");
        if (Directory.Exists(full)) Directory.Delete(full, true);
    }
    sealed class NoDialog : IWorkspaceDialog
    {
        public bool IsAvailable => false;
        public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
