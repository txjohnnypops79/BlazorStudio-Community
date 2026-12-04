using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class ProjectReliabilityTests
{
    [TestMethod]
    public void PreviewAssembliesAreCollectibleAndReleaseTheirResultTypeOnDispose()
    {
        var result = PageCompiler.Compile(PageDocument.CreateHomePage());
        Assert.IsNotNull(result.PageType);
        var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(result.PageType.Assembly);
        Assert.IsTrue(context!.IsCollectible);
        result.Dispose();
        Assert.IsNull(result.PageType);
        result.Dispose(); // stopping twice is harmless
    }

    [TestMethod]
    public void PageClassRenamePreservesStringsCommentsAndUnrelatedNames()
    {
        var page = PageDocument.CreateHomePage();
        page.Code = """
            // Home is a useful name in this comment.
            public partial class Home : PageBase
            {
                public Home() { }
                public string Caption => "Home";
                public int HomeCount => 1;
                public Home Copy() => new Home();
                public string ClassName => nameof(Home);
            }
            """;
        var original = page.Code;
        var preview = PageClassRefactoring.Preview(page, "Dashboard");
        Assert.AreEqual(original, page.Code);
        StringAssert.Contains(preview.UpdatedCode, "// Home is a useful name");
        StringAssert.Contains(preview.UpdatedCode, "\"Home\"");
        StringAssert.Contains(preview.UpdatedCode, "HomeCount");
        StringAssert.Contains(preview.UpdatedCode, "public Dashboard()");
        StringAssert.Contains(preview.UpdatedCode, "Dashboard Copy() => new Dashboard()");
        StringAssert.Contains(preview.UpdatedCode, "nameof(Dashboard)");
        page.Code = preview.UpdatedCode;
        page.Name = "Dashboard";
        using var result = PageCompiler.Compile(page);
        Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
    }

    [TestMethod]
    public async Task WebsiteExportRefusesOverwriteAndTraversalWithoutPartialOutput()
    {
        var root = Path.Combine(Path.GetTempPath(), "BlazorStudioExportTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var files = PageProject.CreateStarter().ExportFiles();
            var target = await GeneratedProjectWriter.WriteBundleAsync(root, "Website", files);
            var manualFile = Path.Combine(target, "Home.razor.cs");
            await File.AppendAllTextAsync(manualFile, "\n// My own changes\n");
            var manualCode = await File.ReadAllTextAsync(manualFile);
            await Assert.ThrowsAsync<InvalidOperationException>(() => GeneratedProjectWriter.WriteBundleAsync(root, "Website", files));
            Assert.AreEqual(manualCode, await File.ReadAllTextAsync(manualFile));
            await Assert.ThrowsAsync<InvalidOperationException>(() => GeneratedProjectWriter.WriteBundleAsync(root, "Bad", new Dictionary<string, string> { ["../escaped.cs"] = "bad" }));
            Assert.IsFalse(Directory.Exists(Path.Combine(root, "Bad")));
            Assert.IsFalse(File.Exists(Path.Combine(root, "escaped.cs")));
            Assert.HasCount(1, Directory.GetDirectories(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SavingReplacesTheProjectAndLeavesNoTemporaryFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "BlazorStudioSaveTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "website.blazorproject.json");
            ProjectFileWriter.Save(path, PageProject.CreateStarter().ToJson());
            var project = PageProject.FromJson(File.ReadAllText(path));
            project.OpenRoute("/inventory").Title = "Warehouse inventory";
            ProjectFileWriter.Save(path, project.ToJson());
            Assert.AreEqual("Warehouse inventory", PageProject.FromJson(File.ReadAllText(path)).ActivePage.Title);
            Assert.HasCount(1, Directory.GetFiles(root));
        }
        finally { Directory.Delete(root, true); }
    }
}
