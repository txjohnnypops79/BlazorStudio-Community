using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class NativeLayoutTests
{
    [TestMethod]
    public async Task PositionAndSizePreserveOtherCssAndUndoTogether()
    {
        const string source = """<div style="background:url('data:image/svg+xml;a:b');--note:'a;b';/* keep */ left:8px;top:10px;position:absolute"><button @onclick="Shared">Save</button></div>""" + "\n@code { void Shared() {} }";
        var document = await NativeRazorDocument.OpenAsync(source, "Page.razor");
        var id = document.Elements[0].Id;
        await NativeRazorLayout.ResizeAsync(document, id, 240, 100, 20, 30);
        StringAssert.Contains(document.Attribute(document.Find(id), "style"), "background:url('data:image/svg+xml;a:b');--note:'a;b';/* keep */");
        StringAssert.Contains(document.Text, "width:240px;");
        StringAssert.Contains(document.Text, "height:100px;");
        StringAssert.Contains(document.Text, "left:20px;");
        StringAssert.Contains(document.Text, "void Shared() {}");
        await document.UndoAsync();
        Assert.AreEqual(source, document.Text);
        await document.RedoAsync();
        StringAssert.Contains(document.Text, "width:240px;");
    }

    [TestMethod]
    public async Task TypedLayoutValuesNormalizePixelsAndRejectInvalidEdits()
    {
        var document = await NativeRazorDocument.OpenAsync("<div style=\"left:2px;left:3px!important;color:red\"></div>", "Page.razor");
        var id = document.Elements[0].Id;
        await NativeRazorLayout.SetAsync(document, id, "left", "24");
        Assert.AreEqual("24px", NativeRazorLayout.Get(document, document.Find(id), "left"));
        StringAssert.Contains(document.Text, "color:red");
        Assert.IsFalse(document.Text.Contains("important", StringComparison.Ordinal));
        var saved = document.Text;
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => NativeRazorLayout.SetAsync(document, id, "width", "-20px"));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => NativeRazorLayout.PositionAsync(document, id, double.NaN, 0));
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => NativeRazorLayout.SetAsync(document, id, "left", "1px;color:blue"));
        Assert.AreEqual(saved, document.Text);
    }

    [TestMethod]
    public async Task CodeControlledStyleCannotBeReplacedByLayoutControls()
    {
        const string source = "<div style=\"@LayoutStyle\">Hello</div>";
        var document = await NativeRazorDocument.OpenAsync(source, "Page.razor");
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => NativeRazorLayout.SetAsync(document, document.Elements[0].Id, "z-index", "4"));
        Assert.AreEqual(source, document.Text);
        StringAssert.Contains(document.RenderHtml(), "data-native-layout-locked=\"true\"");
    }

    [TestMethod]
    public async Task PresentationDistinguishesNestingTargetsFromText()
    {
        var document = await NativeRazorDocument.OpenAsync("<section><h2>Heading</h2><button>Go</button></section>", "Page.razor");
        var html = document.RenderHtml();
        StringAssert.Contains(html, "<section data-native-id=\"0\" data-native-container=\"true\"");
        Assert.AreEqual(1, html.Split("data-native-container", StringSplitOptions.None).Length - 1);
    }

    [TestMethod]
    public async Task FreeMoveKeepsTheControlInItsParentAndUndoes()
    {
        const string source = "<div class=\"d-flex\"><div><h1 class=\"title\">Login</h1><p>Text</p></div></div>";
        var document = await NativeRazorDocument.OpenAsync(source, "Page.razor");
        var id = document.Elements.Single(e => e.Tag == "h1").Id;
        var moved = await document.MoveFreelyAsync([new(id, 12, -80)], [id]);
        Assert.AreEqual("h1", document.Find(moved[0]).Tag);
        foreach (var (name, value) in new[] { ("position", "relative"), ("left", "12px"), ("top", "-80px") })
            Assert.AreEqual(value, NativeRazorLayout.Get(document, document.Find(moved[0]), name));
        StringAssert.StartsWith(document.Text, "<div class=\"d-flex\"><div><h1 ");
        await document.UndoAsync();
        Assert.AreEqual(source, document.Text);
    }

    [TestMethod]
    [DataRow("<div style=\"@LayoutStyle\">Hi</div>", "<div style=\"@LayoutStyle;translate:5px -6px;\">Hi</div>")]
    [DataRow("<div style=\"width:@(Size)px;\">Hi</div>", "<div style=\"width:@(Size)px;translate:5px -6px;\">Hi</div>")]
    [DataRow("<EditForm Model=\"@M\"><InputText @bind-Value=\"M.Name\" class=\"form-control\" /></EditForm>",
        "<EditForm Model=\"@M\"><InputText @bind-Value=\"M.Name\" class=\"form-control\" style=\"position:relative;left:5px;top:-6px;\" /></EditForm>")]
    [DataRow("<section><StockTile Count=\"@Count\" /></section>",
        "<section><div style=\"position:relative;left:5px;top:-6px;\"><StockTile Count=\"@Count\" /></div></section>")]
    public async Task ProtectedControlsMoveFreelyWithoutChangingTheirCode(string source, string expected)
    {
        var document = await NativeRazorDocument.OpenAsync(source, "Page.razor");
        string Id() => System.Text.RegularExpressions.Regex.Match(document.RenderHtml(), "data-native-(?:id=\"(\\d+)\" data-native-(?:container=\"true\" data-native-)?(?:layout-locked=\"true\" data-native-free=\"append\"|wrapper)|source=\"(\\d+)\"(?! data-native-free=\"style\">))")
            is { Success: true } match ? match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value : "";
        await document.MoveFreelyAsync([new(Id(), 5, -6, source.Contains("@LayoutStyle") || source.Contains("Size"))], []);
        Assert.AreEqual(expected, document.Text);
        // Moving again updates the same offset.
        await document.MoveFreelyAsync([new(Id(), 7, 8, source.Contains("@LayoutStyle") || source.Contains("Size"))], []);
        Assert.AreEqual(expected.Replace("5px", "7px").Replace("-6px", "8px"), document.Text);
        await document.UndoAsync();
        await document.UndoAsync();
        Assert.AreEqual(source, document.Text);
    }

    [TestMethod]
    public async Task ComponentTemplatesAndGridColumnsAreNeverWrapped()
    {
        var document = await NativeRazorDocument.OpenAsync("<StockGrid><Columns><NameColumn /></Columns></StockGrid><ul><StockItem /></ul>", "Page.razor");
        // Only the outer grid may be wrapped. Its templates and columns, and list items, keep their parent.
        Assert.AreEqual(1, document.RenderHtml().Split("data-native-source", StringSplitOptions.None).Length - 1);
    }

    [TestMethod]
    public async Task PositionedMovesRetainOppositeOffsetsAndInlineResizingUsesABox()
    {
        var document = await NativeRazorDocument.OpenAsync("<span style=\"position:absolute;left:10px;right:20px\">Item</span>", "Page.razor");
        var id = document.Elements[0].Id;
        await NativeRazorLayout.PositionAsync(document, id, 30, 40, 0, 60);
        Assert.AreEqual("0px", NativeRazorLayout.Get(document, document.Find(id), "right"));
        await NativeRazorLayout.ResizeAsync(document, id, 100, 40, null, null, true);
        Assert.AreEqual("inline-block", NativeRazorLayout.Get(document, document.Find(id), "display"));
    }
}
