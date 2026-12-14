using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

/// <summary>Editor-only stylesheet selections. They never change the project's source files.</summary>
public sealed class NativeDesignStyles
{
    public List<string> AdditionalFiles { get; } = [];
    public List<string> LoadedFiles { get; } = [];
}

// Resolve assets against the opened solution, never against the Studio host's web root.
// Remote images are requested by the browser. The IDE server does not fetch arbitrary URLs.
internal sealed class NativeDesignAssets(WorkspaceSolution solution, IWorkspaceService workspace,
    WorkspaceProject project, Action<string> notice, CancellationToken token)
{
    readonly Dictionary<string, string?> assets = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> loadedStyles = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> importingStyles = new(StringComparer.OrdinalIgnoreCase);
    int totalBytes;
    const int Budget = 16 * 1024 * 1024;
    static readonly Regex CssResource = new(
        """(?<skip>/\*[\s\S]*?\*/|"(?:\\[\s\S]|[^"\\])*"|'(?:\\[\s\S]|[^'\\])*')|(?<import>@import\s+(?:url\(\s*)?)(?<quote>["'])(?<path>[^"'\r\n]+)\k<quote>\s*\)?(?<media>[^;{}]*);|(?<import>@import\s+url\(\s*)(?<path>[^)\s]+)\s*\)(?<media>[^;{}]*);|url\(\s*(?:(?<quote>["'])(?<path>[^"'\r\n]+)\k<quote>|(?<path>[^)\s]+))\s*\)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static WorkspaceProject? ProjectFor(WorkspaceSolution solution, string path) =>
        solution.Projects.Where(p => path.StartsWith(Path.GetDirectoryName(p.Path)! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Path.Length).FirstOrDefault();

    internal static string? MediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif",
        ".webp" => "image/webp", ".avif" => "image/avif", ".ico" => "image/x-icon", ".svg" => "image/svg+xml",
        ".woff" => "font/woff", ".woff2" => "font/woff2", ".ttf" => "font/ttf", ".otf" => "font/otf", _ => null
    };

    internal static string? ExternalImage(string value)
    {
        if (value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return value;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            && uri.UserInfo.Length == 0 ? value : null;
    }

    internal static string? LiteralAssetPath(string value)
    {
        if (!value.StartsWith('@')) return value;
        // Read the literal path used by .NET's asset helper without invoking it.
        if (SyntaxFactory.ParseExpression(value[1..]) is ElementAccessExpressionSyntax
            { ContainsDiagnostics: false, Expression: IdentifierNameSyntax { Identifier.ValueText: "Assets" }, ArgumentList.Arguments.Count: 1 } expression
            && expression.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax literal
            && literal.IsKind(SyntaxKind.StringLiteralExpression)) return literal.Token.ValueText;
        return null;
    }

    internal string? Resolve(string url, string? relativeFile = null)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith("//") || url.Contains('\\') || url.Contains(':')) return null;
        var clean = Uri.UnescapeDataString(url.Split('?', '#')[0]);
        // Check after decoding as well: an encoded drive separator or NUL must
        // not turn a broken image URL into a failed designer load.
        if (clean.StartsWith("//") || clean.IndexOfAny(['\\', ':', '\0']) >= 0) return null;
        if (clean.StartsWith("~/")) clean = clean[2..];
        var relative = clean.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        var candidates = new List<string>();
        if (!clean.StartsWith('/') && relativeFile is not null)
            candidates.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(relativeFile)!, relative)));
        var projects = new[] { project }.Concat(solution.Projects.Where(p => p != project)).ToArray();
        foreach (var owner in projects)
            candidates.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(owner.Path)!, "wwwroot", relative)));
        // Project RCL assets use the conventional package path. Package-only assets
        // require the application's build output and are reported as unavailable here.
        if (relative.StartsWith("_content" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            var parts = relative.Split(Path.DirectorySeparatorChar, 3);
            if (parts.Length == 3)
                foreach (var owner in projects.Where(p => p.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase)))
                    candidates.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(owner.Path)!, "wwwroot", parts[2])));
        }
        var known = solution.Projects.SelectMany(p => NativeRazorFiles.Flatten(p.Children))
            .Where(n => !n.IsDirectory).Select(n => n.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return candidates.FirstOrDefault(path => known.Contains(path));
    }

    async Task<string?> AssetAsync(string value, string? relativeFile = null)
    {
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return value;
        var path = Resolve(value, relativeFile);
        if (path is null) { notice("Design asset unavailable: " + value); return null; }
        var fragmentIndex = value.IndexOf('#');
        var fragment = fragmentIndex >= 0 ? value[fragmentIndex..] : "";
        if (assets.TryGetValue(path, out var cached)) return cached is null ? null : cached + fragment;
        assets[path] = null;
        if (MediaType(path) is not { } mime || totalBytes >= Budget)
        { notice("Design asset unsupported or preview budget exceeded: " + value); return null; }
        try
        {
            var bytes = await workspace.ReadDesignAssetAsync(solution, path, token);
            totalBytes += bytes.Length;
            if (totalBytes > Budget) { notice("Design asset preview limit is 16 MB."); return null; }
            var data = "data:" + mime + ";base64," + Convert.ToBase64String(bytes);
            assets[path] = data;
            return data + fragment;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WorkspaceOperationException)
        { notice("Design asset unavailable: " + value + ". " + ex.Message); return null; }
    }

    internal async Task<Func<string, string?>> ImagesAsync(NativeRazorDocument document)
    {
        var images = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var element in document.Elements.Where(e => e.Tag == "img"))
        {
            var value = document.Attribute(element, "src");
            if (value.Length == 0 || images.ContainsKey(value) || LiteralAssetPath(value) is not { } path) continue;
            images[value] = ExternalImage(path) ?? await AssetAsync(path);
        }
        return value => images.GetValueOrDefault(value);
    }

    internal async Task<string> StylesAsync(NativeRazorDocument document, NativeDesignStyles styles, string? layoutPath = null)
    {
        styles.LoadedFiles.Clear();
        var ownFiles = NativeRazorFiles.Flatten(project.Children).Where(n => !n.IsDirectory).ToArray();
        var ordered = new List<string>();
        // Use conventional defaults first. Host link order then determines the cascade.
        foreach (var name in new[] { "bootstrap.min.css", "site.css", "app.css" })
            ordered.AddRange(ownFiles.Where(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(f => f.Path));
        var hosts = solution.Projects.Where(p => p == project || p.ProjectReferences.Any(reference =>
                !reference.Contains("$(", StringComparison.Ordinal) &&
                Path.GetFullPath(Path.Combine(Path.GetDirectoryName(p.Path)!, reference)).Equals(project.Path, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(p => NativeRazorFiles.Flatten(p.Children))
            .Where(f => !f.IsDirectory && f.Name is "App.razor" or "_Host.cshtml" or "_Layout.cshtml" or "index.html");
        foreach (var host in hosts)
        {
            try
            {
                var source = await workspace.OpenDocumentAsync(solution, host.Path, token);
                var parsed = await RazorSourceParser.ParseAsync(source.Text, host.Path, token);
                foreach (var link in parsed.Root?.Descendants().Where(n => n.Kind == "MarkupStartTagSyntax" && n.Name == "link") ?? [])
                {
                    var attributes = link.Children.Where(n => n.Kind == "MarkupAttributeBlockSyntax").ToArray();
                    string Value(string name)
                    {
                        var attribute = attributes.FirstOrDefault(n => n.Name == name);
                        return attribute is null ? "" : WebUtility.HtmlDecode(source.Text.Substring(attribute.ValueStart, attribute.ValueLength));
                    }
                    if (!Value("rel").Equals("stylesheet", StringComparison.OrdinalIgnoreCase)) continue;
                    var href = Value("href");
                    href = LiteralAssetPath(href) ?? href;
                    var path = Resolve(href, host.Path);
                    if (path is not null && Path.GetExtension(path).Equals(".css", StringComparison.OrdinalIgnoreCase))
                    { ordered.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase)); ordered.Add(path); }
                    else notice("Linked stylesheet unavailable in Design: " + href + ". Select a local CSS file under Styles.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WorkspaceOperationException)
            { notice("Stylesheet discovery unavailable for " + host.Name + ". " + ex.Message); }
        }
        if (layoutPath is not null)
            ordered.AddRange(ownFiles.Where(f => f.Path.Equals(layoutPath + ".css", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path));
        ordered.AddRange(ownFiles.Where(f => f.Path.Equals(document.Path + ".css", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path));
        foreach (var path in styles.AdditionalFiles)
        {
            ordered.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
            ordered.Add(path);
        }
        var css = new StringBuilder();
        foreach (var path in ordered.Distinct(StringComparer.OrdinalIgnoreCase))
            css.AppendLine(await ReadCssAsync(path, styles, 0));
        return css.ToString();
    }

    async Task<string> ReadCssAsync(string path, NativeDesignStyles styles, int depth)
    {
        if (depth > 8 || (loadedStyles.Count >= 40 && !loadedStyles.Contains(path)) || totalBytes >= Budget)
        { notice("Design stylesheet limit reached (40 files, 8 import levels, 16 MB)."); return ""; }
        // Repeated imports can deliberately override earlier rules. Only stop
        // cycles in the current import chain, not later uses of the same file.
        if (!importingStyles.Add(path)) return "";
        loadedStyles.Add(path);
        try
        {
            if (!Path.GetExtension(path).Equals(".css", StringComparison.OrdinalIgnoreCase))
                throw new WorkspaceOperationException("Choose a .css file.");
            var source = await workspace.OpenDocumentAsync(solution, path, token);
            totalBytes += Encoding.UTF8.GetByteCount(source.Text);
            if (totalBytes > Budget) { notice("Design stylesheet preview limit is 16 MB."); return ""; }
            var text = source.Text;
            // Rewrite only CSS resource tokens. Razor changes always use compiler spans.
            var result = new StringBuilder();
            var end = 0;
            foreach (Match match in CssResource.Matches(text))
            {
                if (match.Groups["skip"].Success) continue;
                result.Append(text, end, match.Index - end);
                var url = match.Groups["path"].Value;
                if (match.Groups["import"].Success)
                {
                    var imported = Resolve(url, path);
                    if (imported is null) notice("CSS import unavailable: " + url);
                    else
                    {
                        var importedCss = await ReadCssAsync(imported, styles, depth + 1);
                        var media = match.Groups["media"].Value.Trim();
                        result.Append(media.Length == 0 ? importedCss : "@media " + media + "{" + importedCss + "}");
                    }
                }
                else
                {
                    var asset = url.StartsWith('#') ? url : ExternalImage(url) ?? await AssetAsync(url, path);
                    result.Append("url(\"").Append((asset ?? "").Replace("\"", "%22", StringComparison.Ordinal)).Append("\")");
                }
                end = match.Index + match.Length;
            }
            result.Append(text, end, text.Length - end);
            if (!styles.LoadedFiles.Contains(path, StringComparer.OrdinalIgnoreCase)) styles.LoadedFiles.Add(path);
            // ::deep is Blazor's source CSS notation. The static frame has no compiled scope attributes.
            return result.ToString().Replace("::deep", "", StringComparison.Ordinal).Replace("<", "\\3c ", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WorkspaceOperationException or RegexMatchTimeoutException)
        { notice("Style unavailable: " + path + ". " + ex.Message); return ""; }
        finally { importingStyles.Remove(path); }
    }
}
