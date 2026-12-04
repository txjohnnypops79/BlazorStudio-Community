namespace BlazorStudio.Core.Services;

public sealed record NativeElementProperty(string Name, string Label, string Editor = "text");

/// <summary>Properties that the HTML element actually uses. Composite tools expose their authored children.</summary>
public static class NativeElementProperties
{
    public static IReadOnlyList<NativeElementProperty> For(NativeRazorDocument document, NativeRazorElement element)
    {
        NativeElementProperty[] common =
        [
            new("class", "Class"), new("id", "ID"), new("title", "Title"), new("style", "Style", "multiline"),
            new("role", "Role"), new("aria-label", "Accessible label"), new("hidden", "Hidden", "checkbox")
        ];
        var fields = new List<NativeElementProperty>();
        void Add(string name, string label, string editor = "text") => fields.Add(new(name, label, editor));
        void InputFlags()
        {
            Add("disabled", "Disabled", "checkbox"); Add("required", "Required", "checkbox");
        }
        switch (element.Tag)
        {
            case "img":
                Add("src", "Source (src)"); Add("alt", "Alternative text (alt)");
                Add("width", "Width", "number"); Add("height", "Height", "number");
                Add("loading", "Loading"); break;
            case "a":
                Add("href", "Link (href)"); Add("target", "Target"); Add("rel", "Relationship"); Add("download", "Download filename"); break;
            case "input":
                var type = document.Attribute(element, "type").ToLowerInvariant();
                if (type.Length == 0) type = "text";
                Add("type", "Input type"); Add("name", "Name"); InputFlags();
                if (type is "checkbox" or "radio")
                { Add("checked", "Checked", "checkbox"); Add("value", "Value"); }
                else if (type == "file")
                { Add("accept", "Accepted file types"); Add("multiple", "Multiple files", "checkbox"); }
                else
                {
                    Add("value", "Value", type is "number" or "range" ? "number" : type is "date" or "color" ? type : "text");
                    if (type is "number" or "range" or "date" or "datetime-local" or "time" or "month" or "week")
                    {
                        var editor = type is "number" or "range" ? "number" : "text";
                        Add("min", "Minimum", editor); Add("max", "Maximum", editor); Add("step", "Step");
                    }
                    if (type is "text" or "email" or "password" or "search" or "tel" or "url")
                    {
                        Add("placeholder", "Placeholder"); Add("minlength", "Minimum length", "number");
                        Add("maxlength", "Maximum length", "number"); Add("pattern", "Pattern"); Add("autocomplete", "Autocomplete");
                    }
                    if (type is not ("range" or "color" or "button" or "submit" or "reset")) Add("readonly", "Read only", "checkbox");
                }
                break;
            case "textarea":
                Add("name", "Name"); Add("placeholder", "Placeholder"); Add("rows", "Rows", "number"); Add("cols", "Columns", "number");
                Add("maxlength", "Maximum length", "number"); Add("readonly", "Read only", "checkbox"); InputFlags(); break;
            case "select":
                Add("name", "Name"); Add("size", "Visible options", "number"); Add("multiple", "Multiple selection", "checkbox"); InputFlags(); break;
            case "option":
                Add("value", "Value"); Add("selected", "Selected", "checkbox"); Add("disabled", "Disabled", "checkbox"); break;
            case "optgroup":
                Add("label", "Group label"); Add("disabled", "Disabled", "checkbox"); break;
            case "button":
                Add("type", "Button type"); Add("name", "Name"); Add("value", "Value"); Add("disabled", "Disabled", "checkbox"); break;
            case "label": Add("for", "Associated input ID"); break;
            case "details": case "dialog": Add("open", "Open", "checkbox"); break;
            case "fieldset": Add("disabled", "Disabled", "checkbox"); Add("name", "Name"); break;
            case "ol": Add("start", "Start number", "number"); Add("reversed", "Reversed", "checkbox"); break;
            case "li": Add("value", "List number", "number"); break;
            case "th": Add("scope", "Header scope"); goto case "td";
            case "td": Add("colspan", "Column span", "number"); Add("rowspan", "Row span", "number"); break;
            case "progress": Add("value", "Value", "number"); Add("max", "Maximum", "number"); break;
            case "meter":
                foreach (var name in new[] { "value", "min", "max", "low", "high", "optimum" }) Add(name, name, "number");
                break;
        }
        fields.AddRange(common);
        return fields;
    }

    public static bool IsReadOnly(NativeRazorElement element, string name)
    {
        var matches = element.Attributes.Where(a => a.Name == name).ToArray();
        return matches.Length > 1 || matches.Any(a => a.Descendants().Any(n => n.Kind.StartsWith("CSharp", StringComparison.Ordinal)))
            || element.Attributes.Any(a => a.Name == "@attributes")
            || name is "value" or "checked" or "selected" && element.Attributes.Any(a => a.Name?.StartsWith("@bind", StringComparison.Ordinal) == true);
    }
}
