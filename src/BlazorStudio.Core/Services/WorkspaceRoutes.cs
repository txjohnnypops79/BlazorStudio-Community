using System.Text.RegularExpressions;

namespace BlazorStudio.Core.Services;

public sealed record WorkspacePageRoute(string Template, string File);

public static partial class WorkspaceRoutes
{
    public static IReadOnlyList<string> Read(string razorSource) => RouteRegex().Matches(razorSource)
        .Select(m => Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseExpression(m.Groups[1].Value))
        .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax>()
        .Select(e => e.Token.ValueText).Where(v => v.StartsWith('/')).Distinct().ToList();

    public static string PreviewAddress(string baseUrl, string path)
    {
        var local = DotNetWorkspaceExecution.LocalPreviewUrl(baseUrl) ?? throw new WorkspaceOperationException("Start a local application before previewing a page.");
        if (!path.StartsWith('/') || path.StartsWith("//") || path.Contains('\\') || path.Any(char.IsControl))
            throw new WorkspaceOperationException("Enter a local page path starting with /.");
        if (path.Contains('{') || path.Contains('}')) throw new WorkspaceOperationException("Replace route parameters with real values before opening this page.");
        var address = new Uri(new Uri(local), path);
        return DotNetWorkspaceExecution.LocalPreviewUrl(address.AbsoluteUri) ?? throw new WorkspaceOperationException("Preview must remain local.");
    }

    [GeneratedRegex("^[ \\t]*@page[ \\t]+(\"(?:\\\\.|[^\"\\\\])*\")", RegexOptions.Multiline)]
    private static partial Regex RouteRegex();
}
