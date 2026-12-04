using BlazorStudio.Core.Runtime;

namespace BlazorStudio.Core.Services;

// The original 48 built-ins are shared without adding a compiler dependency.
public sealed record ToolboxGroup(string Name, IReadOnlyList<ControlKind> Components);

public static class ToolboxCatalog
{
    public static IReadOnlyList<ToolboxGroup> Groups { get; } =
    [
        new("Page layout", [ControlKind.Container, ControlKind.Row, ControlKind.Column, ControlKind.Section, ControlKind.Card, ControlKind.Panel, ControlKind.Header, ControlKind.Footer, ControlKind.Sidebar]),
        new("Navigation", [ControlKind.Navbar, ControlKind.NavLink, ControlKind.Breadcrumbs, ControlKind.Tabs, ControlKind.TabPage, ControlKind.Accordion, ControlKind.AccordionItem]),
        new("Content & media", [ControlKind.Heading, ControlKind.Paragraph, ControlKind.Label, ControlKind.Image, ControlKind.Carousel, ControlKind.Divider, ControlKind.Spacer]),
        new("Inputs", [ControlKind.TextBox, ControlKind.TextArea, ControlKind.NumberInput, ControlKind.DatePicker, ControlKind.EmailInput, ControlKind.PasswordInput, ControlKind.SearchBox, ControlKind.CheckBox, ControlKind.Dropdown, ControlKind.RadioGroup, ControlKind.Toggle, ControlKind.RangeInput, ControlKind.ColorPicker, ControlKind.FilePicker]),
        new("Actions & feedback", [ControlKind.Button, ControlKind.ButtonGroup, ControlKind.Alert, ControlKind.Badge, ControlKind.Progress, ControlKind.Spinner, ControlKind.Dialog]),
        new("Data", [ControlKind.Grid, ControlKind.DataList, ControlKind.StatCard, ControlKind.BarChart])
    ];

    public static string DisplayName(ControlKind kind) => kind switch
    {
        ControlKind.Grid => "Data grid", ControlKind.TextBox => "Text input", ControlKind.TextArea => "Text area",
        ControlKind.NumberInput => "Number input", ControlKind.DatePicker => "Date picker", ControlKind.EmailInput => "Email input",
        ControlKind.PasswordInput => "Password input", ControlKind.SearchBox => "Search box", ControlKind.RadioGroup => "Radio group",
        ControlKind.RangeInput => "Range slider", ControlKind.ColorPicker => "Color picker", ControlKind.FilePicker => "File picker",
        ControlKind.ButtonGroup => "Button group", ControlKind.DataList => "Data list", ControlKind.StatCard => "Statistic card",
        ControlKind.BarChart => "Bar chart", ControlKind.TabPage => "Tab page", ControlKind.AccordionItem => "Accordion item",
        ControlKind.NavLink => "Page link", _ => kind.ToString()
    };
}

public static class ComponentCapabilities
{
    public static bool IsBoolean(ControlKind kind) => kind is ControlKind.CheckBox or ControlKind.Toggle;
    public static bool IsValueInput(ControlKind kind) => kind is ControlKind.TextBox or ControlKind.Dropdown or ControlKind.TextArea or ControlKind.NumberInput
        or ControlKind.DatePicker or ControlKind.EmailInput or ControlKind.PasswordInput or ControlKind.SearchBox or ControlKind.RadioGroup or ControlKind.RangeInput or ControlKind.ColorPicker;
    public static bool HasChange(ControlKind kind) => IsValueInput(kind) || IsBoolean(kind) || kind == ControlKind.FilePicker;
    public static bool HasClick(ControlKind kind) => kind is ControlKind.Button or ControlKind.Label or ControlKind.Panel or ControlKind.Image or ControlKind.Grid or ControlKind.ButtonGroup;
    public static bool IsValueDisplay(ControlKind kind) => kind is ControlKind.Progress or ControlKind.StatCard or ControlKind.Dialog;
    public static bool HasTextBinding(ControlKind kind) => kind is ControlKind.Label or ControlKind.Button or ControlKind.Panel or ControlKind.Heading or ControlKind.Paragraph or ControlKind.NavLink or ControlKind.Alert or ControlKind.Badge;
    public static bool HasBinding(ControlKind kind) => IsValueInput(kind) || IsBoolean(kind) || IsValueDisplay(kind) || HasTextBinding(kind) || kind is ControlKind.Grid or ControlKind.DataList;
}
