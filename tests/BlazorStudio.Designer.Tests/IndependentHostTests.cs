using System.Diagnostics;
using System.Text.Json;

namespace BlazorStudio.Designer.Tests;

[TestClass]
public sealed class IndependentHostTests
{
    [TestMethod]
    public async Task RealInteractiveServerHostBuildsWithoutIdeCompilerOrToolingDependencies()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName,"BlazorStudio.slnx"))) root=root.Parent;
        Assert.IsNotNull(root);
        var sample=Path.Combine(root.FullName,"samples","EmbeddedDesignerHost");
        var start=new ProcessStartInfo("dotnet") { WorkingDirectory=sample,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true };
        foreach(var arg in new[] { "build","--ignore-failed-sources","-v:minimal","-nodeReuse:false" }) start.ArgumentList.Add(arg);
        using var process=Process.Start(start)!;
        var stdout=process.StandardOutput.ReadToEndAsync(); var stderr=process.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try { await process.WaitForExitAsync(timeout.Token); } catch { process.Kill(true); throw; }
        Assert.AreEqual(0,process.ExitCode,await stdout+await stderr);
        using var deps=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(sample,"bin","Debug","net10.0","EmbeddedDesignerHost.deps.json")));
        var names=deps.RootElement.GetProperty("libraries").EnumerateObject().Select(p=>p.Name.Split('/')[0]).ToArray();
        CollectionAssert.AreEquivalent(new[] { "EmbeddedDesignerHost","BlazorStudio.Designer","BlazorStudio.Forms","BlazorStudio.Contracts" },names);
        var assets=await File.ReadAllTextAsync(Path.Combine(sample,"obj","project.assets.json"));
        foreach(var unwanted in new[] { "BlazorStudio.Core/","BlazorStudio.Desktop/","BlazorStudio.Tooling/","Microsoft.CodeAnalysis/","Monaco" }) Assert.DoesNotContain(unwanted,assets);
    }
}
