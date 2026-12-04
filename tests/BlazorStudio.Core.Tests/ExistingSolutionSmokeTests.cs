using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class ExistingSolutionSmokeTests
{
    [TestMethod]
    public async Task OptInExistingSolutionOpensSiblingProjectsAndRazorWithoutChangingSource()
    {
        var path = Environment.GetEnvironmentVariable("BLAZORSTUDIO_EXISTING_SOLUTION");
        if (string.IsNullOrWhiteSpace(path)) Assert.Inconclusive("Set BLAZORSTUDIO_EXISTING_SOLUTION for the optional real-solution inspection.");
        var workspace = new DotNetWorkspaceService(Path.GetDirectoryName(path)!, new NoDialog(), restrictToDefaultDirectory: false);
        var before = await File.ReadAllBytesAsync(path);
        var solution = await workspace.OpenAsync(path);
        Assert.IsGreaterThan(1, solution.Projects.Count);
        Assert.IsTrue(solution.Projects.Any(p => p.IsRunnable));
        Assert.IsTrue(solution.Projects.Any(p => p.ProjectType == "Blazor WebAssembly"));
        var razor = solution.Projects.SelectMany(p => Flatten(p.Children)).First(n => !n.IsDirectory && n.Name.EndsWith(".razor", StringComparison.OrdinalIgnoreCase));
        var sourceBefore = await File.ReadAllBytesAsync(razor.Path);
        var document = await workspace.OpenDocumentAsync(solution, razor.Path);
        Assert.IsFalse(string.IsNullOrWhiteSpace(document.Text));
        CollectionAssert.AreEqual(sourceBefore, await File.ReadAllBytesAsync(razor.Path));
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(path));
    }
    private static IEnumerable<WorkspaceNode> Flatten(IEnumerable<WorkspaceNode> nodes)
    {
        foreach (var node in nodes) { yield return node; foreach (var child in Flatten(node.Children)) yield return child; }
    }
    private sealed class NoDialog : IWorkspaceDialog
    {
        public bool IsAvailable => false;
        public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
