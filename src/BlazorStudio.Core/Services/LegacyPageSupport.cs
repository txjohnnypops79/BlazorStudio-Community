using Microsoft.CodeAnalysis.CSharp;

namespace BlazorStudio.Core.Services;

/// <summary>Keep older saved C# readable without rewriting the developer's source on open.</summary>
internal static class LegacyPageSupport
{
    public static string Usings(string code, bool global)
    {
        // An alias only changes how the compiler understands the old name. The saved code stays exactly as written.
        var needsAlias = CSharpSyntaxTree.ParseText(code).GetRoot().DescendantTokens().Any(t => t.ValueText == "FormBase");
        return needsAlias ? (global ? "global " : "") + "using FormBase = BlazorStudio.Core.Runtime.PageBase;\n" : "";
    }
}
