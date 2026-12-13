using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class ToolboxTests
{
    public static PageDocument AllComponents()
    {
        var page = PageDocument.CreateEmpty();
        foreach (var kind in Enum.GetValues<ControlKind>())
        {
            var component = PageDocument.NewControl(kind, kind + "Example", 0, 0);
            // Tab pages and accordion sections belong inside their matching parent.
            if (kind == ControlKind.TabPage) component.ParentId = page.Controls.Single(c => c.Kind == ControlKind.Tabs).Id;
            if (kind == ControlKind.AccordionItem) component.ParentId = page.Controls.Single(c => c.Kind == ControlKind.Accordion).Id;
            page.Controls.Add(component);
        }
        return page;
    }

    [TestMethod]
    public void CatalogContainsEveryComponentExactlyOnce()
    {
        var catalog = ToolboxCatalog.Groups.SelectMany(g => g.Components).ToArray();
        CollectionAssert.AreEquivalent(Enum.GetValues<ControlKind>(), catalog);
        Assert.AreEqual(catalog.Length, catalog.Distinct().Count());
    }

    [TestMethod]
    public void ProControlsAreExactlyTheTenAgreedControls()
    {
        CollectionAssert.AreEquivalent(new[]
        {
            ControlKind.Navbar, ControlKind.Tabs, ControlKind.TabPage, ControlKind.Accordion, ControlKind.AccordionItem,
            ControlKind.Carousel, ControlKind.Dialog, ControlKind.Grid, ControlKind.StatCard, ControlKind.BarChart
        }, ToolboxCatalog.ProControls.ToArray());
        foreach (var kind in ToolboxCatalog.ProControls) Assert.IsFalse(string.IsNullOrWhiteSpace(ToolboxCatalog.ProDescription(kind)), kind.ToString());
    }

    [TestMethod]
    public void GalleryIncludesEveryCommunityComponentAndSharedTypedDataWithoutBrokenParents()
    {
        var page = PageTemplates.ComponentGallery();
        foreach (var kind in Enum.GetValues<ControlKind>())
            Assert.AreEqual(!ToolboxCatalog.IsPro(kind), page.Controls.Any(c => c.Kind == kind), kind.ToString());
        ControlRegistry.Validate(page);
        using var result = PageCompiler.Compile(page);
        Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
        using var runtime = (PageBase)Activator.CreateInstance(result.PageType)!;
        runtime.RefreshBindings();
        Assert.HasCount(3, runtime["DataListExample"].GetRows().ToList());
    }

    [TestMethod]
    public async Task EveryComponentSurvivesSaveCompileAndActualBlazorRendering()
    {
        var page = PageDocument.FromJson(AllComponents().ToJson());
        var originalCode = page.Code;
        var result = PageCompiler.Compile(page);
        Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime, NoJs>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync(result.PageType, ParameterView.Empty)).ToHtmlString());
        foreach (var expected in new[] { "type=\"date\"", "type=\"file\"", "<progress", "fs-data-list" })
            StringAssert.Contains(html, expected);
        // Community keeps every Pro control as a marked placeholder instead of running it.
        foreach (var kind in ToolboxCatalog.ProControls)
            StringAssert.Contains(html, $"data-pro-control=\"{kind}\"");
        foreach (var removed in new[] { "fs-carousel", "role=\"tablist\"", "fs-bar-chart", "fs-stat-card", "<dialog" })
            Assert.IsFalse(html.Contains(removed, StringComparison.Ordinal), removed);
        Assert.AreEqual(originalCode, page.Code);
        var reopened = PageDocument.FromJson(page.ToJson());
        Assert.HasCount(2, reopened.Controls.Single(c => c.Kind == ControlKind.Carousel).Slides);
        Assert.AreEqual(page.ToJson(), reopened.ToJson());
    }

    [TestMethod]
    public void ExportedProControlKeepsItsChildrenInsideAMarkedPlaceholder()
    {
        var page = PageDocument.CreateEmpty();
        var navbar = PageDocument.NewControl(ControlKind.Navbar, "MainNav", 0, 0);
        var link = PageDocument.NewControl(ControlKind.NavLink, "HomeLink", 0, 0);
        link.ParentId = navbar.Id;
        page.Layout = PageLayout.Responsive;
        page.Controls.AddRange([navbar, link]);
        var razor = CodeGenerator.Razor(page);
        StringAssert.Contains(razor, "Navbar is a Blazor Studio Pro control");
        StringAssert.Contains(razor, "data-pro-control=\"Navbar\"");
        Assert.IsTrue(razor.IndexOf("data-pro-control", StringComparison.Ordinal) < razor.IndexOf("HomeLink.SafeHref", StringComparison.Ordinal));
        Assert.IsFalse(razor.Contains("<nav ", StringComparison.Ordinal));
    }

    [TestMethod]
    public void CompositeDefaultsHaveUniqueOwnedChildrenAndUndoTogether()
    {
        var page = PageDocument.CreateEmpty();
        var tabs = PageDocument.NewControl(ControlKind.Tabs, "DetailsTabs", 0, 0);
        var commands = new DesignerCommands(page);
        commands.Add(tabs);
        Assert.HasCount(3, page.Controls);
        Assert.HasCount(2, page.Controls.Where(c => c.ParentId == tabs.Id).ToList());
        commands.Undo();
        Assert.HasCount(0, page.Controls);
        commands.Redo();
        Assert.HasCount(3, page.Controls);
        ControlRegistry.Validate(page);
    }

    [TestMethod]
    public void InvalidTabOwnershipAndInputBoundsAreRejected()
    {
        var page = PageDocument.CreateEmpty();
        var tabs = PageDocument.NewControl(ControlKind.Tabs, "DetailsTabs", 0, 0);
        page.Controls.Add(tabs);
        var input = PageDocument.NewControl(ControlKind.NumberInput, "Quantity", 0, 0);
        input.ParentId = tabs.Id;
        page.Controls.Add(input);
        Assert.Throws<InvalidDataException>(() => ControlRegistry.Validate(page));
        input.ParentId = null;
        input.Step = 0;
        Assert.Throws<InvalidDataException>(() => ControlRegistry.Validate(page));
    }

    [TestMethod]
    public void DuplicateSectionKeepsChildrenBindingsAndHandlersAndUndoesAsOneAction()
    {
        var page = PageTemplates.ComponentGallery();
        var commands = new DesignerCommands(page);
        var originalCode = page.Code;
        var before = page.Controls.Count;
        var copies = new HashSet<string>();
        var lastCopy = 0;
        foreach (var section in page.Controls.Where(c => c.Name.StartsWith("GallerySection", StringComparison.Ordinal) && c.Kind == ControlKind.Section).ToList())
        {
            var copyId = commands.Duplicate(section.Id);
            var copyPlan = commands.PreviewDelete(copyId);
            Assert.HasCount(commands.PreviewDelete(section.Id).ControlIds.Count, copyPlan.ControlIds);
            copies.UnionWith(copyPlan.ControlIds);
            lastCopy = copyPlan.ControlIds.Count;
        }
        var list = page.Controls.Single(c => copies.Contains(c.Id) && c.Kind == ControlKind.DataList);
        Assert.AreEqual("Products", list.Binding.CollectionSource);
        var button = page.Controls.Single(c => copies.Contains(c.Id) && c.Kind == ControlKind.Button);
        Assert.AreEqual("ShowExampleMessage", button.OnClick);
        Assert.AreEqual(originalCode, page.Code);
        ControlRegistry.Validate(page);
        Assert.HasCount(before + copies.Count, page.Controls);
        commands.Undo();
        Assert.HasCount(before + copies.Count - lastCopy, page.Controls);
        commands.Redo();
        Assert.HasCount(before + copies.Count, page.Controls);
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
