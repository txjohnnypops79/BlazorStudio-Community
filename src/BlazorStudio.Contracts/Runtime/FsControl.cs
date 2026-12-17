// Shared contract; namespaces and enum values remain stable across the assembly extraction.
using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;

namespace BlazorStudio.Core.Runtime;

[JsonConverter(typeof(JsonStringEnumConverter<ControlKind>))]
public enum ControlKind
{
    Button, Label, TextBox, CheckBox, Dropdown, Grid, Panel, Image, Container, Row, Column, Card, Navbar, Heading, Paragraph, NavLink,
    Section, Header, Footer, Sidebar, Tabs, TabPage, Accordion, AccordionItem, Carousel,
    TextArea, NumberInput, DatePicker, EmailInput, PasswordInput, SearchBox, RadioGroup, Toggle, RangeInput, ColorPicker, FilePicker,
    Alert, Badge, Progress, Spinner, Divider, Spacer, ButtonGroup, Breadcrumbs, DataList, StatCard, BarChart, Dialog
}

public sealed class CarouselSlide
{
    public string Title { get; set; } = "Slide";
    public string Description { get; set; } = "";
    public string ImageUrl { get; set; } = "";
}

public enum PageLayout { LegacyAbsolute, Responsive }

/// <summary>How a layout box arranges its children. Grid is the 12-column layout that pages saved before this setting use.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LayoutDirection>))]
public enum LayoutDirection { Grid, Row, Column }

/// <summary>
/// One control on a page. The same class is the design-time model (saved in the project file)
/// and the run-time state your code-behind reads and writes (Button1.Text, Grid1.DataSource, ...).
/// </summary>
public class FsControl
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Structural parent in responsive pages; ownership only for legacy layouts.</summary>
    public string? ParentId { get; set; }
    public ControlKind Kind { get; set; }
    public string Name { get; set; } = "";

    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 120;
    public int Height { get; set; } = 32;

    public string Text { get; set; } = "";
    public string Value { get; set; } = "";
    public string Placeholder { get; set; } = "";
    public bool Checked { get; set; }
    public bool Visible { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public string CssClass { get; set; } = "";
    public string Style { get; set; } = "";
    public string Src { get; set; } = "";
    public string Href { get; set; } = "/";
    public int ColumnSpan { get; set; } = 12;
    public int MinHeight { get; set; }
    /// <summary>Container, Row and Column are the same box. This setting decides which way its children run.</summary>
    public LayoutDirection Direction { get; set; }
    /// <summary>Space between children in pixels. It applies when Direction is Row or Column.</summary>
    public int Gap { get; set; } = 16;
    public decimal Minimum { get; set; }
    public decimal Maximum { get; set; } = 100;
    public decimal Step { get; set; } = 1;
    public List<CarouselSlide> Slides { get; set; } = [];
    public ControlBinding Binding { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BlazorStudio.Designer.DesignerCustomInstance? CustomComponent { get; set; }

    [JsonIgnore] public bool IsContainer => Kind is ControlKind.Panel or ControlKind.Container or ControlKind.Row or ControlKind.Column or ControlKind.Card or ControlKind.Navbar
        or ControlKind.Section or ControlKind.Header or ControlKind.Footer or ControlKind.Sidebar or ControlKind.Tabs or ControlKind.TabPage or ControlKind.Accordion or ControlKind.AccordionItem;
    [JsonIgnore] public bool IsLayoutBox => Kind is ControlKind.Container or ControlKind.Row or ControlKind.Column;
    [JsonIgnore] public bool HasDirection => IsLayoutBox && Direction != LayoutDirection.Grid;
    [JsonIgnore] public string LayoutClass => !HasDirection ? "" : Direction == LayoutDirection.Row ? "fs-flow fs-flow-row" : "fs-flow fs-flow-column";
    [JsonIgnore] public string PageNodeStyle => $"grid-column:span {Math.Clamp(ColumnSpan, 1, 12)};min-width:0;{(Visible ? "" : "display:none;")}";
    [JsonIgnore] public string ResponsiveStyle => $"width:100%;min-width:0;{(MinHeight > 0 ? $"min-height:{Math.Clamp(MinHeight, 0, 4000)}px;" : "")}{(HasDirection ? $"gap:{Math.Clamp(Gap, 0, 200)}px;" : "")}{Style}";
    // Check a site path before Uri.TryCreate. On Linux a leading slash is an absolute file path,
    // so TryCreate would treat "/inventory" as a file URI and the link would be dropped.
    [JsonIgnore] public string SafeHref =>
        Href.StartsWith('/') && !Href.StartsWith("//") || Href.StartsWith('#') || Href.StartsWith('?') ? Href
        : Uri.TryCreate(Href, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? Href : "/";
    [JsonIgnore] public bool IsLocalPageLink => SafeHref.StartsWith('/') && !SafeHref.StartsWith("//");

    /// <summary>Dropdown options.</summary>
    public List<string> Items { get; set; } = new();
    /// <summary>Grid columns (property names). Empty = infer from the first row of DataSource.</summary>
    public List<string> Columns { get; set; } = new();

    /// <summary>Name of the code-behind method to run on click (grid: on row click).</summary>
    public string OnClick { get; set; } = "";
    /// <summary>Name of the code-behind method to run when the value changes.</summary>
    public string OnChange { get; set; } = "";

    [JsonIgnore] public IEnumerable? DataSource { get; set; }
    [JsonIgnore] public object? SelectedItem { get; set; }
    [JsonIgnore] public int SelectedIndex { get; set; } = -1;

    [JsonIgnore]
    public string BoxStyle =>
        $"position:absolute;left:{X}px;top:{Y}px;width:{Width}px;height:{Height}px;{(Visible ? "" : "display:none;")}{Style}";

    public IReadOnlyList<string> GetColumns()
    {
        if (Columns.Count > 0) return Columns;
        var first = DataSource?.Cast<object?>().FirstOrDefault(r => r is not null);
        return first switch
        {
            null => Array.Empty<string>(),
            string => new[] { "Value" },
            IDictionary<string, object?> d => d.Keys.ToList(),
            _ => first.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                      .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
                      .Select(p => p.Name).ToList()
        };
    }

    public IEnumerable<(object Row, int Index)> GetRows()
    {
        if (DataSource is null) yield break;
        var i = 0;
        foreach (var row in DataSource)
        {
            if (row is not null) yield return (row, i);
            i++;
        }
    }

    public string GetCell(object row, string column)
    {
        if (column == "Value" && row is string) return row.ToString() ?? "";
        if (row is IDictionary<string, object?> d)
            return d.TryGetValue(column, out var v) ? v?.ToString() ?? "" : "";
        var prop = row.GetType().GetProperty(column,
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        return prop?.GetValue(row)?.ToString() ?? "";
    }

    public void Select(int index, object? row)
    {
        SelectedIndex = index;
        SelectedItem = row;
    }
}
