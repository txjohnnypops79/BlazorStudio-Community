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
    public void NewButtonsAndInputsStartNarrowerThanAFullRow()
    {
        var button = PageDocument.NewControl(ControlKind.Button, "SaveButton", 0, 0);
        Assert.IsTrue(button.ColumnSpan is >= 2 and <= 4, button.ColumnSpan.ToString());
        foreach (var kind in new[] { ControlKind.TextBox, ControlKind.EmailInput, ControlKind.NumberInput, ControlKind.TextArea, ControlKind.PasswordInput, ControlKind.SearchBox, ControlKind.DatePicker, ControlKind.Dropdown })
        {
            var input = PageDocument.NewControl(kind, kind + "Field", 0, 0);
            Assert.IsTrue(input.ColumnSpan is >= 4 and <= 6, kind + " " + input.ColumnSpan);
        }
        Assert.AreEqual(12, PageDocument.NewControl(ControlKind.Card, "LoginCard", 0, 0).ColumnSpan);
        Assert.AreEqual(12, PageDocument.NewControl(ControlKind.Heading, "Title", 0, 0).ColumnSpan);
    }

    [TestMethod]
    public void CatalogContainsEveryComponentExactlyOnce()
    {
        var catalog = ToolboxCatalog.Groups.SelectMany(g => g.Components).ToArray();
        CollectionAssert.AreEquivalent(Enum.GetValues<ControlKind>(), catalog);
        Assert.AreEqual(catalog.Length, catalog.Distinct().Count());
    }

    [TestMethod]
    public void GalleryIncludesEveryComponentAndSharedTypedDataWithoutBrokenParents()
    {
        var page = PageTemplates.ComponentGallery();
        foreach (var kind in Enum.GetValues<ControlKind>()) Assert.IsTrue(page.Controls.Any(c => c.Kind == kind), kind.ToString());
        ControlRegistry.Validate(page);
        using var result = PageCompiler.Compile(page);
        Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
        using var runtime = (PageBase)Activator.CreateInstance(result.PageType)!;
        runtime.RefreshBindings();
        Assert.AreSame(runtime["GridExample"].DataSource, runtime["DataListExample"].DataSource);
        Assert.HasCount(3, runtime["GridExample"].GetRows().ToList());
        Assert.AreEqual("3", runtime["StatCardExample"].Value);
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
        foreach (var expected in new[] { "fs-carousel", "role=\"tablist\"", "<details", "type=\"date\"", "type=\"file\"", "<progress", "fs-bar-chart", "fs-stat-card" })
            StringAssert.Contains(html, expected);
        Assert.AreEqual(originalCode, page.Code);
        Assert.HasCount(2, page.Controls.Single(c => c.Kind == ControlKind.Carousel).Slides);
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
    public void DuplicateCompositeKeepsChildrenBindingsAndHandlersAndUndoesAsOneAction()
    {
        var page = PageTemplates.ComponentGallery();
        var commands = new DesignerCommands(page);
        var tabs = page.Controls.Single(c => c.Name == "GallerySections");
        var originalCode = page.Code;
        var before = page.Controls.Count;
        var copyId = commands.Duplicate(tabs.Id);
        var copyPlan = commands.PreviewDelete(copyId);
        Assert.HasCount(commands.PreviewDelete(tabs.Id).ControlIds.Count, copyPlan.ControlIds);
        var copyIds = copyPlan.ControlIds.ToHashSet();
        var grid = page.Controls.Single(c => copyIds.Contains(c.Id) && c.Kind == ControlKind.Grid);
        Assert.AreEqual("Products", grid.Binding.CollectionSource);
        var button = page.Controls.Single(c => copyIds.Contains(c.Id) && c.Kind == ControlKind.Button);
        Assert.AreEqual("ShowExampleMessage", button.OnClick);
        Assert.AreEqual(originalCode, page.Code);
        commands.Undo();
        Assert.HasCount(before, page.Controls);
        commands.Redo();
        ControlRegistry.Validate(page);
        Assert.HasCount(before + copyPlan.ControlIds.Count, page.Controls);
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
