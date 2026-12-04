using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class NativeSelectionTests
{
    [TestMethod]
    public async Task DeleteSelectionPreservesSharedCodeAndIsOneUndo()
    {
        const string source = "<section><button @onclick=\"Shared\">One</button><span>Two</span></section><button @onclick=\"Shared\">Keep</button>\n@code { void Shared() {} }";
        var doc = await NativeRazorDocument.OpenAsync(source, "Page.razor");
        await doc.DeleteManyAsync(doc.Elements.Where(e => e.Tag is "span" or "section").Select(e => e.Id));
        Assert.AreEqual("<button @onclick=\"Shared\">Keep</button>\n@code { void Shared() {} }", doc.Text);
        await doc.UndoAsync();
        Assert.AreEqual(source, doc.Text);
        await doc.RedoAsync();
        StringAssert.Contains(doc.Text, "void Shared() {}");
    }

    [TestMethod]
    public async Task ProtectedMemberRejectsTheWholeDeletion()
    {
        const string source = "<p>Safe</p><div>@if (allowed) { <span>Protected</span> }</div>";
        var doc = await NativeRazorDocument.OpenAsync(source, "Page.razor");
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => doc.DeleteManyAsync(doc.Elements.Where(e => e.Tag is "p" or "div").Select(e => e.Id)));
        Assert.AreEqual(source, doc.Text);
    }

    [TestMethod]
    public async Task GroupMoveUsesSourceOrderAndOneUndo()
    {
        const string source = "<section><p>One</p><p>Two</p><div></div></section>";
        var doc = await NativeRazorDocument.OpenAsync(source, "Page.razor");
        await doc.MoveManyAsync(doc.Elements.Where(e => e.Tag == "p").Reverse().Select(e => e.Id), doc.Elements.Single(e => e.Tag == "div").Id, null);
        Assert.IsLessThan(doc.Text.IndexOf("<p>One", StringComparison.Ordinal), doc.Text.IndexOf("<div>", StringComparison.Ordinal));
        Assert.IsLessThan(doc.Text.IndexOf("<p>Two", StringComparison.Ordinal), doc.Text.IndexOf("<p>One", StringComparison.Ordinal));
        await doc.UndoAsync();
        Assert.AreEqual(source, doc.Text);
    }

    [TestMethod]
    public async Task GroupLayoutRemapsSelectionAndUndoesTogether()
    {
        const string source = "<section><button>One</button><button>Two</button></section>";
        var doc = await NativeRazorDocument.OpenAsync(source, "Page.razor");
        var ids = doc.Elements.Where(e => e.Tag == "button").Select(e => e.Id).ToArray();
        var selected = await NativeRazorLayout.PlaceManyAsync(doc, [new(ids[0], 16, 24), new(ids[1], 80, 24)]);
        Assert.AreEqual("16px", NativeRazorLayout.Get(doc, doc.Find(selected[0]), "left"));
        Assert.AreEqual("80px", NativeRazorLayout.Get(doc, doc.Find(selected[1]), "left"));
        await doc.UndoAsync();
        Assert.AreEqual(source, doc.Text);
    }

    [TestMethod]
    public async Task InvalidOrCodeControlledLayoutCannotPartiallyChangeGroup()
    {
        const string source = "<section><button>One</button><button style=\"@Layout\">Two</button></section>";
        var doc = await NativeRazorDocument.OpenAsync(source, "Page.razor");
        var ids = doc.Elements.Where(e => e.Tag == "button").Select(e => e.Id).ToArray();
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => NativeRazorLayout.PlaceManyAsync(doc, [new(ids[0], 16, 24), new(ids[1], 80, 24)]));
        Assert.AreEqual(source, doc.Text);
        await Assert.ThrowsAsync<WorkspaceOperationException>(() => NativeRazorLayout.PlaceManyAsync(doc, [new(ids[0], double.NaN, 24)]));
        Assert.AreEqual(source, doc.Text);
    }
}
