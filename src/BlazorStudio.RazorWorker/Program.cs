using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Razor.Language;

const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
// Only the SDK compiler is loaded here. No target project assembly or startup code is executed.
try
{
    var input = await Console.In.ReadToEndAsync();
    if (input.Length > 16 * 1024 * 1024) throw new InvalidOperationException("Parser input is too large.");
    var request = JsonSerializer.Deserialize<RazorParseRequest>(input) ?? throw new InvalidOperationException("Missing parser request.");
    var compiler = typeof(RazorSourceDocument).Assembly;
    var directives = compiler.GetTypes().OrderByDescending(t => t.Namespace?.Contains(".Components", StringComparison.Ordinal) == true).SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        .Where(f => f.FieldType == typeof(DirectiveDescriptor)).Select(f => f.GetValue(null)).OfType<DirectiveDescriptor>()
        // @using is built into the parser; the compiler also has an internal sentinel descriptor
        // for it, which must not be registered as a normal extensible directive.
        .Where(d => d.Directive != "using").DistinctBy(d => d.Directive).ToImmutableArray();
    var options = RazorParserOptions.Create(RazorLanguageVersion.Latest, RazorFileKind.Component, builder =>
    {
        // Parse .razor components, including Blazor directives, with this SDK's language version.
        builder.Directives = directives;
    });

    // The syntax API is internal in the .NET 10 SDK. Keep the version-dependent adapter in this worker.
    var treeType = compiler.GetType("Microsoft.AspNetCore.Razor.Language.RazorSyntaxTree", true)!;
    // SDK feature bands differ: newer ones add a trailing CancellationToken parameter.
    var parse = treeType.GetMethods(Flags | BindingFlags.Static).Where(m => m.Name == "Parse").MaxBy(m => m.GetParameters().Length)!;
    object?[] arguments = parse.GetParameters().Length == 3
        ? [RazorSourceDocument.Create(request.Text, request.Path), options, CancellationToken.None]
        : [RazorSourceDocument.Create(request.Text, request.Path), options];
    var tree = parse.Invoke(null, arguments)!;
    var root = treeType.GetProperty("Root", Flags)!.GetValue(tree)!;
    var diagnostics = (IEnumerable)treeType.GetProperty("Diagnostics", Flags)!.GetValue(tree)!;
    var errors = diagnostics.Cast<object>().Select(d => d.ToString() ?? "Razor syntax error").ToArray();
    Console.Write(JsonSerializer.Serialize(new RazorParseResult(Read(root), errors), new JsonSerializerOptions { MaxDepth = 256 }));
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    Console.Write(JsonSerializer.Serialize(new RazorParseResult(null, ["The installed Razor parser could not read this file: " + (ex.InnerException ?? ex).Message])));
}

RazorSyntaxNode Read(object node)
{
    var type = node.GetType();
    var result = new RazorSyntaxNode { Kind = type.Name, Start = (int)Get(node, "Position")!, Length = (int)Get(node, "EndPosition")! - (int)Get(node, "Position")! };
    if (result.Kind is "MarkupStartTagSyntax" or "MarkupAttributeBlockSyntax" or "MarkupMinimizedAttributeBlockSyntax") result.Name = Get(node, "Name")?.ToString();
    if (result.Kind == "RazorDirectiveSyntax") result.Name = (Get(node, "DirectiveDescriptor") as DirectiveDescriptor)?.Directive;
    if (Get(node, "Value") is { } value && result.Kind == "MarkupAttributeBlockSyntax")
    {
        result.ValueStart = (int)Get(value, "Position")!;
        result.ValueLength = (int)Get(value, "EndPosition")! - result.ValueStart;
    }
    foreach (var child in (IEnumerable)type.GetMethod("ChildNodes", Flags, Type.EmptyTypes)!.Invoke(node, null)!) result.Children.Add(Read(child!));
    return result;
}
object? Get(object value, string property) => value.GetType().GetProperty(property, Flags)?.GetValue(value);
