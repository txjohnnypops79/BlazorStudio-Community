using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class NativeOutlineTests
{
    [TestMethod]
    public async Task OutlinePreservesHierarchyAndShowsProtectedContainers()
    {
        var document = await NativeRazorDocument.OpenAsync("<main id=\"page\"><section><button>Save</button></section><div>@if (true) { <p>Private</p> }</div></main><footer>End</footer>", "Page.razor");
        var rows = NativeRazorOutline.Build(document);
        var button = rows.Single(r => r.Label == "button · Save");
        Assert.AreEqual(2, button.Depth);
        Assert.AreEqual("section", rows.Single(r => r.Id == button.ParentId).Label);
        Assert.IsTrue(rows.Single(r => r.Label == "div").Protected);
        Assert.AreEqual(0, rows.Single(r => r.Label == "footer · End").Depth);
        Assert.IsTrue(rows[0].HasChildren);
    }

    [TestMethod]
    public async Task ParentsAndChildrenMatchTheEnclosingSourceSpans()
    {
        var document = await NativeRazorDocument.OpenAsync("<main><section><p>One</p><p>Two</p></section>@if (open) { <aside><span>In branch</span></aside> }<Gate><div><b>Inside boundary</b></div></Gate><img src=\"a.png\" /></main><footer><p>End</p></footer>", "Page.razor");
        // The original definition: the smallest element whose tags enclose this element.
        NativeRazorElement? Enclosing(NativeRazorElement element) => document.Elements
            .Where(e => e.StartTag.End <= element.Syntax.Start && e.EndTag is not null && e.EndTag.Start >= element.Syntax.End)
            .OrderBy(e => e.Syntax.Length).FirstOrDefault();
        Assert.IsGreaterThan(8, document.Elements.Count);
        foreach (var element in document.Elements)
        {
            Assert.AreEqual(Enclosing(element)?.Id, document.ParentElement(element.Id)?.Id, element.Tag);
            CollectionAssert.AreEqual(document.Elements.Where(e => Enclosing(e)?.Id == element.Id).Select(e => e.Id).ToArray(), document.ChildrenOf(element.Id).Select(e => e.Id).ToArray(), element.Tag);
        }
    }

    [TestMethod]
    public async Task SearchKeepsAncestorsAndCollapsedBranchesHideAllDescendants()
    {
        var document = await NativeRazorDocument.OpenAsync("<main><section><button>Save</button></section><p>Keep</p></main>", "Page.razor");
        var rows = NativeRazorOutline.Build(document);
        var section = rows.Single(r => r.Label == "section");
        var collapsed = new HashSet<string> { section.Id };
        Assert.IsFalse(NativeRazorOutline.Visible(rows, "", collapsed).Any(r => r.Label.Contains("Save")));
        CollectionAssert.AreEqual(new[] { "main", "section", "button · Save" }, NativeRazorOutline.Visible(rows, "save", collapsed).Select(r => r.Label).ToArray());
        Assert.IsEmpty(NativeRazorOutline.Visible(rows, "missing", collapsed));
    }
}
