using BlazorStudio.Core.Runtime;

namespace BlazorStudio.Core.Services;

// The structured designer owns a control model. An existing project needs real
// markup that it can compile even when it has no reference to Studio.
internal static class NativeToolbox
{
    internal static string? RegistrationHint(ControlKind kind) => kind switch
    {
        ControlKind.Tabs or ControlKind.TabPage => "Register your project's tabs component to use its tab switching.",
        ControlKind.Carousel => "Register your project's carousel component to use its slide controls.",
        ControlKind.BarChart => "Register your project's chart component to use its data series.",
        _ => null
    };

    internal static string Markup(ControlKind kind) => kind switch
    {
        ControlKind.Container => "<div class=\"container\"><p>Content</p></div>",
        ControlKind.Row => "<div class=\"row\"><div class=\"col\">Column</div></div>",
        ControlKind.Column => "<div class=\"col\">Column</div>",
        ControlKind.Section => "<section><h2>Section</h2></section>",
        ControlKind.Card => "<article class=\"card\"><div class=\"card-body\"><h3>Card title</h3><p>Card content</p></div></article>",
        ControlKind.Panel => "<section class=\"border rounded p-3\"><p>Panel content</p></section>",
        ControlKind.Header => "<header><h2>Page header</h2></header>",
        ControlKind.Footer => "<footer><p>Footer</p></footer>",
        ControlKind.Sidebar => "<aside><p>Sidebar</p></aside>",
        ControlKind.Navbar => "<nav class=\"navbar\" aria-label=\"Navigation\"><a class=\"nav-link\" href=\"/\">Home</a></nav>",
        ControlKind.NavLink => "<a class=\"nav-link\" href=\"/\">Page link</a>",
        ControlKind.Breadcrumbs => "<nav aria-label=\"Breadcrumb\"><ol class=\"breadcrumb\"><li class=\"breadcrumb-item\"><a href=\"/\">Home</a></li><li class=\"breadcrumb-item\">Current page</li></ol></nav>",
        ControlKind.Accordion => "<section><details><summary>Section title</summary><p>Content</p></details></section>",
        ControlKind.AccordionItem => "<details><summary>Section title</summary><p>Content</p></details>",
        ControlKind.Heading => "<h2>Heading</h2>",
        ControlKind.Paragraph => "<p>Paragraph</p>",
        ControlKind.Label => "<label>Label</label>",
        ControlKind.Image => "<img alt=\"Image\" />",
        ControlKind.Divider => "<hr />",
        ControlKind.Spacer => "<div style=\"height: 1rem\"></div>",
        ControlKind.TextBox => Input("text", "Text"),
        ControlKind.TextArea => "<textarea class=\"form-control\" aria-label=\"Text area\" rows=\"3\"></textarea>",
        ControlKind.NumberInput => Input("number", "Number"),
        ControlKind.DatePicker => Input("date", "Date"),
        ControlKind.EmailInput => Input("email", "Email"),
        ControlKind.PasswordInput => Input("password", "Password"),
        ControlKind.SearchBox => Input("search", "Search"),
        ControlKind.CheckBox => "<label><input type=\"checkbox\" /> Check me</label>",
        ControlKind.Dropdown => "<select class=\"form-select\" aria-label=\"Selection\"><option value=\"\">Choose an option</option></select>",
        ControlKind.RadioGroup => RadioGroup(),
        ControlKind.Toggle => "<label class=\"form-check form-switch\"><input class=\"form-check-input\" type=\"checkbox\" role=\"switch\" /> Enabled</label>",
        ControlKind.RangeInput => "<input class=\"form-range\" type=\"range\" min=\"0\" max=\"100\" aria-label=\"Range\" />",
        ControlKind.ColorPicker => Input("color", "Color"),
        ControlKind.FilePicker => Input("file", "File"),
        ControlKind.Button => "<button type=\"button\" class=\"btn btn-primary\">Button</button>",
        ControlKind.ButtonGroup => "<div class=\"btn-group\" role=\"group\" aria-label=\"Actions\"><button type=\"button\" class=\"btn btn-secondary\">First</button><button type=\"button\" class=\"btn btn-secondary\">Second</button></div>",
        ControlKind.Alert => "<div class=\"alert alert-info\" role=\"status\">Message</div>",
        ControlKind.Badge => "<span class=\"badge text-bg-secondary\">Status</span>",
        ControlKind.Progress => "<progress value=\"50\" max=\"100\" aria-label=\"Progress\"></progress>",
        ControlKind.Spinner => "<span class=\"spinner-border\" role=\"status\" aria-label=\"Loading\"><span class=\"visually-hidden\">Loading…</span></span>",
        ControlKind.Dialog => "<dialog open><h2>Dialog</h2><p>Dialog content</p></dialog>",
        ControlKind.Grid => "<table class=\"table\"><thead><tr><th>Column</th></tr></thead><tbody><tr><td></td></tr></tbody></table>",
        ControlKind.DataList => "<ul class=\"list-group\"><li class=\"list-group-item\">List item</li></ul>",
        ControlKind.StatCard => "<article class=\"card\"><div class=\"card-body\"><h3>Statistic</h3><p>0</p></div></article>",
        _ => throw new WorkspaceOperationException(RegistrationHint(kind) ?? "Unknown toolbox control.")
    };

    static string Input(string type, string label) => $"<input class=\"form-control\" type=\"{type}\" aria-label=\"{label}\" />";

    static string RadioGroup()
    {
        // Browsers link radio buttons by name. Two groups on one page must be independent.
        var name = $"choice_{Guid.NewGuid():N}";
        return $"<fieldset><legend>Choice</legend><label><input type=\"radio\" name=\"{name}\" value=\"1\" /> First</label> <label><input type=\"radio\" name=\"{name}\" value=\"2\" /> Second</label></fieldset>";
    }
}
