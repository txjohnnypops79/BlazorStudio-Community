using BlazorStudio.Core.Services;

namespace BlazorStudio.Core.Tests;

[TestClass]
public sealed class NativeDesignAssetsTests
{
    [TestMethod]
    public async Task LocalHostCssImportsImagesAndExplicitOverridesRenderWithoutChangingSource()
    {
        var root = Path.Combine(Path.GetTempPath(), "StudioAssetTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "wwwroot", "css"));
        Directory.CreateDirectory(Path.Combine(root, "wwwroot", "images"));
        try
        {
            var project = Path.Combine(root, "Demo.csproj");
            await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk.Razor\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            var page = Path.Combine(root, "Page.razor");
            const string source = """<img src="/images/icon.png" alt="Icon" width="80" /><img src="https://images.example.test/photo.png" /><img src="file:///private.png" /><img src="@Assets["images/icon.png"]" alt="Asset helper" /><img src="@GetPrivateImage()" /><img src="https://images.example.test/photo@2x.png" />""";
            await File.WriteAllTextAsync(page, source);
            await File.WriteAllTextAsync(Path.Combine(root, "App.razor"), "<link rel=\"stylesheet\" href=\"@Assets[\"css/theme.css\"]\" />");
            await File.WriteAllTextAsync(Path.Combine(root, "wwwroot", "css", "theme.css"), "@import \"colors.css\"; .photo{background:url('../images/icon.png')} .heading{color:red}");
            await File.WriteAllTextAsync(Path.Combine(root, "wwwroot", "css", "colors.css"), ".heading{font-size:20px}");
            await File.WriteAllTextAsync(page + ".css", ".heading{color:green}");
            var manual = Path.Combine(root, "wwwroot", "css", "manual.css");
            await File.WriteAllTextAsync(manual, ".heading{color:blue}");
            await File.WriteAllBytesAsync(Path.Combine(root, "wwwroot", "images", "icon.png"), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aT1UAAAAASUVORK5CYII="));
            var workspace = new DotNetWorkspaceService(root, new NoDialog(), true);
            var solution = await workspace.OpenAsync(project);
            var document = await NativeRazorDocument.OpenAsync(source, page);
            var styles = new NativeDesignStyles();
            styles.AdditionalFiles.Add(manual);
            var html = await NativeRazorPresentation.BuildAsync(document, solution, workspace, styles);
            StringAssert.Contains(html, "src=\"data:image/png;base64,");
            StringAssert.Contains(html, "src=\"https://images.example.test/photo.png\"");
            StringAssert.Contains(html, "src=\"https://images.example.test/photo@2x.png\"");
            Assert.AreEqual(2, html.Split("src=\"data:image/png;base64,", StringSplitOptions.None).Length - 1, "Literal @Assets paths should resolve like ordinary images.");
            Assert.IsFalse(html.Contains("GetPrivateImage", StringComparison.Ordinal), "Arbitrary expressions must not be rendered or executed.");
            Assert.IsFalse(html.Contains("file:///private", StringComparison.Ordinal));
            StringAssert.Contains(html, "url(\"data:image/png;base64,");
            StringAssert.Contains(html, ".heading{font-size:20px}");
            StringAssert.Contains(html, "animation-iteration-count:1!important", "The canvas should hold page animations still.");
            Assert.IsLessThan(html.IndexOf(".heading{color:green}", StringComparison.Ordinal), html.IndexOf(".heading{color:red}", StringComparison.Ordinal));
            Assert.IsLessThan(html.IndexOf(".heading{color:blue}", StringComparison.Ordinal), html.IndexOf(".heading{color:green}", StringComparison.Ordinal));
            Assert.HasCount(4, styles.LoadedFiles);
            Assert.AreEqual(source, document.Text);
            Assert.AreEqual(source, await File.ReadAllTextAsync(page));
            await Assert.ThrowsAsync<WorkspaceOperationException>(() => workspace.ReadDesignAssetAsync(solution, project));
            var oversized = Path.Combine(root, "wwwroot", "images", "large.png");
            await File.WriteAllBytesAsync(oversized, new byte[4 * 1024 * 1024 + 1]);
            await Assert.ThrowsAsync<WorkspaceOperationException>(() => workspace.ReadDesignAssetAsync(solution, oversized));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task OnlyThePageLayoutScopedCssStylesTheCanvas()
    {
        var root = Path.Combine(Path.GetTempPath(), "StudioAssetTests", Guid.NewGuid().ToString("N"));
        var layouts = Path.Combine(root, "Layout");
        Directory.CreateDirectory(layouts);
        try
        {
            var project = Path.Combine(root, "Demo.csproj");
            await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk.Razor\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            await File.WriteAllTextAsync(Path.Combine(layouts, "MainLayout.razor"), "@inherits LayoutComponentBase\n<div class=\"page-container\"><main><article>@Body</article></main></div>");
            // An application shell commonly clips main/article. Another layout reusing those tags must not inherit it.
            await File.WriteAllTextAsync(Path.Combine(layouts, "MainLayout.razor.css"), "main{overflow:hidden;height:100%}");
            await File.WriteAllTextAsync(Path.Combine(layouts, "LoginLayout.razor"), "@inherits LayoutComponentBase\n<div class=\"page\"><main><article class=\"content\">@Body</article></main></div>");
            await File.WriteAllTextAsync(Path.Combine(layouts, "LoginLayout.razor.css"), ".page{background:#abcdef}");
            var page = Path.Combine(root, "Login.razor");
            const string source = "@page \"/login\"\n@layout LoginLayout\n<div class=\"min-vh-100\"><h1>Login</h1></div>";
            await File.WriteAllTextAsync(page, source);
            var workspace = new DotNetWorkspaceService(root, new NoDialog(), true);
            var solution = await workspace.OpenAsync(project);
            var document = await NativeRazorDocument.OpenAsync(source, page);
            var html = await NativeRazorPresentation.BuildAsync(document, solution, workspace);
            StringAssert.Contains(html, ".page{background:#abcdef}");
            StringAssert.Contains(html, "<article data-layout-id=");
            StringAssert.Contains(html, ">Login</h1>");
            Assert.IsFalse(html.Contains("main{overflow:hidden", StringComparison.Ordinal), "MainLayout scoped CSS must not style a page that uses LoginLayout.");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task RepeatedStylesKeepCascadeAndLiteralCssAndSvgFragmentsSurvive()
    {
        var root = Path.Combine(Path.GetTempPath(), "StudioAssetTests", Guid.NewGuid().ToString("N"));
        var web = Path.Combine(root, "wwwroot");
        Directory.CreateDirectory(web);
        try
        {
            var project = Path.Combine(root, "Demo.csproj");
            var page = Path.Combine(root, "Page.razor");
            var theme = Path.Combine(web, "app.css");
            await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk.Razor\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            const string source = "<img src=\"/icons.svg#first\" /><img src=\"/icons.svg#second\" /><img src=\"bad%00.png\" />";
            await File.WriteAllTextAsync(page, source);
            await File.WriteAllTextAsync(Path.Combine(web, "icons.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"><view id=\"first\"/><view id=\"second\"/></svg>");
            const string literalCss = "/* @import 'missing.css'; url(missing.png) */ .hint::after{content:\"url(example.png)\"}";
            await File.WriteAllTextAsync(theme, "@import 'shared.css'; .heading{color:red}" + literalCss);
            // The circular import must stop, but the next independent import must still work.
            await File.WriteAllTextAsync(Path.Combine(web, "shared.css"), "@import 'app.css'; .shared{color:orange}");
            await File.WriteAllTextAsync(page + ".css", "@import 'shared.css'; .heading{color:green}");
            var workspace = new DotNetWorkspaceService(root, new NoDialog(), true);
            var solution = await workspace.OpenAsync(project);
            var document = await NativeRazorDocument.OpenAsync(source, page);
            var styles = new NativeDesignStyles();
            styles.AdditionalFiles.Add(theme);
            var html = await NativeRazorPresentation.BuildAsync(document, solution, workspace, styles);
            StringAssert.Contains(html, literalCss);
            StringAssert.Contains(html, "#first\"");
            StringAssert.Contains(html, "#second\"");
            Assert.IsGreaterThan(html.IndexOf(".heading{color:green}", StringComparison.Ordinal), html.LastIndexOf(".heading{color:red}", StringComparison.Ordinal), "Explicit CSS must take precedence even when already auto-discovered.");
            Assert.IsGreaterThan(2, html.Split(".shared{color:orange}", StringSplitOptions.None).Length, "A later import must not be suppressed as a cycle.");
            Assert.IsFalse(document.Notices.Any(n => n.Contains("missing.css", StringComparison.Ordinal) || n.Contains("example.png", StringComparison.Ordinal)), "Comments and content strings are not asset requests.");
            Assert.HasCount(3, styles.LoadedFiles);
            Assert.AreEqual(source, await File.ReadAllTextAsync(page));
        }
        finally { Directory.Delete(root, true); }
    }

    sealed class NoDialog : IWorkspaceDialog
    {
        public bool IsAvailable => false;
        public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
