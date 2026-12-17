using System.Text.Json;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class GeneratedRazorImporterTests
{
    private static string Layout(PageDocument p) => JsonSerializer.Serialize(new { p.Namespace, p.Route, p.Controls });

    private static PageDocument Import(PageDocument page, string razor)
    {
        var result = GeneratedRazorImporter.Apply(page, razor);
        Assert.AreEqual(0, result.Errors.Count, string.Join("\n", result.Errors.Select(e => $"{e.Line}:{e.Column} {e.Message}")));
        return result.Page!;
    }

    private static PageDocument WithTabs()
    {
        var page = PageDocument.CreateHomePage();
        var tabs = PageDocument.NewControl(ControlKind.Tabs, "Tabs1", 0, 0);
        tabs.ParentId = page.Controls.Single(c => c.Name == "PageContent").Id;
        page.Controls.Add(tabs);
        page.AddDefaultChildren(tabs);
        var inner = PageDocument.NewControl(ControlKind.Button, "InsideTab", 0, 0);
        inner.ParentId = page.Controls.First(c => c.Kind == ControlKind.TabPage).Id;
        page.Controls.Add(inner);
        var section = PageDocument.NewControl(ControlKind.Section, "Section1", 0, 0);
        page.Controls.Add(section);
        var alert = PageDocument.NewControl(ControlKind.Alert, "Alert1", 0, 0);
        alert.ParentId = section.Id;
        page.Controls.Add(alert);
        return page;
    }

    public static IEnumerable<object[]> Pages() =>
    [
        ["home", PageDocument.CreateHomePage()],
        ["sample", PageDocument.CreateSample()],
        ["binding", PageDocument.CreateBindingSample()],
        ["tabs", WithTabs()],
    ];

    [TestMethod]
    [DynamicData(nameof(Pages))]
    public void UneditedMarkupLeavesThePageUnchanged(string name, PageDocument page)
    {
        var imported = Import(page, CodeGenerator.Razor(page));
        Assert.AreEqual(Layout(page), Layout(imported), name);
    }

    [TestMethod]
    public void TextEditsBecomeControlText()
    {
        var page = PageDocument.CreateHomePage();
        var razor = CodeGenerator.Razor(page).Replace("@WelcomeHeading.Text", "Inventory &amp; stock");
        Assert.AreEqual("Inventory & stock", Import(page, razor).Controls.Single(c => c.Name == "WelcomeHeading").Text);
    }

    [TestMethod]
    public void RouteAndNamespaceAreRead()
    {
        var page = PageDocument.CreateRoutedPage("Page2", "/page2");
        var razor = CodeGenerator.Razor(page).Replace("@page \"/page2\"", "@page \"/inventory\"").Replace("@namespace MyApp", "@namespace Contoso.Web");
        var imported = Import(page, razor);
        Assert.AreEqual("/inventory", imported.Route);
        Assert.AreEqual("Contoso.Web", imported.Namespace);
    }

    [TestMethod]
    public void MovingAnElementReordersAndReparentsIt()
    {
        var page = PageDocument.CreateHomePage();
        var razor = CodeGenerator.Razor(page);
        var cardText = Block(razor, "CardText");
        razor = razor.Replace(cardText, "");
        var heading = Block(razor, "WelcomeHeading");
        razor = razor.Replace(heading, cardText + heading);
        var imported = Import(page, razor);
        var content = imported.Controls.Single(c => c.Name == "PageContent");
        var moved = imported.Controls.Single(c => c.Name == "CardText");
        Assert.AreEqual(content.Id, moved.ParentId);
        var siblings = imported.Controls.Where(c => c.ParentId == content.Id).Select(c => c.Name).ToList();
        Assert.AreEqual("CardText", siblings[0]);
        Assert.AreEqual(page.Controls.Single(c => c.Name == "CardText").Text, moved.Text, "Moving keeps properties that the markup does not show.");
    }

    [TestMethod]
    public void DeletingAndAddingElementsChangesControls()
    {
        var page = PageDocument.CreateHomePage();
        var razor = CodeGenerator.Razor(page);
        razor = razor.Replace(Block(razor, "WelcomeText"),
            "<div class=\"fs-page-node\"><button id=\"SaveButton\" class=\"primary\" @onclick=\"Save_Click\">Save</button></div>\n<p>Plain paragraph</p>\n");
        var result = GeneratedRazorImporter.Apply(page, razor);
        Assert.IsTrue(result.Succeeded, string.Join("\n", result.Errors.Select(e => e.Message)));
        var imported = result.Page!;
        Assert.IsFalse(imported.Controls.Any(c => c.Name == "WelcomeText"));
        var save = imported.Controls.Single(c => c.Name == "SaveButton");
        Assert.AreEqual(ControlKind.Button, save.Kind);
        Assert.AreEqual("Save", save.Text);
        Assert.AreEqual("primary", save.CssClass);
        Assert.AreEqual("Save_Click", save.OnClick);
        Assert.AreEqual(imported.Controls.Single(c => c.Name == "PageContent").Id, save.ParentId);
        var paragraph = imported.Controls.Single(c => c.Kind == ControlKind.Paragraph && c.Text == "Plain paragraph");
        Assert.AreEqual("Paragraph1", paragraph.Name);
        StringAssert.Contains(result.Summary, "2 added");
        StringAssert.Contains(result.Summary, "1 removed");
    }

    [TestMethod]
    public void ChangingAnIdRenamesTheControl()
    {
        var page = PageDocument.CreateHomePage();
        var razor = CodeGenerator.Razor(page).Replace("id=\"WelcomeHeading\"", "id=\"TitleHeading\"");
        var imported = Import(page, razor);
        var renamed = imported.Controls.Single(c => c.Name == "TitleHeading");
        Assert.AreEqual(page.Controls.Single(c => c.Name == "WelcomeHeading").Id, renamed.Id);
        Assert.AreEqual("Home", renamed.Text);
    }

    [TestMethod]
    public void EventHandlersAndClassesAreRead()
    {
        var page = PageDocument.CreateSample();
        var razor = CodeGenerator.Razor(page)
            .Replace("Fire(GreetButton_Click)", "Fire(Other_Click)")
            .Replace("fs-ctl fs-button  @FlashButton.CssClass", "fs-ctl fs-button big @FlashButton.CssClass");
        var imported = Import(page, razor);
        Assert.AreEqual("Other_Click", imported.Controls.Single(c => c.Name == "GreetButton").OnClick);
        Assert.AreEqual("secondary big", imported.Controls.Single(c => c.Name == "FlashButton").CssClass);
        Assert.AreEqual("Filter_Changed", imported.Controls.Single(c => c.Name == "PriceCheck").OnChange);
        Assert.AreEqual("ProductGrid_Click", imported.Controls.Single(c => c.Name == "ProductGrid").OnClick);
    }

    [TestMethod]
    public void HiddenChildrenStayWithTheirOwner()
    {
        var page = WithTabs();
        var imported = Import(page, CodeGenerator.Razor(page));
        Assert.AreEqual(2, imported.Controls.Count(c => c.Kind == ControlKind.TabPage));
        Assert.IsTrue(imported.Controls.Any(c => c.Name == "InsideTab"));

        var razor = CodeGenerator.Razor(page);
        var withoutTabs = Import(page, razor.Replace(Block(razor, "Tabs1"), ""));
        Assert.IsFalse(withoutTabs.Controls.Any(c => c.Kind is ControlKind.Tabs or ControlKind.TabPage || c.Name == "InsideTab"));
    }

    [TestMethod]
    [DataRow("<blink id=\"Odd\">x</blink>", "cannot become a designer control")]
    [DataRow("@code { int x; }", "Code tab")]
    [DataRow("<p id=\"Broken\">unclosed", "never closed")]
    [DataRow("<p id=\"WelcomeHeading\">dup</p>", "more than once")]
    [DataRow("<button id=\"class\">x</button>", "not a valid C# name")]
    [DataRow("loose text", "inside an element")]
    public void UnsupportedEditsAreReportedWithALine(string insert, string message)
    {
        var page = PageDocument.CreateHomePage();
        var razor = CodeGenerator.Razor(page).Replace("</main>", insert + "\n</main>");
        var result = GeneratedRazorImporter.Apply(page, razor);
        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.Errors.Any(e => e.Message.Contains(message, StringComparison.Ordinal) && e.Line > 1),
            string.Join("\n", result.Errors.Select(e => $"{e.Line}: {e.Message}")));
    }

    [TestMethod]
    public void ChangingAControlsTagIsRefused()
    {
        var page = PageDocument.CreateHomePage();
        var razor = CodeGenerator.Razor(page).Replace("<h1 id=\"WelcomeHeading\"", "<p id=\"WelcomeHeading\"").Replace("@WelcomeHeading.Text</h1>", "@WelcomeHeading.Text</p>");
        var result = GeneratedRazorImporter.Apply(page, razor);
        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Errors[0].Message, "must stay a <h1>");
    }

    [TestMethod]
    public void NewControlsOnAFixedPageGoBelowTheOthers()
    {
        var page = PageDocument.CreateSample();
        var razor = CodeGenerator.Razor(page).Replace("\n</div>\n", "\n<button id=\"NewButton\">Go</button>\n</div>\n");
        var imported = Import(page, razor);
        var added = imported.Controls.Single(c => c.Name == "NewButton");
        Assert.IsTrue(added.Y >= page.Controls.Max(c => c.Y + c.Height));
        Assert.IsNull(added.ParentId);
    }

    [TestMethod]
    public void ReplaceLayoutMergesOneSessionIntoOneUndoStep()
    {
        var page = PageDocument.CreateHomePage();
        var original = Layout(page);
        var commands = new DesignerCommands(page);
        var session = new object();
        var basePage = page.Clone();
        var razor = CodeGenerator.Razor(basePage);
        commands.ReplaceLayout(Import(basePage, razor.Replace("@WelcomeHeading.Text", "A")), "Edit Razor", session);
        commands.ReplaceLayout(Import(basePage, razor.Replace("@WelcomeHeading.Text", "AB")), "Edit Razor", session);
        Assert.AreEqual("AB", page.Controls.Single(c => c.Name == "WelcomeHeading").Text);
        commands.Undo();
        Assert.AreEqual(original, Layout(page));
        Assert.IsFalse(commands.CanUndo);
        commands.Redo();
        Assert.AreEqual("AB", page.Controls.Single(c => c.Name == "WelcomeHeading").Text);
    }

    /// <summary>The responsive wrapper and element of one control, as the generator writes it.</summary>
    private static string Block(string razor, string name)
    {
        var start = razor.IndexOf($"<div class=\"fs-page-node\" style=\"@{name}.PageNodeStyle\">", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, name);
        var depth = 0;
        var i = start;
        while (i < razor.Length)
        {
            if (string.CompareOrdinal(razor, i, "<div", 0, 4) == 0) depth++;
            else if (string.CompareOrdinal(razor, i, "</div>", 0, 6) == 0 && --depth == 0) return razor[start..(i + 7)];
            i++;
        }
        Assert.Fail("Block not closed: " + name);
        return "";
    }
}
