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
