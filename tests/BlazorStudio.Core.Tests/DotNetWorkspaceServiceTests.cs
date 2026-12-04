using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class DotNetWorkspaceServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BlazorStudioTests", Guid.NewGuid().ToString("N"));

    [TestMethod]
    public async Task OpenAsync_InspectsProjectWithoutChangingIt()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Components"));
        var projectPath = Path.Combine(_root, "Sample.csproj");
        var componentPath = Path.Combine(_root, "Components", "Home.razor");
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Example.Package" Version="1.0.0" /></ItemGroup>
            </Project>
            """;
        await File.WriteAllTextAsync(projectPath, project);
        await File.WriteAllTextAsync(componentPath, "<h1>Hello</h1>");
        var before = await File.ReadAllTextAsync(projectPath);
        var service = CreateService(restricted: true);

        var solution = await service.OpenAsync(projectPath);

        Assert.HasCount(1, solution.Projects);
        Assert.AreEqual("ASP.NET Core Web", solution.Projects[0].ProjectType);
        CollectionAssert.Contains(solution.Projects[0].TargetFrameworks, "net10.0");
        CollectionAssert.Contains(solution.Projects[0].PackageReferences, "Example.Package");
        Assert.IsTrue(solution.Projects[0].Children.Any(n => n.Name == "Components" && n.IsDirectory));
        Assert.AreEqual(before, await File.ReadAllTextAsync(projectPath));
    }

    [TestMethod]
    public async Task OpenAsync_RejectsPathOutsideRestrictedRoot()
    {
        Directory.CreateDirectory(_root);
        var service = CreateService(restricted: true);
        var outside = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".csproj");

        var exception = await Assert.ThrowsAsync<WorkspaceOperationException>(() => service.OpenAsync(outside));

        StringAssert.Contains(exception.Message, "must be inside");
    }

    [TestMethod]
    public async Task CreateAsync_UsesSdkAndReturnsInspectableSolution()
    {
        Directory.CreateDirectory(_root);
        var service = CreateService(restricted: true);
        var request = new NewProjectRequest
        {
            Template = ProjectTemplateKind.ClassLibrary,
            ProjectName = "Inventory.Domain",
            SolutionName = "Inventory",
            DestinationDirectory = _root,
            TargetFramework = "net10.0",
            IncludeSampleContent = false
        };

        var solution = await service.CreateAsync(request);

        Assert.IsTrue(solution.Path.EndsWith("Inventory.slnx", StringComparison.OrdinalIgnoreCase));
        Assert.HasCount(1, solution.Projects);
        Assert.AreEqual("Inventory.Domain", solution.Projects[0].Name);
        Assert.IsTrue(File.Exists(solution.Projects[0].Path));
    }

    private DotNetWorkspaceService CreateService(bool restricted) => new(_root, new NoDialog(), restricted);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class NoDialog : IWorkspaceDialog
    {
        public bool IsAvailable => false;
        public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
