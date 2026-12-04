using System.Diagnostics;
using System.Reflection;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class BindingTests
{
    [TestMethod]
    public void ExistingAndBindingSamplesCompile()
    {
        foreach (var project in new[] { PageDocument.CreateSample(), PageDocument.CreateEmpty(), PageDocument.CreateBindingSample() })
        {
            var result = PageCompiler.Compile(project);
            Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
        }
    }

    [TestMethod]
    public void NullNestedModelReportsBindingErrorWithoutThrowing()
    {
        var project = BoundPage();
        project.Code = project.Code.Replace("public Address Shipping { get; } = new();", "public Address Shipping { get; } = null;");
        project.Controls[0].Binding.Source = "Shipping.City";
        var result = PageCompiler.Compile(project);
        Assert.IsNotNull(result.PageType);
        using var page = (PageBase)Activator.CreateInstance(result.PageType)!;
        var messages = new List<string>();
#pragma warning disable BL0005 // Deliberately exercise the error callback without attaching a renderer.
        page.OnRuntimeError = messages.Add;
#pragma warning restore BL0005
        page.RefreshBindings();
        page.RefreshBindings();
        Assert.HasCount(1, messages);
        StringAssert.Contains(messages[0], "NameInput");
    }

    private static PageDocument BoundPage()
    {
        var project = PageDocument.CreateEmpty();
        project.Code = """
            public partial class Page1 : PageBase
            {
                public string Customer { get; set; } = "Ada";
                public bool Active { get; set; } = true;
                public string ReadOnlyName => "Read only";
                public List<string> Categories { get; } = new() { "Tools", "Safety" };
                public List<Product> Products { get; } = new() { new(1, "Drill") };
                public record Product(int Id, string Name);
                public Address Shipping { get; } = new();
                public class Address { public string City { get; set; } = "Austin"; }
            }
            """;
        Add(ControlKind.TextBox, "NameInput", "Customer", BindingMode.TwoWay);
        Add(ControlKind.Label, "NameLabel", "Customer");
        Add(ControlKind.CheckBox, "ActiveInput", "Active", BindingMode.TwoWay);
        Add(ControlKind.Dropdown, "CategoryInput", "Customer", BindingMode.TwoWay).Binding.CollectionSource = "Categories";
        Add(ControlKind.Grid, "ItemsGrid", "").Binding.CollectionSource = "Products";
        return project;

        FsControl Add(ControlKind kind, string name, string source, BindingMode mode = BindingMode.OneWay)
        {
            var control = PageDocument.NewControl(kind, name, 0, 0);
            control.Binding.Source = source;
            control.Binding.Mode = mode;
            project.Controls.Add(control);
            return control;
        }
    }

    [TestMethod]
    public void CatalogOffersCompatibleTypedMembersAndNestedProperties()
    {
        var project = BoundPage();
        var members = BindingCatalog.Inspect(project);
        Assert.IsTrue(members.Any(m => m.Path == "Shipping.City" && m.IsString && m.Writable));
        Assert.IsTrue(members.Any(m => m.Path == "ReadOnlyName" && !m.Writable));
        var products = members.Single(m => m.Path == "Products");
        CollectionAssert.Contains(products.Columns.ToList(), "Name");
        Assert.IsFalse(BindingCatalog.SupportsValue(project.Controls[0], members.Single(m => m.Path == "Active")));
    }

    [TestMethod]
    public void GeneratedBindingsReadWriteAndRefreshOtherControls()
    {
        var project = BoundPage();
        var result = PageCompiler.Compile(project);
        Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
        using var page = (PageBase)Activator.CreateInstance(result.PageType)!;
        page.RefreshBindings();
        Assert.AreEqual("Ada", page["NameInput"].Value);
        Assert.IsTrue(page["ActiveInput"].Checked);
        Assert.AreEqual(1, page["ItemsGrid"].GetRows().Count());
        Assert.HasCount(2, page["CategoryInput"].Items);
        page["NameInput"].Value = "Grace";
        result.PageType.GetMethod("WriteBindingCore", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, ["NameInput"]);
        page.RefreshBindings();
        Assert.AreEqual("Grace", page["NameLabel"].Text);
        Assert.AreEqual("Grace", result.PageType.GetProperty("Customer")!.GetValue(page));
    }

    [TestMethod]
    public void InvalidAndReadOnlyBindingsFailWithActionableDiagnostics()
    {
        var project = BoundPage();
        project.Controls[0].Binding.Source = "ReadOnlyName";
        Assert.IsTrue(PageCompiler.Compile(project).Errors.Any(e => e.Id == "FSB001"));
        project.Controls[0].Binding.Source = "Customer; throw new Exception()";
        Assert.IsFalse(BindingCatalog.IsMemberPath(project.Controls[0].Binding.Source));
        Assert.IsTrue(PageCompiler.Compile(project).Errors.Any(e => e.Id == "FSB001"));
    }

    [TestMethod]
    public void BindingsRoundTripWithoutChangingUserCodeOrAddingMembers()
    {
        var project = BoundPage();
        var original = project.Code;
        var reopened = PageDocument.FromJson(project.ToJson());
        Assert.AreEqual("Customer", reopened.Controls[0].Binding.Source);
        Assert.AreEqual(BindingMode.TwoWay, reopened.Controls[0].Binding.Mode);
        Assert.AreEqual("Products", reopened.Controls[^1].Binding.CollectionSource);
        CodeGenerator.Designer(reopened, false);
        CodeGenerator.Razor(reopened);
        Assert.AreEqual(original, reopened.Code);
        Assert.AreEqual(original.TrimEnd(), CodeGenerator.CodeBehind(reopened).Split("namespace MyApp;\n\n")[1].TrimEnd());
    }

    [TestMethod]
    [DataRow("before")]
    [DataRow("deleted")]
    [DataRow("restored")]
    [DataRow("homepage")]
    [DataRow("toolbox")]
    [DataRow("gallery")]
    public async Task ExportedBoundRazorBuildsWithRealRazorSdk(string lifecycle)
    {
        var project = lifecycle == "gallery" ? PageTemplates.ComponentGallery() : lifecycle == "toolbox" ? ToolboxTests.AllComponents() : lifecycle == "homepage" ? PageDocument.CreateHomePage() : BoundPage();
        project.Code = HandlerCatalog.Ensure(project, "SaveItem");
        var button = PageDocument.NewControl(ControlKind.Button, "SaveButton", 0, 0);
        button.OnClick = "SaveItem";
        project.Controls.Add(button);
        var originalCode = project.Code;
        if (lifecycle is "deleted" or "restored")
        {
            var commands = new DesignerCommands(project);
            foreach (var id in new[] { button.Id, project.Controls[0].Id, project.Controls.Single(c => c.Name == "ItemsGrid").Id })
                commands.Delete(commands.PreviewDelete(id));
            if (lifecycle == "restored") { commands.Undo(); commands.Undo(); commands.Undo(); }
        }
        Assert.AreEqual(originalCode, project.Code);
        var folder = Path.Combine(Path.GetTempPath(), "BlazorStudioBindingTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var assemblyPath = System.Security.SecurityElement.Escape(typeof(PageBase).Assembly.Location);
            var designerAssemblyPath = System.Security.SecurityElement.Escape(typeof(ControlView).Assembly.Location);
            var contractsAssemblyPath = System.Security.SecurityElement.Escape(typeof(FsControl).Assembly.Location);
            await File.WriteAllTextAsync(Path.Combine(folder, "BindingExport.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk.Razor">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
                  <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" />
                    <Reference Include="BlazorStudio.Core"><HintPath>{assemblyPath}</HintPath></Reference>
                    <Reference Include="BlazorStudio.Designer"><HintPath>{designerAssemblyPath}</HintPath></Reference>
                    <Reference Include="BlazorStudio.Contracts"><HintPath>{contractsAssemblyPath}</HintPath></Reference>
                  </ItemGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(Path.Combine(folder, project.Name + ".razor"), CodeGenerator.Razor(project));
            await File.WriteAllTextAsync(Path.Combine(folder, project.Name + ".razor.cs"), CodeGenerator.CodeBehind(project));
            await File.WriteAllTextAsync(Path.Combine(folder, project.Name + ".Designer.cs"), CodeGenerator.Designer(project, true));
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            start.ArgumentList.Add("build");
            start.ArgumentList.Add("--ignore-failed-sources");
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch { process.Kill(true); throw; }
            Assert.AreEqual(0, process.ExitCode, await stdout + await stderr);
        }
        finally { Directory.Delete(folder, true); }
    }
}
