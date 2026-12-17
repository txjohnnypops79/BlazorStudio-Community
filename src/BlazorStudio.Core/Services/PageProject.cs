using System.Text.Json;
using BlazorStudio.Core.Runtime;
using Microsoft.CodeAnalysis.CSharp;

namespace BlazorStudio.Core.Services;

/// <summary>A website owns pages. Navigation selects a document, never creates an event handler.</summary>
public sealed class PageProject
{
    public string Name { get; set; } = "Website";
    public List<PageDocument> Pages { get; set; } = [];
    public string ActivePageId { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public PageDocument ActivePage => Pages.Single(p => p.DocumentId == ActivePageId);

    public static PageProject CreateStarter()
    {
        var home = PageDocument.CreateHomePage();
        return new() { Pages = [home, PageDocument.CreateRoutedPage("Inventory", "/inventory"), PageDocument.CreateRoutedPage("Reports", "/reports"), PageDocument.CreateLoginPage()], ActivePageId = home.DocumentId };
    }

    public static PageProject FromPage(PageDocument page) => new() { Pages = [page], ActivePageId = page.DocumentId };

    public string ToJson()
    {
        Validate();
        return JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
    }

    public static PageProject FromJson(string json)
    {
        using var parsed = JsonDocument.Parse(json);
        var project = parsed.RootElement.TryGetProperty("Pages", out _)
            ? JsonSerializer.Deserialize<PageProject>(json) ?? throw new InvalidDataException("Empty website project.")
            : FromPage(PageDocument.FromJson(json));
        project.Validate();
        return project;
    }

    public void Validate()
    {
        if (Pages is null || Pages.Count == 0 || Pages.Any(p => p is null) || Pages.Select(p => p.DocumentId).Distinct().Count() != Pages.Count ||
            Pages.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Pages.Count ||
            Pages.Where(p => p.Layout == PageLayout.Responsive).Select(p => p.Route).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Pages.Count(p => p.Layout == PageLayout.Responsive))
            throw new InvalidDataException("Pages must have unique names, routes, and document IDs.");
        foreach (var page in Pages)
        {
            if (!SyntaxFacts.IsValidIdentifier(page.Name) || page.Namespace.Split('.').Any(part => !SyntaxFacts.IsValidIdentifier(part)))
                throw new InvalidDataException("Page names and namespace parts must be valid C# identifiers.");
            ControlRegistry.Validate(page);
        }
        if (!Pages.Any(p => p.DocumentId == ActivePageId)) throw new InvalidDataException("The active page is missing.");
    }

    public PageDocument OpenRoute(string href)
    {
        if (!href.StartsWith('/') || href.StartsWith("//") || href.Any(char.IsControl))
            throw new InvalidOperationException("This link does not target a local Razor page. Edit its route in Properties.");
        var route = href.Split('?', '#')[0];
        var page = Pages.FirstOrDefault(p => p.Route.Equals(route, StringComparison.OrdinalIgnoreCase));
        if (page is null)
        {
            var words = route.Split(['/', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
            var name = string.Concat(words.Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
            if (!SyntaxFacts.IsValidIdentifier(name) || Pages.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                var index = 1;
                do { name = "Page" + index++; } while (Pages.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
            }
            page = PageDocument.CreateRoutedPage(name, route);
            Pages.Add(page);
        }
        ActivePageId = page.DocumentId;
        return page;
    }

    public IReadOnlyDictionary<string, string> ExportFiles()
    {
        Validate();
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in Pages)
        {
            var errors = BindingCatalog.Validate(page).Concat(HandlerCatalog.Validate(page)).ToList();
            if (errors.Count > 0) throw new InvalidOperationException(page.Name + ": " + string.Join("\n", errors.Select(e => e.Message)));
            files.Add(page.Name + ".razor", CodeGenerator.Razor(page));
            files.Add(page.Name + ".razor.cs", CodeGenerator.CodeBehind(page));
            files.Add(page.Name + ".Designer.cs", CodeGenerator.Designer(page, true));
            files.Add(page.Name + ".css", page.Css);
            files.Add(page.Name + ".js", page.Js);
        }
        files.Add("website.blazorproject.json", ToJson());
        files.Add("README.md", "# " + Name + "\n\nRazor pages:\n" + string.Join("\n", Pages.Select(p => $"- {p.Name}.razor — {p.Route}")) +
            "\n\nReference the BlazorStudio.Core project (including its transitive Designer and Contracts dependencies) and its controls.css/runtime.js assets. Direct DLL references need all three assemblies. Put page CSS/JS files in wwwroot and load them as described in the component export instructions. Page code-behind files remain developer-owned. Navigation uses normal Razor routes.\n");
        return files;
    }
}
