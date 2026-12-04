using System.Reflection;
using System.Runtime.Loader;
using BlazorStudio.Core.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace BlazorStudio.Core.Services;

public record CompileError(int Line, int Column, string Id, string Message, bool InUserCode);

public class CompileResult : IDisposable
{
    private Type? pageType;
    public Type? PageType { get => pageType; init => pageType = value; }
    public List<CompileError> Errors { get; init; } = new();
    internal AssemblyLoadContext? LoadContext { get; init; }
    private bool disposed;
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pageType = null;
        LoadContext?.Unload();
    }
}

/// <summary>Compiles user C# and generated designer code for the trusted desktop preview. This runs application code with the host's permissions; it is not a sandbox.</summary>
public static class PageCompiler
{
    public const string GlobalUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        global using System.Threading.Tasks;
        global using Microsoft.AspNetCore.Components;
        global using Microsoft.JSInterop;
        global using BlazorStudio.Core.Runtime;
        """;

    private static List<MetadataReference>? _references;
    private static int _counter;

    internal static List<MetadataReference> References()
    {
        if (_references is not null) return _references;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            foreach (var p in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                paths.Add(p);
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            if (!asm.IsDynamic && !string.IsNullOrEmpty(asm.Location))
                paths.Add(asm.Location);
        paths.Add(typeof(PageBase).Assembly.Location);
        paths.Add(typeof(FsControl).Assembly.Location);
        paths.Add(typeof(ControlView).Assembly.Location);

        var refs = new List<MetadataReference>();
        foreach (var p in paths)
        {
            try { if (File.Exists(p)) refs.Add(MetadataReference.CreateFromFile(p)); }
            catch { /* skip unreadable */ }
        }
        return _references = refs;
    }

    public static CompileResult Compile(PageDocument project)
    {
        var bindingErrors = BindingCatalog.Validate(project);
        bindingErrors.AddRange(HandlerCatalog.Validate(project));
        if (bindingErrors.Count > 0) return new CompileResult { Errors = bindingErrors };
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var userTree = CSharpSyntaxTree.ParseText(project.Code, parse, path: project.Name + ".cs");
        var trees = new[]
        {
            CSharpSyntaxTree.ParseText(GlobalUsings + "\n" + LegacyPageSupport.Usings(project.Code, true), parse, path: "GlobalUsings.cs"),
            CSharpSyntaxTree.ParseText(CodeGenerator.Designer(project, forExport: false), parse, path: project.Name + ".Designer.cs"),
            userTree
        };

        var compilation = CSharpCompilation.Create(
            $"BlazorStudio.Run{Interlocked.Increment(ref _counter)}",
            trees,
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Debug,
                nullableContextOptions: NullableContextOptions.Disable));

        using var ms = new MemoryStream();
        var emit = compilation.Emit(ms);

        var errors = emit.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d =>
            {
                var span = d.Location.GetLineSpan();
                var inUser = d.Location.SourceTree == userTree;
                var msg = inUser ? d.GetMessage() : $"{d.GetMessage()}  [{Path.GetFileName(span.Path)}]";
                return new CompileError(span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1, d.Id, msg, inUser);
            })
            .ToList();

        if (!emit.Success) return new CompileResult { Errors = errors };

        // A stopped preview can be collected once Blazor releases its component.
        // Loading into the default context would keep every Run for the app's lifetime.
        var context = new AssemblyLoadContext("BlazorStudioPreview", isCollectible: true);
        ms.Position = 0;
        Assembly assembly;
        try { assembly = context.LoadFromStream(ms); }
        catch { context.Unload(); throw; }
        var type = assembly.GetType(project.Name);
        if (type is null || !typeof(PageBase).IsAssignableFrom(type))
        {
            context.Unload();
            errors.Add(new CompileError(1, 1, "FS0001",
                $"The code must declare 'public partial class {project.Name} : PageBase' (no namespace).", true));
            return new CompileResult { Errors = errors };
        }
        return new CompileResult { PageType = type, Errors = errors, LoadContext = context };
    }
}
