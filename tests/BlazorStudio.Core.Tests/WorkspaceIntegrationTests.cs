using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class WorkspaceIntegrationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "Blazor Studio Workspace Tests", Guid.NewGuid().ToString("N"));
    private DotNetWorkspaceService Service => new(root, new NoDialog(), restrictToDefaultDirectory: true);

    [TestMethod]
    [DataRow("utf8")]
    [DataRow("utf8bom")]
    [DataRow("utf16")]
    [DataRow("utf16be")]
    [DataRow("utf32")]
    [DataRow("utf32be")]
    public async Task SourceEditsPreserveEncodingLineEndingsAndRazorCode(string format)
    {
        var solution = await CreateSourceSolution();
        var file = Path.Combine(root, "App", "Inventory.razor");
        var encoding = format switch { "utf8bom" => new UTF8Encoding(true), "utf16" => new UnicodeEncoding(false, true), "utf16be" => new UnicodeEncoding(true, true), "utf32" => new UTF32Encoding(false, true), "utf32be" => new UTF32Encoding(true, true), _ => (Encoding)new UTF8Encoding(false) };
        const string source = "@page \"/inventory/{Id:int}\"\r\n@attribute [Authorize]\r\n@inject ItemClient Client\r\n<h1>Inventory</h1>\r\n@code { [Parameter] public int Id { get; set; } }\r\n";
        await File.WriteAllTextAsync(file, source, encoding);
        var service = Service;
        var snapshot = await service.OpenDocumentAsync(solution, file);
        var saved = await service.SaveDocumentAsync(solution, snapshot, source.Replace("<h1>Inventory</h1>", "<h1>Items</h1>"));
        var bytes = await File.ReadAllBytesAsync(file);
        Assert.AreEqual(snapshot.EncodingName, saved.EncodingName);
        Assert.AreEqual(snapshot.HasBom, saved.HasBom);
        Assert.AreEqual(format != "utf8", bytes.AsSpan().StartsWith(encoding.GetPreamble()) && encoding.GetPreamble().Length > 0);
        var reopened = await service.OpenDocumentAsync(solution, file);
        StringAssert.Contains(reopened.Text, "\r\n@attribute [Authorize]\r\n@inject ItemClient Client");
        StringAssert.Contains(reopened.Text, "@code { [Parameter] public int Id { get; set; } }");
        Assert.AreEqual(saved.Text, reopened.Text);
        Assert.IsFalse(Directory.EnumerateFiles(Path.GetDirectoryName(file)!, "*.tmp").Any());
    }

    [TestMethod]
    public async Task ConcurrentEditorsCannotOverwriteEachOthersSavedChanges()
    {
        var solution = await CreateSourceSolution();
        var file = Path.Combine(root, "App", "Inventory.razor");
        var service = Service;
        var first = await service.OpenDocumentAsync(solution, file);
        var second = await service.OpenDocumentAsync(solution, file);
        await service.SaveDocumentAsync(solution, first, "<h1>Changed in the first editor</h1>");
        // Repeating an identical save needs no write and should not create a false conflict.
        var repeated = await service.SaveDocumentAsync(solution, second, "<h1>Changed in the first editor</h1>");
        Assert.AreEqual("<h1>Changed in the first editor</h1>", repeated.Text);
        await Assert.ThrowsAsync<WorkspaceDocumentConflictException>(() => service.SaveDocumentAsync(solution, second, "My unsaved second edit"));
        Assert.AreEqual("<h1>Changed in the first editor</h1>", await File.ReadAllTextAsync(file));
        // A separate application is also detected, not only another editor tab.
        var latest = await service.OpenDocumentAsync(solution, file);
        await File.WriteAllTextAsync(file, "External Visual Studio change");
        await Assert.ThrowsAsync<WorkspaceDocumentConflictException>(() => service.SaveDocumentAsync(solution, latest, "Do not overwrite"));
        Assert.AreEqual("External Visual Studio change", await File.ReadAllTextAsync(file));
    }

    [TestMethod]
    public async Task ReadOnlyBinaryAndOutsideFilesAreNotModified()
    {
        var solution = await CreateSourceSolution();
        var file = Path.Combine(root, "App", "Inventory.razor");
        var service = Service;
        var snapshot = await service.OpenDocumentAsync(solution, file);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try { await Assert.ThrowsAsync<WorkspaceOperationException>(() => service.SaveDocumentAsync(solution, snapshot, "changed")); }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
        Assert.AreEqual(snapshot.Text, await File.ReadAllTextAsync(file));
        var outside = Path.Combine(root, "UnopenedProject", "test.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        await File.WriteAllTextAsync(outside, "outside");
        // The selected solution lives in App, so its neighbouring folder is outside the editable scope.
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => service.OpenDocumentAsync(solution, outside));
        var binary = Path.Combine(root, "App", "data.json");
        await File.WriteAllBytesAsync(binary, [0, 0, 7, 0]);
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => service.OpenDocumentAsync(solution, binary));
    }

    [TestMethod]
    public void RoutesAndBuildDiagnosticsKeepExistingParametersAndPaths()
    {
        CollectionAssert.AreEqual(new[] { "/items/{id:int}", "/items/new" }, WorkspaceRoutes.Read("@page \"/items/{id:int}\"\r\n@page \"/items/new\"\r\n<h1>Items</h1>").ToArray());
        Assert.Throws<WorkspaceOperationException>(() => WorkspaceRoutes.PreviewAddress("http://localhost:5000", "/items/{id:int}"));
        Assert.Throws<WorkspaceOperationException>(() => WorkspaceRoutes.PreviewAddress("http://localhost:5000", "//example.com"));
        Assert.IsNull(DotNetWorkspaceExecution.LocalPreviewUrl("https://example.com"));
        Assert.IsNull(DotNetWorkspaceExecution.LocalPreviewUrl("javascript:alert(1)"));
        Assert.AreEqual("http://localhost:5268/items/12?tab=stock", WorkspaceRoutes.PreviewAddress("http://localhost:5268/", "/items/12?tab=stock"));
        var diagnostic = DotNetWorkspaceExecution.ParseDiagnostic("Pages/Item Edit.razor(42,9): error CS0246: Missing type [App.csproj]", root);
        Assert.IsNotNull(diagnostic);
        Assert.AreEqual(42, diagnostic.Line);
        Assert.AreEqual("CS0246", diagnostic.Code);
        Assert.AreEqual(Path.Combine(root, "Pages", "Item Edit.razor"), diagnostic.File);
    }

    [TestMethod]
    public async Task ExistingMultiProjectApplicationBuildsRunsUsesItsProfileAndStops()
    {
        var solution = await CreateRunnableSolution();
        var service = Service;
        var app = solution.Projects.Single(p => p.Name == "WorkspaceApp");
        Assert.IsTrue(app.IsRunnable);
        Assert.HasCount(1, app.LaunchProfiles);
        await using var execution = new DotNetWorkspaceExecution();
        var output = new ConcurrentQueue<WorkspaceLog>();
        var build = await execution.BuildAsync(solution, app.Path, "Debug", "", output.Enqueue, CancellationToken.None);
        Assert.AreEqual(0, build.ExitCode, string.Join("\n", output.Select(l => l.Text)));
        var source = Path.Combine(root, "Domain", "Greeting.cs");
        var document = await service.OpenDocumentAsync(solution, source);
        await service.SaveDocumentAsync(solution, document, document.Text.Replace("Original greeting", "Edited greeting"));
        build = await execution.BuildAsync(solution, app.Path, "Debug", "", output.Enqueue, CancellationToken.None);
        Assert.AreEqual(0, build.ExitCode, string.Join("\n", output.Select(l => l.Text)));
        await execution.StartAsync(solution, new(app.Path, "http"), output.Enqueue, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        string? address = null;
        while (address is null)
        {
            var running = execution.Running.Single();
            Assert.IsFalse(running.HasExited, string.Join("\n", output.Select(l => l.Text)));
            address = running.Url;
            if (address is null) await Task.Delay(100, timeout.Token);
        }
        var html = await http.GetStringAsync(address, timeout.Token);
        StringAssert.Contains(html, "Edited greeting");
        Assert.AreEqual("launch-profile-applied", await http.GetStringAsync(new Uri(new Uri(address), "/profile"), timeout.Token));
        await execution.StopAsync();
        Assert.HasCount(0, execution.Running);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync(address));
    }

    [TestMethod]
    public async Task InvalidCodeReturnsClickableDiagnosticsAndCancelledBuildStops()
    {
        var solution = await CreateRunnableSolution();
        var project = solution.Projects.Single(p => p.Name == "WorkspaceApp");
        var broken = Path.Combine(root, "WorkspaceApp", "Broken.cs");
        await File.WriteAllTextAsync(broken, "public class Broken { public MissingInventoryType Value { get; set; } }");
        await using var execution = new DotNetWorkspaceExecution();
        var result = await execution.BuildAsync(solution, project.Path, "Debug", "", _ => { }, CancellationToken.None);
        Assert.AreNotEqual(0, result.ExitCode);
        Assert.IsTrue(result.Diagnostics.Any(d => d.Code == "CS0246" && d.File == broken && d.Line == 1));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => execution.BuildAsync(solution, project.Path, "Debug", "", _ => { }, cancelled.Token));
        Assert.HasCount(0, execution.Running);
    }

    [TestMethod]
    public async Task BrowserHostCannotExecuteSolutions()
    {
        await using var execution = new UnavailableWorkspaceExecution();
        Assert.IsFalse(execution.Available);
        var solution = await CreateSourceSolution();
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => execution.BuildAsync(solution, null, "Debug", "", _ => { }, CancellationToken.None));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => execution.StartAsync(solution, new(solution.Projects[0].Path, ""), _ => { }, CancellationToken.None));
    }

    [TestMethod]
    public async Task ClosingAnOldWorkspaceCannotRemoveTheNewWorkspacesCloseGuard()
    {
        var guard = new WorkspaceCloseGuard();
        var oldWorkspace = guard.Register(() => Task.FromResult(true));
        using var currentWorkspace = guard.Register(() => Task.FromResult(false));
        oldWorkspace.Dispose();
        Assert.IsFalse(await guard.RequestCloseAsync());
        currentWorkspace.Dispose();
        Assert.IsTrue(await guard.RequestCloseAsync());
    }

    private async Task<WorkspaceSolution> CreateSourceSolution()
    {
        var folder = Path.Combine(root, "App");
        Directory.CreateDirectory(folder);
        var project = Path.Combine(folder, "App.csproj");
        await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        await File.WriteAllTextAsync(Path.Combine(folder, "Inventory.razor"), "@page \"/inventory\"\n<h1>Inventory</h1>\n");
        return await Service.OpenAsync(project);
    }

    private async Task<WorkspaceSolution> CreateRunnableSolution()
    {
        Directory.CreateDirectory(Path.Combine(root, "Domain"));
        var app = Path.Combine(root, "WorkspaceApp");
        Directory.CreateDirectory(Path.Combine(app, "Components"));
        Directory.CreateDirectory(Path.Combine(app, "Properties"));
        await File.WriteAllTextAsync(Path.Combine(root, "Workspace.slnx"), "<Solution><Project Path=\"Domain/Domain.csproj\"/><Project Path=\"WorkspaceApp/WorkspaceApp.csproj\"/></Solution>");
        await File.WriteAllTextAsync(Path.Combine(root, "Domain", "Domain.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        await File.WriteAllTextAsync(Path.Combine(root, "Domain", "Greeting.cs"), "namespace Domain; public static class Greeting { public const string Text = \"Original greeting\"; }");
        await File.WriteAllTextAsync(Path.Combine(app, "WorkspaceApp.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><ProjectReference Include=\"../Domain/Domain.csproj\"/></ItemGroup></Project>");
        await File.WriteAllTextAsync(Path.Combine(app, "Program.cs"), "using WorkspaceApp.Components; var builder = WebApplication.CreateBuilder(args); builder.Services.AddRazorComponents(); var app = builder.Build(); app.UseAntiforgery(); app.MapGet(\"/profile\", () => Environment.GetEnvironmentVariable(\"WORKSPACE_TEST_PROFILE\") ?? \"missing\"); app.MapRazorComponents<App>(); app.Run();");
        await File.WriteAllTextAsync(Path.Combine(app, "Components", "App.razor"), "@page \"/\"\n<h1>@Domain.Greeting.Text</h1>");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var launch = new { profiles = new { http = new { commandName = "Project", applicationUrl = $"http://127.0.0.1:{port}", environmentVariables = new { WORKSPACE_TEST_PROFILE = "launch-profile-applied" } } } };
        await File.WriteAllTextAsync(Path.Combine(app, "Properties", "launchSettings.json"), System.Text.Json.JsonSerializer.Serialize(launch));
        return await Service.OpenAsync(Path.Combine(root, "Workspace.slnx"));
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    private sealed class NoDialog : IWorkspaceDialog
    {
        public bool IsAvailable => false;
        public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
