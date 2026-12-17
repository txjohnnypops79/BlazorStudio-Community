using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BlazorStudio.Core.Services;
using BlazorStudio.Core.Runtime;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class NativeRazorTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "BlazorStudioNativeTests", Guid.NewGuid().ToString("N"));
    DotNetWorkspaceService Service => new(root, new NoDialog(), true);
    const string Source = "@page \"/inventory\"\r\n@inject GreetingService Greeting\r\n<section class=\"page\"><h1>Stock</h1><button @onclick=\"SharedClick\">Save</button><button @onclick=\"SharedClick\">Other</button><Widget />@if (true) { <p>Conditional</p> }@foreach (var x in items) { <span>@x</span> }</section>\r\n@code { void SharedClick() {} string Reusable(string x) => x.Trim(); }\r\n";

    [TestMethod]
    public async Task ProjectToolboxProducesStandaloneRazorAndPreservesTheRestOfThePage()
    {
        var solution = await CopyFixture();
        var project = solution.Projects.Single();
        var path = Path.Combine(root, "ToolboxExamples.razor");
        const string original = "@page \"/toolbox-examples\"\n<section></section>\n@code { string Existing() => \"Keep me\"; }";
        var document = await NativeRazorDocument.OpenAsync(original, path);
        var section = document.Elements.Single().Id;
        ControlKind[] needsComponent = [ControlKind.Tabs, ControlKind.TabPage, ControlKind.Carousel, ControlKind.BarChart];
        foreach (var kind in ToolboxCatalog.Groups.SelectMany(group => group.Components))
        {
            if (needsComponent.Contains(kind))
            {
                var before = document.Text;
                await Assert.ThrowsAsync<WorkspaceOperationException>(() => document.AddToolAsync(section, kind));
                Assert.AreEqual(before, document.Text);
                continue;
            }
            await document.AddToolAsync(section, kind);
            var tool = document.ChildrenOf(section).Last();
            var properties = NativeElementProperties.For(document, tool);
            Assert.IsTrue(properties.Any(p => p.Name == "class"), kind + " needs appearance properties");
            Assert.IsTrue(properties.Any(p => p.Name == "aria-label"), kind + " needs an accessible label");
            foreach (var property in properties) Assert.AreEqual(1, properties.Count(p => p.Name == property.Name));
        }
        StringAssert.Contains(document.Text, "type=\"date\"");
        StringAssert.Contains(document.Text, "<table class=\"table\">");
        Assert.IsTrue(document.Text.StartsWith(original[..original.IndexOf("</section>")], StringComparison.Ordinal));
        Assert.IsTrue(document.Text.EndsWith(original[original.IndexOf("</section>")..], StringComparison.Ordinal));
        var complete = document.Text;
        await document.UndoAsync();
        Assert.AreNotEqual(complete, document.Text);
        await document.RedoAsync();
        var dropdown = document.Elements.Single(e => e.Tag == "select");
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => document.AddToolAsync(dropdown.Id, ControlKind.Grid));
        Assert.AreEqual(complete, document.Text);
        var callback = NativeRazorEvents.EnsureDefaultHandler(document, dropdown.Id, null, "SelectionChanged");
        document = await NativeRazorDocument.OpenAsync(callback.RazorText, path);
        await document.SetAttributeAsync(dropdown.Id, "@onchange", callback.Name);
        await File.WriteAllTextAsync(path, document.Text);
        var logs = new ConcurrentQueue<WorkspaceLog>();
        await using var execution = new DotNetWorkspaceExecution();
        var build = await execution.BuildAsync(solution, project.Path, "Debug", "", logs.Enqueue, CancellationToken.None);
        Assert.AreEqual(0, build.ExitCode, string.Join("\n", logs.Select(line => line.Text)));
    }

    [TestMethod]
    public async Task ElementPropertiesUseTypesAndPreserveBindings()
    {
        var document = await NativeRazorDocument.OpenAsync("<img src=\"old.png\" /><input type=\"number\" min=\"0\" /><input type=\"checkbox\" /><input type=\"file\" /><input @bind=\"Name\" /><select><option value=\"one\">One</option></select>", "Fields.razor");
        var image = document.Elements[0];
        CollectionAssert.IsSubsetOf(new[] { "src", "alt", "width", "height" }, NativeElementProperties.For(document, image).Select(p => p.Name).ToArray());
        Assert.IsFalse(NativeElementProperties.For(document, image).Any(p => p.Name is "href" or "placeholder"));
        var number = document.Elements[1];
        Assert.IsTrue(NativeElementProperties.For(document, number).Any(p => p.Name == "min" && p.Editor == "number"));
        var file = document.Elements[3];
        Assert.IsFalse(NativeElementProperties.For(document, file).Any(p => p.Name == "value"));
        var bound = document.Elements[4];
        Assert.IsTrue(NativeElementProperties.IsReadOnly(bound, "value"));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => document.SetAttributeAsync(bound.Id, "value", "overwrite"));
        var checkbox = document.Elements[2];
        var handler = NativeRazorEvents.EnsureDefaultHandler(document, checkbox.Id, null);
        StringAssert.Contains(handler.RazorText, "ChangeEventArgs");
        Assert.AreEqual("@onchange", NativeRazorEvents.DefaultEvent(checkbox));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => document.SetBooleanAttributeAsync(checkbox.Id, "src", true));
        await document.SetBooleanAttributeAsync(checkbox.Id, "checked", true);
        Assert.IsTrue(document.Find(checkbox.Id).Attributes.Any(a => a.Name == "checked"));
        await document.SetBooleanAttributeAsync(checkbox.Id, "checked", false);
        Assert.IsFalse(document.Find(checkbox.Id).Attributes.Any(a => a.Name == "checked"));
        var select = document.Elements.Single(e => e.Tag == "select");
        Assert.AreEqual("option", document.ChildrenOf(select.Id).Single().Tag);
        StringAssert.Contains(document.Text, "@bind=\"Name\"");
    }

    [TestMethod]
    public async Task CompilerSpansExposeOnlySupportedStaticElements()
    {
        var document = await NativeRazorDocument.OpenAsync(Source, "Home.razor");
        Assert.IsTrue(document.Editable, string.Join("\n", document.Parse.Errors));
        CollectionAssert.AreEqual(new[] { "section", "h1", "button", "button", "p", "span" }, document.Elements.Select(e => e.Tag).ToArray());
        Assert.IsTrue(document.Elements[0].HasOpaqueContent);
        Assert.IsFalse(document.Elements[2].HasOpaqueContent);
        Assert.IsTrue(document.Notices.Any(n => n.Contains("Widget")));
        foreach (var node in document.Parse.Root!.Descendants()) { Assert.IsTrue(node.Start >= 0 && node.End <= Source.Length); }
        Assert.AreEqual("@onclick", document.Elements[2].Attributes.Single().Name);
        // Keep the Phase 2 record constructor/deconstruction contract available to existing hosts.
        var (id, tag, _, _, _, _, _, _) = document.Elements[0];
        Assert.AreEqual("section", tag); Assert.AreEqual(document.Elements[0].Id, id);
    }

    [TestMethod]
    public async Task GuardedSlotEditsStayInsideTheirSourceScope()
    {
        const string source = """
            @using System
            <PageTitle>Hidden metadata</PageTitle>
            <Gate><Header Title="Products"><Actions><button @onclick="Refresh"><span>Refresh</span></button></Actions></Header>
            <Grid TItem="Product" Columns="columns"><RowTemplate Context="item">@foreach(var part in item.Parts){<p>@part</p>}</RowTemplate></Grid>
            @if (!ready) {<p>Loading</p>} else {<article><span>Below minimum</span></article>}
            </Gate><div id="outside"></div>
            @code { List<Column> columns = new() { new() { Title = "On hand", Template = x => @<b>@x</b> } }; }
            """;
        var doc = await NativeRazorDocument.OpenAsync(source, "List.razor");
        var html = doc.RenderHtml();
        foreach (var expected in new[] { "Refresh", "Products", "<th>On hand</th>", "Below minimum" }) StringAssert.Contains(html, expected);
        Assert.DoesNotContain("Hidden metadata", html);
        var region = doc.DesignRegions.Single(r => !r.Loop);
        doc.ChooseBranch(region, 0);
        StringAssert.Contains(doc.RenderHtml(), "Loading");
        Assert.DoesNotContain("Below minimum", doc.RenderHtml());
        Assert.AreEqual(source, doc.Text);
        var span = doc.Elements.Single(e => doc.InnerText(e) == "Refresh");
        var outside = doc.Elements.Single(e => doc.Attribute(e, "id") == "outside");
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => doc.MoveAsync(span.Id, outside.Id));
        await doc.SetTextAsync(span.Id, "Reload items");
        Assert.AreEqual(source.Replace("<span>Refresh</span>", "<span>Reload items</span>"), doc.Text);
        Assert.AreEqual(0, doc.DesignRegions.Single(r => !r.Loop).Selected);
    }

    [TestMethod]
    public async Task TextAndAttributeEditsPreserveEveryUnrelatedSourceByte()
    {
        var document = await NativeRazorDocument.OpenAsync(Source, "Home.razor");
        await document.SetTextAsync(document.Elements.Single(e => e.Tag == "h1").Id, "New @stock <safe>");
        Assert.AreEqual(Source.Replace("<h1>Stock</h1>", "<h1>New &#64;stock &lt;safe&gt;</h1>"), document.Text);
        await document.SetAttributeAsync(document.Elements.Single(e => e.Tag == "h1").Id, "class", "small");
        Assert.AreEqual(Source.Replace("<h1>Stock</h1>", "<h1 class=\"small\">New &#64;stock &lt;safe&gt;</h1>"), document.Text);
        await document.UndoAsync(); await document.UndoAsync(); Assert.AreEqual(Source, document.Text);
        await document.RedoAsync(); StringAssert.Contains(document.Text, "New &#64;stock");
    }

    [TestMethod]
    public async Task DeletionPreservesSharedHandlersAndReusableLogicAndRejectsOpaqueParent()
    {
        var document = await NativeRazorDocument.OpenAsync(Source, "Home.razor");
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => document.DeleteAsync(document.Elements[0].Id));
        var button = document.Elements.First(e => e.Tag == "button"); var removed = document.Slice(button.Syntax);
        await document.DeleteAsync(button.Id);
        Assert.AreEqual(Source.Remove(button.Syntax.Start, removed.Length), document.Text);
        StringAssert.Contains(document.Text, "void SharedClick() {} string Reusable(string x) => x.Trim();");
        StringAssert.Contains(document.Text, "<button @onclick=\"SharedClick\">Other</button>");
        await document.UndoAsync(); Assert.AreEqual(Source, document.Text);
    }

    [TestMethod]
    public async Task ControlsWithCodeMoveAsWholeLinesInsideAFormComponent()
    {
        const string source = """
            @page "/login"
            <div class="card">
                <EditForm Model="model">
                    <div class="name">
                        <label>Name</label>
                    </div>
                    <div class="pass">
                        <label>Password</label>
                    </div>
                    <button type="submit" disabled="@busy">
                        @if (busy)
                        {
                            <span>Wait</span>
                        }
                        Login
                    </button>
                </EditForm>
            </div>
            @code { bool busy; object model = new(); }
            """;
        var doc = await NativeRazorDocument.OpenAsync(source, "Login.razor");
        var button = doc.Elements.Single(e => e.Tag == "button");
        var pass = doc.Elements.Single(e => doc.Attribute(e, "class") == "pass");
        var card = doc.ParentElement(pass.Id)!;
        Assert.IsTrue(button.HasOpaqueContent);

        // Drop before a sibling. The nearest HTML parent sits outside EditForm.
        var moved = await doc.MoveAsync(button.Id, card.Id, pass.Id);
        Assert.AreEqual("button", doc.Find(moved).Tag);
        StringAssert.Contains(doc.Text, """
                    </div>
                    <button type="submit" disabled="@busy">
                        @if (busy)
                        {
                            <span>Wait</span>
                        }
                        Login
                    </button>
                    <div class="pass">
            """);
        StringAssert.Contains(doc.Text, "    </div>" + doc.NewLine + "    </EditForm>");
        await doc.UndoAsync();
        Assert.AreEqual(source, doc.Text);

        // Drop inside a container takes one more level of indentation.
        button = doc.Elements.Single(e => e.Tag == "button");
        pass = doc.Elements.Single(e => doc.Attribute(e, "class") == "pass");
        await doc.MoveAsync(button.Id, pass.Id);
        StringAssert.Contains(doc.Text, """
                        <label>Password</label>
                        <button type="submit" disabled="@busy">
                            @if (busy)
            """);
        await doc.UndoAsync();

        // Delete names the code it would remove, and refuses until the caller includes it.
        var removing = await NativeRazorDocument.OpenAsync(source, "Login.razor");
        var login = removing.Elements.Single(e => e.Tag == "button").Id;
        CollectionAssert.AreEqual(new[] { "disabled=\"@busy\"", "@if (busy) { … }" }, removing.CodeInside([login]).ToArray());
        Assert.AreEqual(0, removing.CodeInside([removing.Elements.First(e => e.Tag == "label").Id]).Count);
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => removing.DeleteManyAsync([login]));
        await removing.DeleteManyAsync([login], includeCode: true);
        Assert.DoesNotContain("@if (busy)", removing.Text);
        await removing.UndoAsync();
        Assert.AreEqual(source, removing.Text);

        // Code still cannot leave its component.
        var outside = await NativeRazorDocument.OpenAsync(source, "Login.razor");
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => outside.MoveAsync(outside.Elements.Single(e => e.Tag == "button").Id, outside.Elements.Single(e => outside.Attribute(e, "class") == "card").Id));
    }

    [TestMethod]
    public async Task AddNestReorderAndTwoIndependentDocumentsUseSourceSpans()
    {
        const string text = "@page \"/\"\n<div><p>First</p><section></section></div>\n@code { void Keep() {} }";
        var first = await NativeRazorDocument.OpenAsync(text, "One.razor");
        var second = await NativeRazorDocument.OpenAsync(text, "Two.razor");
        await first.MoveAsync(first.Elements.Single(e => e.Tag == "p").Id, first.Elements.Single(e => e.Tag == "section").Id);
        StringAssert.Contains(first.Text, "<div><section><p>First</p></section></div>");
        await first.AddAsync(first.Elements.Single(e => e.Tag == "section").Id, "button");
        StringAssert.Contains(first.Text, "<button>Button</button>");
        StringAssert.Contains(first.Text, "@code { void Keep() {} }");
        Assert.AreEqual(text, second.Text);
        var parent = first.Elements.Single(e => e.Tag == "div");
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => first.MoveAsync(parent.Id, first.Elements.Single(e => e.Tag == "section").Id));
    }

    [TestMethod]
    public async Task DynamicAttributesCannotBeReplacedAndScriptsCannotRender()
    {
        var document = await NativeRazorDocument.OpenAsync("<div class=\"@Css\"><p>Safe</p>@Value<script>alert('no')</script><iframe src=\"https://example.com\"></iframe></div>", "Page.razor");
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => document.SetAttributeAsync(document.Elements[0].Id, "class", "changed"));
        var html = document.RenderHtml();
        Assert.IsFalse(html.Contains("<script", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(html.Contains("<iframe", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(html.Contains("alert('no')", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("class=\"@Css\"", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ClickHandlersReuseInlineAndSeparateMethodsAndPreserveCodeOnUndo()
    {
        var document = await NativeRazorDocument.OpenAsync(Source, "Home.razor");
        var handler = NativeRazorEvents.EnsureClickHandler(document, document.Elements.First(e => e.Tag == "button").Id, null);
        Assert.AreEqual(Source, handler.RazorText); Assert.AreEqual("SharedClick", handler.Name);
        Assert.IsFalse(handler.InCodeBehind);
        Assert.AreEqual(Source[..Source.IndexOf("void SharedClick", StringComparison.Ordinal)].Count(c => c == '\n') + 1, handler.Line);
        document = await NativeRazorDocument.OpenAsync("<button>Save</button>\n@code { string Keep() => \"yes\"; }", "Home.razor");
        handler = NativeRazorEvents.EnsureClickHandler(document, document.Elements[0].Id, null, "SaveClick");
        StringAssert.Contains(handler.RazorText, "private void SaveClick()"); StringAssert.Contains(handler.RazorText, "string Keep()");
        document = await NativeRazorDocument.OpenAsync(handler.RazorText, "Home.razor");
        await document.SetAttributeAsync(document.Elements[0].Id, "@onclick", handler.Name);
        await document.UndoAsync(); StringAssert.Contains(document.Text, "private void SaveClick()");
        const string code = "namespace App; public partial class Home { public string Keep() => \"yes\"; private Task SaveClick() => Task.CompletedTask; }";
        document = await NativeRazorDocument.OpenAsync("<button>Save</button>", "Home.razor");
        handler = NativeRazorEvents.EnsureClickHandler(document, document.Elements[0].Id, code, "SaveClick"); Assert.AreEqual(code, handler.CodeBehindText);
        Assert.IsTrue(handler.InCodeBehind);
        Assert.Throws<WorkspaceOperationException>(() => NativeRazorEvents.EnsureClickHandler(document, document.Elements[0].Id, code.Replace("Task SaveClick()", "int SaveClick()"), "SaveClick"));
    }

    [TestMethod]
    public async Task NativeFilesAreOrdinaryBlazorPartialsWithNoStudioDependency()
    {
        var solution = await CopyFixture();
        var project = solution.Projects.Single();
        var changes = await NativeRazorFiles.CreateAsync(solution, project.Path, root, "StockPage", "/stock", true);
        Assert.HasCount(3, changes);
        Assert.IsFalse(changes.Any(c => c.Text.Contains("PageBase") || c.Text.Contains("BlazorStudio.Core")));
        await Service.ApplyFileChangesAsync(solution, changes);
        var reopened = await Service.OpenAsync(project.Path);
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => NativeRazorFiles.CreateAsync(reopened, project.Path, root, "StockPage", "/different", false));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => NativeRazorFiles.CreateAsync(reopened, project.Path, root, "OtherPage", "/stock", false));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => NativeRazorFiles.CreateAsync(reopened, project.Path, root, "Escape/../Page", "/other", false));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => NativeRazorFiles.CreateAsync(reopened, project.Path, Path.GetDirectoryName(root)!, "Outside", "/other", false));
    }

    [TestMethod]
    public async Task TransactionPreflightPreventsPartialWritesExternalChangesAndOverwrites()
    {
        var solution = await CopyFixture(); var service = Service;
        var file = Path.Combine(root, "Components", "Pages", "Home.razor");
        var original = await service.OpenDocumentAsync(solution, file);
        var code = await service.OpenDocumentAsync(solution, file + ".cs");
        await File.AppendAllTextAsync(code.Path, "\n// outside edit");
        await Assert.ThrowsAsync<WorkspaceDocumentConflictException>(() => service.ApplyFileChangesAsync(solution, [new(original, file, "changed"), new(code, code.Path, "changed code")]));
        Assert.AreEqual(original.Text, await File.ReadAllTextAsync(file));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => service.ApplyFileChangesAsync(solution, [new(null, file, "overwrite")]));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => service.ApplyFileChangesAsync(solution, [new(null, Path.Combine(root, "..", "Escape.razor"), "escape")]));
        await File.WriteAllTextAsync(Path.Combine(root, ".blazorstudio-file-transaction.json"), "preserve recovery journal");
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => service.ApplyFileChangesAsync(solution, [new(original, file, "changed")]));
        Assert.AreEqual("preserve recovery journal", await File.ReadAllTextAsync(Path.Combine(root, ".blazorstudio-file-transaction.json")));
        Assert.AreEqual(original.Text, await File.ReadAllTextAsync(file));
    }

    [TestMethod]
    public async Task TransactionPreservesEncodingAndSupportsRenameDeleteFamilies()
    {
        var solution = await CopyFixture(); var service = Service;
        var file = Path.Combine(root, "Extra.razor"); await File.WriteAllTextAsync(file, "<h1>Old</h1>\r\n", new UnicodeEncoding(false, true));
        var original = await service.OpenDocumentAsync(solution, file);
        var target = Path.Combine(root, "Renamed.razor");
        var saved = (await service.ApplyFileChangesAsync(solution, [new(original, target, "<h1>New</h1>\r\n")])).Single();
        Assert.IsFalse(File.Exists(file)); Assert.AreEqual(original.EncodingName, saved.EncodingName); Assert.AreEqual(original.HasBom, saved.HasBom);
        CollectionAssert.AreEqual(new byte[] { 255, 254 }, (await File.ReadAllBytesAsync(target))[..2]);
        await service.ApplyFileChangesAsync(solution, [new(saved, null, "")]); Assert.IsFalse(File.Exists(target));
        Assert.IsFalse(Directory.EnumerateFiles(root, "*.blazorstudio-*", SearchOption.AllDirectories).Any());
        Assert.AreEqual("namespace App; public partial class NewName { public NewName() {} int Other() => 1; }", NativeRazorFiles.RenamePartial("namespace App; public partial class OldName { public OldName() {} int Other() => 1; }", "OldName", "NewName"));
    }

    [TestMethod]
    public async Task FailedMultiFileCommitRollsBackPreviouslyMovedSources()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("This test relies on Windows file sharing restrictions.");
        var solution = await CopyFixture(); var service = Service;
        var original = await service.OpenDocumentAsync(solution, Path.Combine(root, "Components", "Pages", "Home.razor"));
        var code = await service.OpenDocumentAsync(solution, original.Path + ".cs");
        using (var locked = new FileStream(code.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAsync<IOException>(() => service.ApplyFileChangesAsync(solution, [new(original, original.Path, "changed Razor"), new(code, code.Path, "changed C#")]));
        }
        Assert.AreEqual(original.Text, await File.ReadAllTextAsync(original.Path));
        Assert.AreEqual(code.Text, await File.ReadAllTextAsync(code.Path));
        Assert.IsFalse(File.Exists(Path.Combine(root, ".blazorstudio-file-transaction.json")));
        Assert.IsFalse(Directory.EnumerateFiles(root, "*.blazorstudio-*", SearchOption.AllDirectories).Any());
    }

    [TestMethod]
    public async Task BuiltInFormComponentsDrawTheirHtmlControls()
    {
        const string source = """
            <NavigationLock ConfirmExternalNavigation="true" />
            <EditForm Model="@model" OnValidSubmit="@Save" class="login-form">
                <DataAnnotationsValidator />
                <ValidationSummary />
                <label for="user">User</label>
                <InputText id="user" @bind-Value="model.User" class="form-control" placeholder="Username" />
                <InputText id="pass" @bind-Value="model.Password" type="password" class="form-control" />
                <ValidationMessage For="@(() => model.User)" />
                <InputNumber @bind-Value="model.Count" class="@countClass" />
                <InputCheckbox @bind-Value="model.Remember" />
                <InputTextArea @bind-Value="model.Notes" rows="3" />
                <InputSelect @bind-Value="model.Role" class="form-select"><option value="a">Admin</option></InputSelect>
            </EditForm>
            """;
        var document = await NativeRazorDocument.OpenAsync(source, "Login.razor");
        // Each control also carries its source position, so it can be moved.
        StringAssert.Contains(document.RenderHtml(), "data-native-source=");
        var html = System.Text.RegularExpressions.Regex.Replace(document.RenderHtml(), " data-native-source=\"\\d+\" data-native-free=\"style\"", "");
        StringAssert.Contains(html, "<form data-native-boundary data-native-form-control=\"EditForm\" class=\"login-form\">");
        StringAssert.Contains(html, "<input data-native-boundary data-native-form-control=\"InputText\" type=\"text\" id=\"user\" class=\"form-control\" placeholder=\"Username\" readonly tabindex=\"-1\" />");
        StringAssert.Contains(html, "type=\"password\" id=\"pass\"");
        StringAssert.Contains(html, "data-native-form-control=\"InputNumber\" type=\"number\" readonly");
        StringAssert.Contains(html, "type=\"checkbox\"");
        StringAssert.Contains(html, "<textarea data-native-boundary data-native-form-control=\"InputTextArea\" rows=\"3\" readonly tabindex=\"-1\"></textarea>");
        StringAssert.Contains(html, "<select data-native-boundary data-native-form-control=\"InputSelect\" class=\"form-select\"><option");
        StringAssert.Contains(html, ">Admin</option></select>");
        Assert.DoesNotContain("Validation", html, "Validation output is empty until the running form has errors.");
        Assert.DoesNotContain("model.", html, "Bound values and expressions are never rendered.");
        Assert.DoesNotContain("NavigationLock", html, "Components without page output draw nothing.");
        Assert.AreEqual(source, document.Text);
    }

    [TestMethod]
    public async Task ExistingHandlersRejectLambdasWrongSignaturesAndMemberCollisions()
    {
        var model = await NativeRazorDocument.OpenAsync("<button @onclick=\"() => Save(1)\">Save</button>", "Page.razor");
        Assert.Throws<WorkspaceOperationException>(() => NativeRazorEvents.EnsureClickHandler(model, model.Elements[0].Id, null));
        model = await NativeRazorDocument.OpenAsync("<button>Save</button>", "Page.razor");
        Assert.Throws<WorkspaceOperationException>(() => NativeRazorEvents.EnsureClickHandler(model, model.Elements[0].Id, "partial class Page { int Save; }", "Save"));
        Assert.Throws<WorkspaceOperationException>(() => NativeRazorEvents.EnsureClickHandler(model, model.Elements[0].Id, "partial class Page { async void Save() {} }", "Save"));
        Assert.Throws<WorkspaceOperationException>(() => NativeRazorEvents.EnsureClickHandler(model, model.Elements[0].Id, "partial class Page { void Save(int value) {} }", "Save"));
        var handler = NativeRazorEvents.EnsureClickHandler(model, model.Elements[0].Id, "partial class Page { void Save(Microsoft.AspNetCore.Components.Web.MouseEventArgs e) {} }", "Save");
        Assert.AreEqual("Save", handler.Name);
    }

    [TestMethod]
    public async Task ActualExistingProjectEditsBuildRunReopenAndPreserveBusinessLogic()
    {
        var solution = await CopyFixture(); var service = Service; var project = solution.Projects.Single();
        var path = Path.Combine(root, "Components", "Pages", "Home.razor");
        var original = await service.OpenDocumentAsync(solution, path);
        var code = await service.OpenDocumentAsync(solution, path + ".cs");
        var document = await NativeRazorDocument.OpenAsync(original.Text, path);
        var untouched = document.Parse.Root!.Descendants().Where(n => n.Kind == "RazorDirectiveSyntax" || n.Kind == "CSharpCodeBlockSyntax" && n.Children.Any(c => c.Kind == "CSharpTransitionSyntax")).Select(document.Slice).ToArray();
        await document.SetTextAsync(document.Elements.Single(e => e.Tag == "h1").Id, "Edited actual Inventory Home");
        await document.DeleteAsync(document.Elements.First(e => e.Tag == "button").Id);
        foreach (var block in untouched) StringAssert.Contains(document.Text, block);
        await service.ApplyFileChangesAsync(solution, [new(original, path, document.Text)]);
        // Create outside Components so validity does not depend on its _Imports.razor.
        var changes = await NativeRazorFiles.CreateAsync(solution, project.Path, root, "StockPage", "/stock", true);
        await service.ApplyFileChangesAsync(solution, changes);
        var pagePath = changes[0].Destination!;
        var page = await service.OpenDocumentAsync(solution, pagePath);
        var behind = await service.OpenDocumentAsync(solution, pagePath + ".cs");
        var model = await NativeRazorDocument.OpenAsync(page.Text, pagePath);
        await model.AddAsync(model.Elements[0].Id, "button");
        var handler = NativeRazorEvents.EnsureClickHandler(model, model.Elements.Single(e => e.Tag == "button").Id, behind.Text, "CountClick");
        await model.SetAttributeAsync(model.Elements.Single(e => e.Tag == "button").Id, "@onclick", handler.Name);
        await service.ApplyFileChangesAsync(solution, [new(page, pagePath, model.Text), new(behind, behind.Path, handler.CodeBehindText!)]);
        solution = await service.OpenAsync(project.Path);
        var reopened = await service.OpenDocumentAsync(solution, path);
        var resumed = await NativeRazorDocument.OpenAsync(reopened.Text, path);
        Assert.AreEqual("Edited actual Inventory Home", resumed.InnerText(resumed.Elements.Single(e => e.Tag == "h1")));
        await resumed.SetAttributeAsync(resumed.Elements.Single(e => e.Tag == "h1").Id, "title", "Reopened and edited");
        await service.SaveDocumentAsync(solution, reopened, resumed.Text);
        Assert.AreEqual(code.Text, (await service.OpenDocumentAsync(solution, code.Path)).Text);
        StringAssert.Contains(resumed.Text, "private void SharedClick() { clicks++; }");
        StringAssert.Contains(resumed.Text, "ReusableBusinessRule");
        var presentation = await NativeRazorPresentation.BuildAsync(resumed, solution, service);
        StringAssert.Contains(presentation, "Existing application layout"); StringAssert.Contains(presentation, "Edited actual Inventory Home");
        StringAssert.Contains(presentation, "inventory-page{background:white"); StringAssert.Contains(presentation, "default-src 'none'");
        var output = new ConcurrentQueue<WorkspaceLog>(); await using var execution = new DotNetWorkspaceExecution();
        var result = await execution.BuildAsync(solution, project.Path, "Debug", "", output.Enqueue, CancellationToken.None);
        Assert.AreEqual(0, result.ExitCode, string.Join("\n", output.Select(l => l.Text)));
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        Directory.CreateDirectory(Path.Combine(root, "Properties"));
        await File.WriteAllTextAsync(Path.Combine(root, "Properties", "launchSettings.json"), System.Text.Json.JsonSerializer.Serialize(new { profiles = new { http = new { commandName = "Project", applicationUrl = $"http://127.0.0.1:{port}", environmentVariables = new { ASPNETCORE_ENVIRONMENT = "Development" } } } }));
        solution = await service.OpenAsync(project.Path);
        await execution.StartAsync(solution, new(project.Path, "http"), output.Enqueue, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        while (execution.Running.Single().Url is null) { Assert.IsFalse(execution.Running.Single().HasExited, string.Join("\n", output.Select(l => l.Text))); await Task.Delay(100, timeout.Token); }
        using var http = new HttpClient();
        var address = execution.Running.Single().Url!;
        var html = await http.GetStringAsync(address, timeout.Token);
        foreach (var expected in new[] { "Edited actual Inventory Home", "Existing application layout", "Real dependency injection works", "Existing custom component", "Conditional content preserved", "SKU-A", "Shared handler" }) StringAssert.Contains(html, expected);
        StringAssert.Contains(await http.GetStringAsync(address.TrimEnd('/') + "/stock", timeout.Token), "StockPage");
        await execution.StopAsync();
        page = await service.OpenDocumentAsync(solution, pagePath); model = await NativeRazorDocument.OpenAsync(page.Text, pagePath);
        await model.DeleteAsync(model.Elements.Single(e => e.Tag == "button").Id);
        await service.SaveDocumentAsync(solution, page, model.Text);
        StringAssert.Contains((await service.OpenDocumentAsync(solution, behind.Path)).Text, "private void CountClick()");
        result = await execution.BuildAsync(solution, project.Path, "Debug", "", output.Enqueue, CancellationToken.None);
        Assert.AreEqual(0, result.ExitCode, string.Join("\n", output.Select(l => l.Text)));
    }

    async Task<WorkspaceSolution> CopyFixture()
    {
        var fixture = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/NativeProjectAcceptance"));
        Directory.CreateDirectory(root);
        foreach (var file in Directory.EnumerateFiles(fixture, "*", SearchOption.AllDirectories).Where(f => !Path.GetRelativePath(fixture, f).Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj")))
        { var target = Path.Combine(root, Path.GetRelativePath(fixture, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
        return await Service.OpenAsync(Path.Combine(root, "NativeProjectAcceptance.csproj"));
    }
    public void Dispose()
    {
        var full = Path.GetFullPath(root);
        if (!full.StartsWith(Path.Combine(Path.GetTempPath(), "BlazorStudioNativeTests") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unexpected test cleanup path.");
        if (Directory.Exists(full)) Directory.Delete(full, true);
    }
    sealed class NoDialog : IWorkspaceDialog
    {
        public bool IsAvailable => false;
        public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
