using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class ToolboxTests
{
    [TestMethod]
    public void CatalogContainsEveryComponentExactlyOnce()
    {
        var catalog = ToolboxCatalog.Groups.SelectMany(g => g.Components).ToArray();
        CollectionAssert.AreEquivalent(Enum.GetValues<ControlKind>(), catalog);
        Assert.AreEqual(catalog.Length, catalog.Distinct().Count());
    }
}
