using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class PageDesignerTests
{
    [TestMethod]
    public async Task HomePageRendersActualLeftSidebarAndContent()
    {
        var page = PageDocument.CreateHomePage();
        Assert.AreEqual(PageLayout.Responsive, page.Layout);
        Assert.AreEqual("/", page.Route);
        var result = PageCompiler.Compile(page);
        Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime, NoJs>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync(result.PageType, ParameterView.Empty)).ToHtmlString());
        StringAssert.Contains(html, "<nav");
        StringAssert.Contains(html, "<aside");
        Assert.IsFalse(page.Controls.Any(c => c.Kind == ControlKind.Navbar));
        var sidebar = page.Controls.Single(c => c.Kind == ControlKind.Sidebar);
        var content = page.Controls.Single(c => c.Name == "PageContent");
        Assert.AreEqual(sidebar.ParentId, content.ParentId);
        StringAssert.Contains(page.Css, "200px minmax(0, 1fr)");
        StringAssert.Contains(html, "href=\"/inventory\"");
        StringAssert.Contains(html, "My Application");
        StringAssert.Contains(html, "Getting started");
        Assert.DoesNotContain("position:absolute", html);
        Assert.DoesNotContain("st-win", html);
        var navbarEnd = html.IndexOf("</nav>", StringComparison.Ordinal);
        Assert.IsLessThan(navbarEnd, html.IndexOf("href=\"/reports\"", StringComparison.Ordinal));
        Assert.IsGreaterThan(navbarEnd, html.IndexOf("Getting started", StringComparison.Ordinal));
    }

    [TestMethod]
    public void LegacyDocumentRetainsCoordinatesAndDoesNotAcquireRoute()
    {
        var legacy = PageDocument.FromJson("""
            { "Name": "Page1", "Controls": [{ "Id": "old-id", "Name": "Button1", "Kind": "Button", "X": 80, "Y": 120 }] }
            """);
        Assert.AreEqual(PageLayout.LegacyAbsolute, legacy.Layout);
        Assert.AreEqual(80, legacy.Controls[0].X);
        Assert.DoesNotContain("@page", CodeGenerator.Razor(legacy));
        StringAssert.Contains(CodeGenerator.Razor(legacy), ".BoxStyle");
    }

    [TestMethod]
    public void PageNestingMovementAndDeletionRoundTripWithoutCodeChanges()
    {
        var page = PageDocument.CreateHomePage();
        var commands = new DesignerCommands(page);
        var link = page.Controls.Single(c => c.Name == "ReportsLink");
        var container = page.Controls.Single(c => c.Name == "PageContent");
        var oldParent = link.ParentId;
        var code = page.Code;
        commands.Move(link.Id, container.Id, null);
        Assert.AreEqual(container.Id, link.ParentId);
        commands.Undo();
        Assert.AreEqual(oldParent, link.ParentId);
        commands.Redo();
        Assert.AreEqual(container.Id, link.ParentId);
        commands.Delete(commands.PreviewDelete(container.Id));
        Assert.DoesNotContain(link, page.Controls);
        commands.Undo();
        var reopened = PageDocument.FromJson(page.ToJson());
        Assert.AreEqual(PageLayout.Responsive, reopened.Layout);
        Assert.AreEqual(container.Id, reopened.Controls.Single(c => c.Id == link.Id).ParentId);
        Assert.AreEqual(code, reopened.Code);
        Assert.DoesNotContain("position:absolute", CodeGenerator.Razor(reopened));
    }

    [TestMethod]
    public async Task LoginCheckShowsKnownAndUnknownUsers()
    {
        var page = PageDocument.CreateLoginPage();
        Assert.AreEqual("Login", page.Controls.Single(c => c.Kind == ControlKind.Heading).Text);
        var result = PageCompiler.Compile(page);
        Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime, NoJs>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        Assert.AreEqual("User exists.", await SampleUserDirectory.CheckAsync("ada"));
        Assert.AreEqual("User exists.", await SampleUserDirectory.CheckAsync("Jordan"));
        Assert.AreEqual("User not found.", await SampleUserDirectory.CheckAsync("sam"));
        StringAssert.Contains(page.Code, "SampleUserDirectory.CheckAsync");
        StringAssert.Contains(page.Code, "Could not check the user.");
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync(result.PageType, ParameterView.Empty)).ToHtmlString());
        StringAssert.Contains(html, "grid-column:span 4");
        StringAssert.Contains(html, "grid-column:span 3");
        StringAssert.Contains(html, ">Login<");
    }

    [TestMethod]
    public async Task LayoutBoxDirectionSurvivesSaveExportAndRun()
    {
        var page = PageDocument.CreateEmpty();
        var row = PageDocument.NewControl(ControlKind.Row, "Row1", 0, 0);
        var column = PageDocument.NewControl(ControlKind.Column, "Column1", 0, 0);
        var box = PageDocument.NewControl(ControlKind.Container, "Container1", 0, 0);
        row.Gap = 24;
        box.Direction = LayoutDirection.Row;
        page.Controls.AddRange([row, column, box]);
        var reopened = PageDocument.FromJson(page.ToJson());
        Assert.AreEqual(LayoutDirection.Row, reopened.Controls[0].Direction);
        Assert.AreEqual(24, reopened.Controls[0].Gap);
        Assert.AreEqual(LayoutDirection.Column, reopened.Controls[1].Direction);
        var result = PageCompiler.Compile(reopened);
        Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
        await using var provider = new ServiceCollection().AddLogging().AddSingleton<IJSRuntime, NoJs>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync(result.PageType, ParameterView.Empty)).ToHtmlString());
        Assert.HasCount(3, html.Split("fs-flow-row"));
        Assert.HasCount(2, html.Split("fs-flow-column"));
        StringAssert.Contains(html, "gap:24px");
        Assert.DoesNotContain("st-layout", html);
        StringAssert.Contains(CodeGenerator.Razor(reopened), "@Row1.LayoutClass");
    }

    [TestMethod]
    public void BoxesSavedBeforeDirectionKeepTheColumnGrid()
    {
        var saved = PageDocument.FromJson("""
            { "Name": "Page1", "Layout": 1, "Controls": [{ "Id": "row", "Name": "Row1", "Kind": "Row" }] }
            """);
        Assert.AreEqual(LayoutDirection.Grid, saved.Controls[0].Direction);
        Assert.AreEqual("", saved.Controls[0].LayoutClass);
        Assert.DoesNotContain("gap:", saved.Controls[0].ResponsiveStyle);
        Assert.IsTrue(PageDocument.CreateHomePage().Controls.All(c => !c.HasDirection));
    }

    [TestMethod]
    public void NavigationRejectsExecutableUrls()
    {
        var link = new FsControl { Kind = ControlKind.NavLink, Href = "javascript:alert(1)" };
        Assert.AreEqual("/", link.SafeHref);
        link.Href = "/items/{id:int}";
        Assert.AreEqual(link.Href, link.SafeHref);
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
