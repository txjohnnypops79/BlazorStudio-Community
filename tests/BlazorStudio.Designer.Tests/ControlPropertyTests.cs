using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;
using BlazorStudio.Designer;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BlazorStudio.Designer.Tests;

[TestClass]
public sealed class ControlPropertyTests
{
    [TestMethod]
    public async Task EveryToolRendersAppropriateSharedContentFields()
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        foreach (var kind in ToolboxCatalog.Groups.SelectMany(g => g.Components))
        {
            var control = new FsControl { Kind = kind };
            var html = await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<ControlContentFields>(ParameterView.FromDictionary(
                    new Dictionary<string, object?> { ["Control"] = control }))).ToHtmlString());
            if (kind == ControlKind.Image)
            {
                StringAssert.Contains(html, "Source (src)");
                StringAssert.Contains(html, "Alternative text (alt)");
                Assert.IsFalse(html.Contains("Placeholder", StringComparison.Ordinal));
            }
            if (kind is ControlKind.CheckBox or ControlKind.Toggle) StringAssert.Contains(html, "Checked");
            if (kind is ControlKind.NumberInput or ControlKind.RangeInput)
                foreach (var label in new[] { "Minimum", "Maximum", "Step" }) StringAssert.Contains(html, label);
            if (kind is ControlKind.Dropdown or ControlKind.RadioGroup or ControlKind.ButtonGroup or ControlKind.Breadcrumbs or ControlKind.DataList or ControlKind.BarChart)
                StringAssert.Contains(html, "Items");
            else Assert.IsFalse(html.Contains(">Items<", StringComparison.Ordinal), kind.ToString());
            if (kind is ControlKind.Grid or ControlKind.DataList) StringAssert.Contains(html, "Data columns");
            if (kind == ControlKind.Carousel) StringAssert.Contains(html, "Add slide");
            if (kind == ControlKind.NavLink) StringAssert.Contains(html, "Link (href)");
            if (kind is ControlKind.Spacer or ControlKind.Divider) Assert.IsFalse(html.Contains("<input", StringComparison.Ordinal));
        }
    }
}
