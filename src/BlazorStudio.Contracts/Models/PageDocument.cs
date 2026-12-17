using System.Text.Json;
using BlazorStudio.Core.Runtime;

namespace BlazorStudio.Core.Services;

/// <summary>Legacy IDE document data. Code/Js are inert strings; the embedded API uses a separate code-free definition.</summary>
public class PageDocument
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Name { get; set; } = "Page1";
    public string DocumentId { get; set; } = Guid.NewGuid().ToString("N");
    public string Namespace { get; set; } = "MyApp";
    public string Title { get; set; } = "Page1";
    // Omitted in older saved documents: preserve their original pixel layout.
    public PageLayout Layout { get; set; } = PageLayout.LegacyAbsolute;
    public string Route { get; set; } = "/";
    public int Width { get; set; } = 800;
    public int Height { get; set; } = 520;
    public string Style { get; set; } = "";
    public List<FsControl> Controls { get; set; } = new();
    public string Code { get; set; } = "";
    public string Css { get; set; } = "";
    public string Js { get; set; } = "";

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static PageDocument FromJson(string json)
    {
        var project = JsonSerializer.Deserialize<PageDocument>(json, Json) ?? throw new InvalidDataException("Empty project file.");
        ControlRegistry.Validate(project);
        return project;
    }
    public PageDocument Clone() => FromJson(ToJson());

    /// <summary>Starting width on the 12-column page grid. Buttons and inputs begin narrower than a full row.</summary>
    public static int DefaultColumnSpan(ControlKind kind) => kind switch
    {
        ControlKind.Button or ControlKind.Dialog => 3,
        ControlKind.ButtonGroup or ControlKind.CheckBox or ControlKind.Toggle or ControlKind.ColorPicker => 4,
        ControlKind.TextBox or ControlKind.TextArea or ControlKind.NumberInput or ControlKind.DatePicker
            or ControlKind.EmailInput or ControlKind.PasswordInput or ControlKind.SearchBox
            or ControlKind.Dropdown or ControlKind.RadioGroup or ControlKind.RangeInput
            or ControlKind.FilePicker => 6,
        _ => 12
    };

    public static FsControl NewControl(ControlKind kind, string name, int x, int y)
    {
        var c = new FsControl { Kind = kind, Name = name, X = x, Y = y, ColumnSpan = DefaultColumnSpan(kind) };
        switch (kind)
        {
            case ControlKind.Button: c.Width = 112; c.Height = 36; c.Text = "Button"; break;
            case ControlKind.Label: c.Width = 160; c.Height = 24; c.Text = "Label"; break;
            case ControlKind.TextBox: c.Width = 200; c.Height = 36; break;
            case ControlKind.CheckBox: c.Width = 152; c.Height = 24; c.Text = "CheckBox"; break;
            case ControlKind.Dropdown:
                c.Width = 184; c.Height = 36;
                c.Items = new() { "Option 1", "Option 2", "Option 3" };
                c.Value = "Option 1";
                break;
            case ControlKind.Grid: c.Width = 424; c.Height = 200; break;
            case ControlKind.Panel: c.Width = 264; c.Height = 160; c.Text = "Panel"; break;
            case ControlKind.Image: c.Width = 160; c.Height = 120; break;
            case ControlKind.Container: case ControlKind.Row: case ControlKind.Column: case ControlKind.Card: case ControlKind.Navbar:
                c.Width = 600; c.Height = 120; c.Text = "";
                if (c.IsLayoutBox) c.Direction = kind == ControlKind.Row ? LayoutDirection.Row : LayoutDirection.Column;
                break;
            case ControlKind.Heading: c.Text = "Page heading"; c.Height = 48; break;
            case ControlKind.Paragraph: c.Text = "Add your page content here."; c.Height = 40; break;
            case ControlKind.NavLink: c.Text = "Navigation link"; c.Height = 36; c.ColumnSpan = 2; break;
            case ControlKind.Section: case ControlKind.Header: case ControlKind.Footer: case ControlKind.Sidebar:
                c.Text = ""; c.MinHeight = 80; break;
            case ControlKind.Tabs: c.Text = ""; break;
            case ControlKind.TabPage: c.Text = "Tab"; break;
            case ControlKind.Accordion: c.Text = ""; break;
            case ControlKind.AccordionItem: c.Text = "Section"; break;
            case ControlKind.Carousel:
                c.MinHeight = 260;
                c.Slides = [new() { Title = "Welcome", Description = "Add an image and description for this slide." }, new() { Title = "Your next slide", Description = "Use Properties to edit the carousel." }];
                break;
            case ControlKind.TextArea: c.Placeholder = "Enter your message"; c.MinHeight = 100; break;
            case ControlKind.NumberInput: c.Value = "0"; break;
            case ControlKind.DatePicker: c.Value = "2026-01-01"; break;
            case ControlKind.EmailInput: c.Placeholder = "name@example.com"; break;
            case ControlKind.PasswordInput: c.Placeholder = "Password"; break;
            case ControlKind.SearchBox: c.Placeholder = "Search…"; break;
            case ControlKind.RadioGroup: c.Items = ["Option 1", "Option 2", "Option 3"]; c.Value = "Option 1"; break;
            case ControlKind.Toggle: c.Text = "Enable option"; break;
            case ControlKind.RangeInput: c.Value = "50"; break;
            case ControlKind.ColorPicker: c.Value = "#2563eb"; break;
            case ControlKind.FilePicker: c.Text = "Select files"; break;
            case ControlKind.Alert: c.Text = "A helpful message for your users."; break;
            case ControlKind.Badge: c.Text = "Active"; c.ColumnSpan = 3; break;
            case ControlKind.Progress: c.Value = "60"; break;
            case ControlKind.Spinner: c.Text = "Loading…"; break;
            case ControlKind.Spacer: c.MinHeight = 32; break;
            case ControlKind.ButtonGroup: c.Items = ["First", "Second", "Third"]; break;
            case ControlKind.Breadcrumbs: c.Items = ["Home|/", "Inventory|/inventory"]; break;
            case ControlKind.DataList: c.Items = ["First item", "Second item", "Third item"]; break;
            case ControlKind.StatCard: c.Text = "Total items"; c.Value = "1,248"; c.ColumnSpan = 4; break;
            case ControlKind.BarChart: c.Items = ["Tools|72", "Hardware|48", "Safety|35"]; break;
            case ControlKind.Dialog: c.Text = "Open dialog"; c.Value = "Your dialog content goes here."; break;
        }
        return c;
    }

    public void AddDefaultChildren(FsControl component)
    {
        if (component.Kind is not (ControlKind.Tabs or ControlKind.Accordion)) return;
        var childKind = component.Kind == ControlKind.Tabs ? ControlKind.TabPage : ControlKind.AccordionItem;
        for (var i = 1; i <= 2; i++)
        {
            var suffix = 1;
            string name;
            do { name = childKind + (suffix++).ToString(); } while (Controls.Any(c => c.Name == name));
            var child = NewControl(childKind, name, 0, 0);
            child.ParentId = component.Id;
            child.Text = (childKind == ControlKind.TabPage ? "Tab " : "Section ") + i;
            Controls.Add(child);
        }
    }

    public static PageDocument CreateEmpty() => new()
    {
        Layout = PageLayout.Responsive,
        Title = "Home",
        Code = """
            public partial class Page1 : PageBase
            {
                // Runs once before the page is shown.
                public override void OnLoad()
                {
                }
            }
            """,
        Css = "/* Give a control a CSS class in Properties, then style it here. */\n",
        Js = DefaultJsHeader
    };

    public static PageDocument CreateHomePage()
    {
        var page = CreateEmpty();
        page.Name = "Home";
        page.Code = page.Code.Replace("class Page1", "class Home", StringComparison.Ordinal);
        // The shell has two regions: a steady left sidebar and a separately scrolling content area.
        var shell = Add(ControlKind.Row, "PageShell", null, 12);
        shell.CssClass = "page-shell";
        var sidebar = Add(ControlKind.Sidebar, "MainNavigation", shell.Id, 3);
        sidebar.CssClass = "page-sidebar";
        var brand = Add(ControlKind.Label, "Brand", sidebar.Id, 12, "My Application");
        brand.CssClass = "page-brand";
        Add(ControlKind.Label, "NavigationCaption", sidebar.Id, 12, "Workspace").CssClass = "page-nav-caption";
        Add(ControlKind.NavLink, "HomeLink", sidebar.Id, 12, "Home").Href = "/";
        Add(ControlKind.NavLink, "InventoryLink", sidebar.Id, 12, "Inventory").Href = "/inventory";
        Add(ControlKind.NavLink, "ReportsLink", sidebar.Id, 12, "Reports").Href = "/reports";
        page.Controls.Single(c => c.Name == "HomeLink").CssClass = "page-nav-active";
        var content = Add(ControlKind.Container, "PageContent", shell.Id, 9);
        content.CssClass = "page-content";
        Add(ControlKind.Heading, "WelcomeHeading", content.Id, 12, "Home");
        Add(ControlKind.Paragraph, "WelcomeText", content.Id, 12, "Welcome to your application. Design your page by adding components from the toolbox.");
        var card = Add(ControlKind.Card, "GettingStarted", content.Id, 12);
        Add(ControlKind.Heading, "CardHeading", card.Id, 12, "Getting started");
        Add(ControlKind.Paragraph, "CardText", card.Id, 12, "Select any element to edit its content, layout, events, or data bindings.");
        page.Style = "height:100%;grid-template-rows:minmax(0,1fr);align-content:stretch;overflow:hidden;";
        page.Css = """
            /* Keep navigation on the left. Only the content panel scrolls. */
            .page-shell { grid-template-columns: 200px minmax(0, 1fr); gap: 0; padding: 0; height: 100%; min-height: 0; align-content: stretch; overflow: hidden; }
            .page-shell > .fs-page-node { grid-column: auto !important; height: 100%; min-height: 0; overflow: hidden; }
            .page-sidebar { height: 100%; }
            .page-sidebar .fs-sidebar-layout { height: 100%; padding: 24px 14px; overflow: auto; border-right: 1px solid #e0e5eb; background: #fff; }
            .page-sidebar .fs-sidebar-nav { gap: 6px; }
            .page-brand { font-size: 16px; font-weight: 650; margin-bottom: 20px; color: #1e293b; }
            .page-nav-caption { font-size: 10px; font-weight: 600; text-transform: uppercase; letter-spacing: .09em; color: #94a3b8; margin-bottom: 4px; }
            .page-sidebar .fs-navlink { padding: 10px 12px; border-left: 3px solid transparent; border-radius: 4px; }
            .page-sidebar .page-nav-active { border-left-color: #f59e0b; color: #2563eb; background: #eff6ff; font-weight: 600; }
            .page-content { max-width: none; margin: 0; padding: 24px; height: 100%; min-height: 0; overflow: auto; align-content: start; }
            @container (max-width: 600px) {
                .page-shell { grid-template-columns: 132px minmax(0, 1fr); }
                .page-sidebar .fs-sidebar-layout { padding: 18px 8px; }
                .page-sidebar .fs-navlink { padding: 9px 7px; font-size: 12px; }
                .page-brand { font-size: 13px; }
                .page-content { padding: 16px; }
                .page-content .fs-heading { font-size: 22px; }
            }
            """;
        return page;

        FsControl Add(ControlKind kind, string name, string? parent, int span, string text = "")
        {
            var control = NewControl(kind, name, 0, 0);
            control.ParentId = parent;
            control.ColumnSpan = span;
            control.Direction = LayoutDirection.Grid; // The starter shell styles its own grid in CSS.
            control.Text = text;
            page.Controls.Add(control);
            return control;
        }
    }

    public static PageDocument CreateRoutedPage(string name, string route)
    {
        var page = CreateHomePage();
        page.Name = name;
        page.Title = name;
        page.Route = route;
        foreach (var link in page.Controls.Where(c => c.Kind == ControlKind.NavLink))
            link.CssClass = link.Href == route ? "page-nav-active" : "";
        page.Code = page.Code.Replace("class Home", "class " + name, StringComparison.Ordinal);
        page.Controls.Single(c => c.Name == "WelcomeHeading").Text = name;
        page.Controls.Single(c => c.Name == "WelcomeText").Text = $"Design the {name} page here.";
        return page;
    }

    /// <summary>A small login page. Check asks an in-memory directory; there is no password.</summary>
    public static PageDocument CreateLoginPage()
    {
        var page = CreateEmpty();
        page.Name = "Login";
        page.Title = "Login";
        page.Route = "/login";
        page.Code = """
            public partial class Login : PageBase
            {
                public async Task CheckUser()
                {
                    try
                    {
                        Result.Text = await SampleUserDirectory.CheckAsync(UserName.Value);
                    }
                    catch (Exception)
                    {
                        Result.Text = "Could not check the user.";
                    }
                }
            }
            """;
        var heading = Add(ControlKind.Heading, "LoginHeading", null, 12, "Login");
        heading.Text = "Login";
        var user = Add(ControlKind.TextBox, "UserName", null, 4);
        user.Placeholder = "Username";
        var button = Add(ControlKind.Button, "CheckButton", null, 3, "Check");
        button.OnClick = "CheckUser";
        var result = Add(ControlKind.Paragraph, "Result", null, 12, "");
        result.Text = "";
        result.MinHeight = 28;
        Add(ControlKind.Paragraph, "SampleNames", null, 12, "Sample names: ada, jordan.");
        return page;

        FsControl Add(ControlKind kind, string name, string? parent, int span, string text = "")
        {
            var control = NewControl(kind, name, 0, 0);
            control.ParentId = parent;
            control.ColumnSpan = span;
            if (text.Length > 0) control.Text = text;
            page.Controls.Add(control);
            return control;
        }
    }

    private const string DefaultJsHeader = """
        // Functions declared here can be called from C#:
        //     await JS.InvokeVoidAsync("myFunction", "arg");
        // Call a C# method on the page from here (zero args or one string arg):
        //     await callPage("MethodName", "text");

        """;

    public static PageDocument CreateSample()
    {
        var p = new PageDocument { Title = "Product catalog" };

        FsControl Make(ControlKind k, string name, int x, int y, int w, int h, Action<FsControl>? cfg = null)
        {
            var c = NewControl(k, name, x, y);
            c.Width = w; c.Height = h;
            cfg?.Invoke(c);
            p.Controls.Add(c);
            return c;
        }

        Make(ControlKind.Label, "TitleLabel", 24, 16, 400, 32, c => { c.Text = "Product catalog"; c.CssClass = "title"; });
        Make(ControlKind.TextBox, "NameBox", 24, 64, 216, 36, c => c.Placeholder = "Your name");
        Make(ControlKind.Button, "GreetButton", 248, 64, 104, 36, c => { c.Text = "Greet"; c.OnClick = "GreetButton_Click"; });
        Make(ControlKind.Button, "FlashButton", 360, 64, 136, 36, c => { c.Text = "Flash (JS)"; c.CssClass = "secondary"; c.OnClick = "FlashButton_Click"; });
        Make(ControlKind.CheckBox, "PriceCheck", 24, 116, 200, 24, c => { c.Text = "Only items over $20"; c.OnChange = "Filter_Changed"; });
        Make(ControlKind.Dropdown, "CategoryList", 592, 108, 184, 36, c =>
        {
            c.Items = new() { "All", "Tools", "Hardware", "Safety" };
            c.Value = "All";
            c.OnChange = "Filter_Changed";
        });
        Make(ControlKind.Grid, "ProductGrid", 24, 152, 752, 296, c =>
        {
            c.Columns = new() { "Id", "Name", "Category", "Price" };
            c.OnClick = "ProductGrid_Click";
        });
        Make(ControlKind.Label, "StatusLabel", 24, 464, 752, 32, c => { c.Text = "Ready"; c.CssClass = "status"; });

        p.Code = """
            public partial class Page1 : PageBase
            {
                record Product(int Id, string Name, string Category, decimal Price);

                readonly List<Product> products = new()
                {
                    new(1, "Cordless drill", "Tools", 89.00m),
                    new(2, "Claw hammer", "Tools", 14.50m),
                    new(3, "Deck screws (100)", "Hardware", 9.25m),
                    new(4, "Door hinge", "Hardware", 6.75m),
                    new(5, "Safety glasses", "Safety", 12.00m),
                    new(6, "Respirator", "Safety", 34.90m),
                };

                // Runs once before the page is shown.
                public override void OnLoad() => ApplyFilter();

                void ApplyFilter()
                {
                    var rows = products.AsEnumerable();
                    if (PriceCheck.Checked) rows = rows.Where(p => p.Price > 20);
                    if (CategoryList.Value != "All") rows = rows.Where(p => p.Category == CategoryList.Value);

                    ProductGrid.DataSource = rows.ToList();
                    StatusLabel.Text = $"{rows.Count()} of {products.Count} products";
                }

                void Filter_Changed() => ApplyFilter();

                void GreetButton_Click()
                {
                    var name = string.IsNullOrWhiteSpace(NameBox.Value) ? "there" : NameBox.Value;
                    StatusLabel.Text = $"Hello, {name}!";
                }

                // C# -> JavaScript (see the Script tab)
                async Task FlashButton_Click()
                {
                    await JS.InvokeVoidAsync("flash", "StatusLabel");
                }

                void ProductGrid_Click()
                {
                    if (ProductGrid.SelectedItem is Product p)
                        StatusLabel.Text = $"Selected {p.Name} — {p.Price:C}";
                }

                // JavaScript -> C#:  callPage("SetStatus", "some text")
                void SetStatus(string text) => StatusLabel.Text = text;
            }
            """;

        p.Css = """
            /* Give a control a CSS class in Properties, then style it here. */
            .title {
                font-size: 22px;
                font-weight: 600;
            }

            .fs-button.secondary {
                background: #ffffff;
                color: #1f2328;
                border-color: #d0d7de;
            }

            .status {
                padding: 0 12px;
                border-radius: 6px;
                background: #f1f5f9;
                color: #475569;
            }
            """;

        p.Js = DefaultJsHeader + """
            function flash(id) {
                const el = document.getElementById(id);
                if (!el) return;
                el.animate(
                    [{ background: '#fde68a' }, { background: '#f1f5f9' }],
                    { duration: 800, easing: 'ease-out' });
                callPage('SetStatus', 'Flashed from JavaScript at ' + new Date().toLocaleTimeString());
            }
            """;
        return p;
    }

    public static PageDocument CreateBindingSample()
    {
        var project = CreateEmpty();
        project.Title = "Data binding";
        project.Code = """
            public partial class Page1 : PageBase
            {
                public string CustomerName { get; set; } = "Ada Lovelace";
                public bool IncludeArchived { get; set; }
                public string Category { get; set; } = "Tools";
                public string Summary => $"Customer: {CustomerName} | Category: {Category}";
                public List<string> Categories { get; } = new() { "Tools", "Hardware", "Safety" };
                public record Product(int Id, string Name, decimal Price);
                public List<Product> Products { get; } = new()
                {
                    new(1, "Cordless drill", 89.00m),
                    new(2, "Claw hammer", 14.50m),
                    new(3, "Safety glasses", 12.00m)
                };
            }
            """;
        Add(ControlKind.Label, "SummaryLabel", 24, 24, 720, 28, "Summary");
        Add(ControlKind.TextBox, "CustomerInput", 24, 72, 300, 36, "CustomerName", BindingMode.TwoWay);
        Add(ControlKind.CheckBox, "ArchivedInput", 24, 128, 200, 26, "IncludeArchived", BindingMode.TwoWay).Text = "Include archived";
        var dropdown = Add(ControlKind.Dropdown, "CategoryInput", 352, 72, 220, 36, "Category", BindingMode.TwoWay);
        dropdown.Binding.CollectionSource = "Categories";
        var grid = Add(ControlKind.Grid, "ProductsGrid", 24, 180, 752, 280, "");
        grid.Binding.CollectionSource = "Products";
        grid.Columns = ["Id", "Name", "Price"];
        return project;

        FsControl Add(ControlKind kind, string name, int x, int y, int width, int height, string source, BindingMode mode = BindingMode.OneWay)
        {
            var control = NewControl(kind, name, x, y);
            control.Width = width;
            control.Height = height;
            control.Binding = new() { Source = source, Mode = mode };
            project.Controls.Add(control);
            return control;
        }
    }
}
