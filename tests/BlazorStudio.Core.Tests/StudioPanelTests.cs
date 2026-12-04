using BlazorStudio.Core;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class StudioPanelTests
{
    [TestMethod]
    public void AHostWithoutModulesResolvesAnEmptyPanelCatalog()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        Assert.IsEmpty(provider.GetServices<StudioPanel>());
    }

    [TestMethod]
    public void RegistrationPreservesOrderAndRejectsDuplicateIdsAndUnsupportedVersions()
    {
        var services = new ServiceCollection();
        StudioPanel.Add<SamplePanel>(services, "first", "First panel");
        StudioPanel.Add<SamplePanel>(services, "second", "Second panel");

        Assert.ThrowsExactly<InvalidOperationException>(() => StudioPanel.Add<SamplePanel>(services, "first", "Duplicate panel"));
        Assert.ThrowsExactly<NotSupportedException>(() => StudioPanel.Add<SamplePanel>(services, "later", "Future panel", contractVersion: 2));

        using var provider = services.BuildServiceProvider();
        CollectionAssert.AreEqual(new[] { "first", "second" }, provider.GetServices<StudioPanel>().Select(panel => panel.Id).ToArray());
    }

    private sealed class SamplePanel : ComponentBase;
}
