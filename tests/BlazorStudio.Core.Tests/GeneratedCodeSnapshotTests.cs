using System.Text.RegularExpressions;
using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

/// <summary>
/// Locks the exact source that Studio generates for users, so every generator change shows up as a reviewable diff.
/// After an intended change, run the tests with BLAZORSTUDIO_UPDATE_SNAPSHOTS=1 and review the changed .snap files.
/// </summary>
[TestClass]
public sealed partial class GeneratedCodeSnapshotTests
{
    [TestMethod]
    public async Task NewRazorPage()
    {
        var root = TemporaryDirectory();
        try
        {
            var project = Path.Combine(root, "StockApp.csproj");
            File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><RootNamespace>StockApp</RootNamespace></PropertyGroup></Project>");
            var solution = new WorkspaceSolution { Name = "StockApp", Path = Path.Combine(root, "StockApp.slnx"), RootDirectory = root, Projects = [new WorkspaceProject { Name = "StockApp", Path = project, ProjectType = "Blazor Web App" }] };
            var changes = await NativeRazorFiles.CreateAsync(solution, project, root, "StockPage", "/stock", scopedCss: true);
            VerifyAll("RazorPage", ByFileName(changes));
        }
        finally { Directory.Delete(root, true); }
    }

    static void VerifyAll(string folder, IReadOnlyDictionary<string, string> files)
    {
        var directory = Path.Combine(RepositoryRoot(), "tests", "BlazorStudio.Core.Tests", "Snapshots", folder);
        var update = Environment.GetEnvironmentVariable("BLAZORSTUDIO_UPDATE_SNAPSHOTS") == "1";
        if (update)
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
            foreach (var (name, text) in files)
            {
                var path = SnapshotPath(directory, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Normalize(text));
            }
            return;
        }

        var expected = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.snap", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(directory, path)[..^5].Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray()
            : [];
        CollectionAssert.AreEqual(expected, files.Keys.Order(StringComparer.Ordinal).ToArray(), "The set of generated files changed. Set BLAZORSTUDIO_UPDATE_SNAPSHOTS=1 to accept it.");
        foreach (var (name, text) in files)
            Assert.AreEqual(Normalize(File.ReadAllText(SnapshotPath(directory, name))), Normalize(text), $"{folder}/{name} changed. Set BLAZORSTUDIO_UPDATE_SNAPSHOTS=1 to accept it.");
    }

    // The .snap suffix keeps generated .cs and .razor files out of the test build.
    static string SnapshotPath(string directory, string name) => Path.Combine(directory, name.Replace('/', Path.DirectorySeparatorChar) + ".snap");

    // Git may check files out with CRLF on Windows; compare content, not line endings.
    // That includes line endings escaped inside JSON strings, such as saved page code.
    // Control ids are random GUIDs today, so number them in order of first appearance.
    static string Normalize(string text)
    {
        var ids = new Dictionary<string, string>();
        text = GuidPattern().Replace(text.Replace("\r\n", "\n").Replace("\\r\\n", "\\n"), match =>
            ids.TryGetValue(match.Value, out var id) ? id : ids[match.Value] = $"id{ids.Count + 1}");
        return text.TrimEnd() + "\n";
    }

    [GeneratedRegex("\\b[0-9a-f]{32}\\b")]
    private static partial Regex GuidPattern();

    static Dictionary<string, string> ByFileName(IEnumerable<WorkspaceFileChange> changes) => changes.ToDictionary(change => Path.GetFileName(change.Destination)!, change => change.Text);

    static string TemporaryDirectory() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bs-snapshot-" + Guid.NewGuid().ToString("N"))).FullName;

    static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "BlazorStudio.slnx"))) root = root.Parent;
        return root?.FullName ?? throw new InvalidOperationException("Could not find the repository root.");
    }
}
