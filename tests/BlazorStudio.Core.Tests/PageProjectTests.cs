using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class PageProjectTests
{
    [TestMethod]
    public void InventoryNavigationOpensRazorPageWithoutGeneratingHandler()
    {
        var website = PageProject.CreateStarter();
        var home = website.ActivePage;
        var before = home.Code;
        var inventory = website.OpenRoute("/inventory");
        Assert.AreEqual("Inventory", inventory.Name);
        Assert.AreEqual(before, home.Code);
        Assert.DoesNotContain("InventoryClick", inventory.Code);
        Assert.DoesNotContain("InventoryLink_Click", home.Code);
        StringAssert.Contains(CodeGenerator.Razor(inventory), "@page \"/inventory\"");
        Assert.AreSame(inventory, website.OpenRoute("/inventory?sort=name"));
        Assert.HasCount(4, website.Pages);
        var login = website.Pages.Single(p => p.Name == "Login");
        Assert.AreEqual("/login", login.Route);
        Assert.AreEqual(4, login.Controls.Single(c => c.Name == "UserName").ColumnSpan);
        Assert.AreEqual(3, login.Controls.Single(c => c.Name == "CheckButton").ColumnSpan);
        foreach (var page in website.Pages)
        {
            var result = PageCompiler.Compile(page);
            Assert.IsNotNull(result.PageType, string.Join("\n", result.Errors.Select(e => e.Message)));
        }
    }

    [TestMethod]
    public void WebsitePreservesAllPageEditsAndExportsSeparateDocuments()
    {
        var website = PageProject.CreateStarter();
        website.ActivePage.Code += "\n// Developer home logic\n";
        var inventory = website.OpenRoute("/inventory");
        inventory.Code += "\n// Developer inventory logic\n";
        var reopened = PageProject.FromJson(website.ToJson());
        Assert.AreEqual(inventory.Code, reopened.ActivePage.Code);
        StringAssert.Contains(reopened.OpenRoute("/").Code, "Developer home logic");
        var files = reopened.ExportFiles();
        Assert.IsTrue(files.ContainsKey("Inventory.razor"));
        Assert.IsTrue(files.ContainsKey("Reports.razor"));
        Assert.IsTrue(files.ContainsKey("Home.razor.cs"));
        StringAssert.Contains(files["Inventory.razor.cs"], "Developer inventory logic");
    }

    [TestMethod]
    public void MissingLocalPageIsCreatedOnceAndExternalLinkIsRefused()
    {
        var website = PageProject.CreateStarter();
        var page = website.OpenRoute("/purchase-orders");
        Assert.AreEqual("PurchaseOrders", page.Name);
        Assert.AreSame(page, website.OpenRoute("/purchase-orders"));
        Assert.Throws<InvalidOperationException>(() => website.OpenRoute("https://example.com"));
    }

    [TestMethod]
    public void OldSavedCodeUsesCompatibilityAliasWithoutSourceRewrite()
    {
        const string code = "public partial class Form1 : FormBase { public override void OnLoad() { } }";
        var legacy = new PageDocument { Name = "Form1", Code = code, Layout = PageLayout.LegacyAbsolute };
        var reopened = PageProject.FromJson(legacy.ToJson());
        Assert.AreEqual(code, reopened.ActivePage.Code);
        Assert.IsNotNull(PageCompiler.Compile(reopened.ActivePage).PageType);
    }
}
