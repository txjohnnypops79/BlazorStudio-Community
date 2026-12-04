using BlazorStudio.Core.Runtime;

namespace BlazorStudio.Core.Services;

public static class PageTemplates
{
    public static PageDocument ComponentGallery()
    {
        var page = PageDocument.CreateRoutedPage("ComponentGallery", "/components");
        page.Title = "Component gallery";
        var content = page.Controls.Single(c => c.Name == "PageContent");
        page.Controls.RemoveAll(c => c.ParentId == content.Id);
        // The old getting-started card had children of its own. Remove that entire template branch.
        page.Controls.RemoveAll(c => c.Name is "CardHeading" or "CardText");
        var heading = Add(ControlKind.Heading, "GalleryHeading", content.Id);
        heading.Text = "Component gallery";
        var introduction = Add(ControlKind.Paragraph, "GalleryIntroduction", content.Id);
        introduction.Text = "Explore the toolbox by section. Select a component to see its properties, then Run to try it.";
        var tabs = Add(ControlKind.Tabs, "GallerySections", content.Id);
        tabs.CssClass = "component-gallery";
        var index = 0;
        foreach (var group in ToolboxCatalog.Groups)
        {
            var tab = Add(ControlKind.TabPage, "GallerySection" + ++index, tabs.Id);
            tab.Text = group.Name;
            foreach (var kind in group.Components.Where(k => k is not (ControlKind.TabPage or ControlKind.AccordionItem)))
            {
                var caption = Add(ControlKind.Paragraph, kind + "Caption", tab.Id);
                caption.Text = ToolboxCatalog.DisplayName(kind);
                caption.CssClass = "gallery-caption";
                var component = Add(kind, kind + "Example", tab.Id);
                if (kind == ControlKind.Button) component.OnClick = "ShowExampleMessage";
                if (kind is ControlKind.Grid or ControlKind.DataList) component.Binding.CollectionSource = "Products";
                if (kind == ControlKind.Grid) component.Columns = ["Sku", "Name", "Quantity"];
                if (kind == ControlKind.StatCard) component.Binding.Source = "ItemCount";
                if (kind == ControlKind.NavLink) { component.Text = "Open Inventory.razor"; component.Href = "/inventory"; }
                if (kind == ControlKind.Image) { component.MinHeight = 100; component.Text = "Choose an image URL in Properties"; }
                page.AddDefaultChildren(component);
                foreach (var child in page.Controls.Where(c => c.ParentId == component.Id).ToList())
                    Add(ControlKind.Paragraph, child.Name + "Content", child.Id).Text = "This content belongs to " + child.Text + ".";
                if (component.IsContainer && kind is not (ControlKind.Tabs or ControlKind.Accordion))
                    Add(ControlKind.Paragraph, kind + "Content", component.Id).Text = "Drop components inside this " + ToolboxCatalog.DisplayName(kind).ToLowerInvariant() + ".";
            }
        }
        page.Code = """
            public partial class ComponentGallery : PageBase
            {
                // Both data components share this list. Removing a component leaves this data intact.
                public List<ProductRow> Products { get; } = new()
                {
                    new("TL-100", "Cordless drill", 24),
                    new("HW-205", "Steel fasteners", 180),
                    new("SF-310", "Safety gloves", 56)
                };
                public record ProductRow(string Sku, string Name, int Quantity);
                public string ItemCount => Products.Count.ToString();

                public void ShowExampleMessage()
                {
                    // Run the page and click Button to see this message in the Feedback section.
                    AlertExample.Text = "Your C# click handler ran successfully.";
                }
            }
            """;
        page.Css += "\n.gallery-caption { font-size: 11px; text-transform: uppercase; letter-spacing: .04em; color: #64748b; margin: 12px 0 0; }\n" +
            ".component-gallery > .fs-tabs > .fs-tab-panel { max-height: 470px; overflow: auto; align-content: start; }\n";
        ControlRegistry.Validate(page);
        return page;

        FsControl Add(ControlKind kind, string name, string? parent)
        {
            var control = PageDocument.NewControl(kind, name, 0, 0);
            control.ParentId = parent;
            page.Controls.Add(control);
            return control;
        }
    }
}
