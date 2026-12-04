using System.Text.Json;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

public static class CustomComponentDiscovery
{
    static readonly Lazy<MetadataReference[]> References = new(() => ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator)
        .Append(typeof(Microsoft.AspNetCore.Components.ParameterAttribute).Assembly.Location).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => MetadataReference.CreateFromFile(p)).ToArray());

    public static async Task<CustomComponentDescriptor> DiscoverAsync(WorkspaceSolution solution, IWorkspaceService workspace, string ownerProject, string sourcePath, CancellationToken token = default)
    {
        var owner = solution.Projects.Single(p => p.Path == WorkspacePaths.Project(solution, ownerProject));
        sourcePath = WorkspacePaths.Document(solution, sourcePath);
        if (!sourcePath.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)) throw new WorkspaceOperationException("Select the component's .razor source file.");
        var project = ProjectFor(solution, sourcePath);
        if (!ReachableProjects(solution, owner).Contains(project.Path)) throw new WorkspaceOperationException("The component must be in this project or a referenced project. Add the intended project reference in your solution first.");
        var sourceSnapshot = await workspace.OpenDocumentAsync(solution, sourcePath, token);
        var text = sourceSnapshot.Text;
        var parsed = await NativeRazorDocument.OpenAsync(text, sourcePath, token);
        if (!parsed.Editable) throw new WorkspaceOperationException("Resolve component Razor syntax errors before discovering metadata: " + string.Join(" ", parsed.Parse.Errors));
        var context = await ReadContextAsync(solution, workspace, project, sourcePath, parsed, token);
        var name = Path.GetFileNameWithoutExtension(sourcePath);
        if (!NativeRazorFiles.ValidName(name)) throw new WorkspaceOperationException("The source filename must be a valid component name.");
        var xml = XDocument.Parse((await workspace.OpenDocumentAsync(solution, project.Path, token)).Text);
        var assembly = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "AssemblyName")?.Value ?? project.Name;
        var descriptor = new CustomComponentDescriptor
        {
            Id = assembly + ":" + context.Namespace + "." + name,
            TypeName = context.Namespace + "." + name,
            AssemblyName = assembly,
            Approved = true,
            SourceProject = Path.GetRelativePath(Path.GetDirectoryName(owner.Path)!, project.Path),
            SourcePath = Path.GetRelativePath(Path.GetDirectoryName(project.Path)!, sourcePath),
            SourceHash = sourceSnapshot.ContentHash,
            DisplayName = name,
            Category = project == owner ? "Project components" : project.Name,
            Generic = parsed.Parse.Root!.Descendants().Any(n => n.Kind == "RazorDirectiveSyntax" && n.Name == "typeparam"),
            Preview = new() { Label = name, RequiresServices = parsed.Parse.Root.Descendants().Any(n => n.Kind == "RazorDirectiveSyntax" && n.Name == "inject") }
        };
        var bodies = parsed.Parse.Root.Descendants().Where(n => n.Kind == "RazorDirectiveSyntax" && n.Name is "code" or "functions")
            .Select(n => n.Descendants().FirstOrDefault(c => c.Kind == "CSharpCodeBlockSyntax" && c.Children.Any(x => x.Kind == "CSharpCodeBlockSyntax")))
            .Where(n => n is not null).Select(n => parsed.Slice(n!.Children.First(c => c.Kind == "CSharpCodeBlockSyntax")));
        var synthetic = string.Join("\n", context.Usings.Select(u => "using " + u + ";")) + "\nnamespace " + context.Namespace + ";\npublic partial class " + name + " : Microsoft.AspNetCore.Components.ComponentBase {\n" + string.Join("\n", bodies) + "\n}";
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(synthetic, path: sourcePath + ".metadata.cs") };
        var knownFiles = NativeRazorFiles.Flatten(project.Children).Where(n => !n.IsDirectory && n.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
        if (File.Exists(sourcePath + ".cs")) knownFiles = knownFiles.Prepend(new WorkspaceNode { Name = name + ".razor.cs", Path = sourcePath + ".cs" });
        var files = knownFiles.DistinctBy(n => n.Path, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(n => n.Path.Equals(sourcePath + ".cs", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (files.Length > 300) descriptor.Diagnostics.Add("Metadata reads the first 300 C# files; unresolved external/inherited types need manual metadata.");
        var metadataCharacters = synthetic.Length;
        foreach (var file in files.Take(300))
        {
            var snapshot = await workspace.OpenDocumentAsync(solution, file.Path, token);
            metadataCharacters += snapshot.Text.Length;
            if (metadataCharacters > 16 * 1024 * 1024) throw new WorkspaceOperationException("Source metadata exceeds the 16 MB inspection budget. Use an explicit, smaller manual registration.");
            if (file.Path.Equals(sourcePath + ".cs", StringComparison.OrdinalIgnoreCase)) descriptor.CodeBehindHash = snapshot.ContentHash;
            trees.Add(CSharpSyntaxTree.ParseText(snapshot.Text, path: file.Path));
        }
        // Compilation supplies symbols/constants only. No emit, generators, assembly loading or component activation.
        var compilation = CSharpCompilation.Create("ComponentMetadata", trees, References.Value, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var type = compilation.GetTypeByMetadataName(descriptor.TypeName);
        if (type is null) throw new WorkspaceOperationException("Cannot resolve the component partial class. Check its namespace and source file name.");
        descriptor.Preview.RequiresServices |= type.GetMembers().OfType<IPropertySymbol>().Any(p => p.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Microsoft.AspNetCore.Components.InjectAttribute"));
        foreach (var property in type.GetMembers().OfType<IPropertySymbol>().Where(p => p.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Microsoft.AspNetCore.Components.ParameterAttribute")))
        {
            var propertyType = property.Type;
            var attributes = property.GetAttributes();
            var required = attributes.Any(a => a.AttributeClass?.ToDisplayString() == "Microsoft.AspNetCore.Components.EditorRequiredAttribute");
            if (propertyType is INamedTypeSymbol named && named.ContainingNamespace.ToDisplayString() == "Microsoft.AspNetCore.Components" && named.MetadataName is "EventCallback" or "EventCallback`1")
            {
                var argument = named.TypeArguments.FirstOrDefault();
                var argumentName = argument is null ? null : TypeName(argument);
                descriptor.Events.Add(new(property.Name, argumentName, argument?.TypeKind is TypeKind.TypeParameter or TypeKind.Error || argumentName is not null && !ComponentParameterValues.SafeCallbackType(argumentName) ? "Unresolved/generic callback type is code-only." : null));
                continue;
            }
            if (propertyType is INamedTypeSymbol fragment && fragment.ContainingNamespace.ToDisplayString() == "Microsoft.AspNetCore.Components" && fragment.MetadataName is "RenderFragment" or "RenderFragment`1")
            {
                descriptor.ChildContent.Add(new(property.Name, fragment.IsGenericType, required)); continue;
            }
            var nullable = propertyType.NullableAnnotation == NullableAnnotation.Annotated;
            if (propertyType is INamedTypeSymbol optional && optional.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T) { nullable = true; propertyType = optional.TypeArguments[0]; }
            var parameter = new ComponentParameterDescriptor
            {
                Name = property.Name,
                TypeName = TypeName(propertyType),
                Nullable = nullable,
                EditorRequired = required,
                Required = attributes.Any(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DataAnnotations.RequiredAttribute"),
                Kind = propertyType.SpecialType switch { SpecialType.System_String => ComponentParameterKind.String, SpecialType.System_Boolean => ComponentParameterKind.Boolean, SpecialType.System_Int32 => ComponentParameterKind.Int32, SpecialType.System_Decimal => ComponentParameterKind.Decimal, _ => propertyType.TypeKind == TypeKind.Enum ? ComponentParameterKind.Enum : ComponentParameterKind.Unsupported }
            };
            if (property.DeclaredAccessibility != Accessibility.Public || property.SetMethod?.DeclaredAccessibility != Accessibility.Public || property.SetMethod.IsInitOnly)
            { parameter.Kind = ComponentParameterKind.Unsupported; parameter.Diagnostic = "Parameters need a public non-init setter."; }
            if (propertyType.TypeKind == TypeKind.Enum)
                parameter.EnumValues = propertyType.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).Select(f => new ComponentEnumValue(f.Name, Convert.ToString(f.ConstantValue, System.Globalization.CultureInfo.InvariantCulture)!)).ToList();
            foreach (var attribute in attributes)
            {
                if (attribute.AttributeClass?.ToDisplayString() == "System.ComponentModel.DataAnnotations.RangeAttribute" && attribute.ConstructorArguments.Length == 2)
                { parameter.Minimum = Convert.ToDecimal(attribute.ConstructorArguments[0].Value, System.Globalization.CultureInfo.InvariantCulture); parameter.Maximum = Convert.ToDecimal(attribute.ConstructorArguments[1].Value, System.Globalization.CultureInfo.InvariantCulture); }
                if (attribute.AttributeClass?.Name is "StringLengthAttribute" or "MaxLengthAttribute" && attribute.ConstructorArguments.FirstOrDefault().Value is int limit) parameter.MaximumLength = limit;
                var validation = false;
                for (var current = attribute.AttributeClass?.BaseType; current is not null; current = current.BaseType)
                    if (current.ToDisplayString() == "System.ComponentModel.DataAnnotations.ValidationAttribute") validation = true;
                var fullName = attribute.AttributeClass?.ToDisplayString();
                if (validation && (fullName is not ("System.ComponentModel.DataAnnotations.RequiredAttribute" or "System.ComponentModel.DataAnnotations.RangeAttribute" or "System.ComponentModel.DataAnnotations.StringLengthAttribute" or "System.ComponentModel.DataAnnotations.MaxLengthAttribute")
                    || fullName == "System.ComponentModel.DataAnnotations.RangeAttribute" && attribute.ConstructorArguments.Length != 2
                    || fullName == "System.ComponentModel.DataAnnotations.StringLengthAttribute" && attribute.NamedArguments.Any(a => a.Key == "MinimumLength" && a.Value.Value is int minimum && minimum > 0)))
                { parameter.Kind = ComponentParameterKind.Unsupported; parameter.Diagnostic = "This validation rule requires Code: " + attribute.AttributeClass?.Name; }
            }
            var declaration = property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(token) as PropertyDeclarationSyntax;
            if (declaration?.Initializer?.Value is { } initializer)
            {
                var constant = compilation.GetSemanticModel(initializer.SyntaxTree).GetConstantValue(initializer, token);
                if (constant.HasValue)
                {
                    if (parameter.Kind == ComponentParameterKind.Enum && constant.Value is not null)
                    {
                        var option = parameter.EnumValues.FirstOrDefault(e => e.Value == Convert.ToString(constant.Value, System.Globalization.CultureInfo.InvariantCulture));
                        if (option is not null) parameter.DefaultValue = ComponentParameterValues.Value(option.Name);
                        else descriptor.Diagnostics.Add(parameter.Name + ": unnamed/combined enum default is preserved by omitting the attribute; edit combinations in Code.");
                    }
                    else if (parameter.Kind != ComponentParameterKind.Unsupported) parameter.DefaultValue = ComponentParameterValues.Value(constant.Value);
                }
                else descriptor.Diagnostics.Add(property.Name + ": initializer is not a compile-time constant; it was not executed.");
            }
            else if (parameter.Kind != ComponentParameterKind.Unsupported)
                parameter.DefaultValue = ComponentParameterValues.Value(parameter.Nullable || parameter.Kind == ComponentParameterKind.String ? null : parameter.Kind == ComponentParameterKind.Boolean ? false : parameter.Kind == ComponentParameterKind.Enum ? parameter.EnumValues.FirstOrDefault(e => e.Value == "0")?.Name : (object)0);
            if (parameter.Kind == ComponentParameterKind.Unsupported)
            {
                parameter.Diagnostic ??= "This parameter type is code-only: " + parameter.TypeName;
                descriptor.Diagnostics.Add(parameter.Name + ": " + parameter.Diagnostic);
            }
            descriptor.Parameters.Add(parameter);
        }
        if (descriptor.Generic) descriptor.Diagnostics.Add("Generic component type arguments/inference are code-only in this phase.");
        if (descriptor.Preview.RequiresServices) descriptor.Diagnostics.Add("Injected services are not activated in Design. Use the running application Preview.");
        if (descriptor.ChildContent.Any(c => c.Templated || c.Name != "ChildContent")) descriptor.Diagnostics.Add("Named/templated fragments are preserved in Code; visual nesting supports untyped ChildContent only.");
        descriptor.Diagnostics.Add("Source discovery reads declared [Parameter] members only. Inherited/cascading parameters, aliases from unresolved dependencies and generated members may need explicit metadata.");
        CustomComponentRegistry.ValidateDescriptor(descriptor);
        return descriptor;
    }
    static string TypeName(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", "", StringComparison.Ordinal);
    public static WorkspaceProject ProjectFor(WorkspaceSolution solution, string path) => solution.Projects.Where(p => path.StartsWith(Path.GetDirectoryName(p.Path)! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).OrderByDescending(p => p.Path.Length).FirstOrDefault() ?? throw new WorkspaceOperationException("Choose a source file inside an opened project.");
    public static HashSet<string> ReachableProjects(WorkspaceSolution solution, WorkspaceProject owner)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase); Visit(owner); return result;
        void Visit(WorkspaceProject project)
        {
            if (!result.Add(project.Path)) return;
            foreach (var reference in project.ProjectReferences)
            {
                var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project.Path)!, reference.Replace('\\', Path.DirectorySeparatorChar)));
                if (solution.Projects.FirstOrDefault(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } target) Visit(target);
            }
        }
    }
    public static async Task<(string Namespace, List<string> Usings)> ReadContextAsync(WorkspaceSolution solution, IWorkspaceService workspace, WorkspaceProject project, string path, NativeRazorDocument document, CancellationToken token = default)
    {
        var root = Path.GetDirectoryName(project.Path)!;
        var xml = XDocument.Parse((await workspace.OpenDocumentAsync(solution, project.Path, token)).Text);
        var rootNamespace = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "RootNamespace")?.Value ?? project.Name.Replace('-', '_');
        var imports = new List<(string Folder, NativeRazorDocument Document)>();
        var folder = Path.GetDirectoryName(path)!;
        while (folder == root || folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            var file = Path.Combine(folder, "_Imports.razor");
            if (File.Exists(file)) imports.Add((folder, await NativeRazorDocument.OpenAsync((await workspace.OpenDocumentAsync(solution, file, token)).Text, file, token)));
            if (folder == root) break;
            folder = Path.GetDirectoryName(folder)!;
        }
        var explicitNamespace = Directive(document, "namespace");
        var inherited = imports.FirstOrDefault(i => Directive(i.Document, "namespace") is not null);
        var relative = Path.GetRelativePath(inherited.Folder ?? root, Path.GetDirectoryName(path)!);
        var ns = explicitNamespace ?? (inherited.Document is null ? rootNamespace : Directive(inherited.Document, "namespace")) + (relative == "." ? "" : "." + relative.Replace(Path.DirectorySeparatorChar, '.'));
        if (!CustomComponentRegistry.ValidType(ns)) throw new WorkspaceOperationException("Cannot resolve the component namespace without evaluating project properties.");
        var usings = new List<string> { "System", "System.Threading.Tasks", "Microsoft.AspNetCore.Components", "Microsoft.AspNetCore.Components.Web" };
        foreach (var input in imports.Select(i => i.Document).Append(document))
        {
            foreach (var node in input.Parse.Root?.Descendants().Where(n => n.Kind == "CSharpCodeBlockSyntax") ?? [])
            {
                var source = input.Slice(node).Trim();
                if (!source.StartsWith("@using ", StringComparison.Ordinal)) continue;
                var directive = SyntaxFactory.ParseCompilationUnit(source[1..].TrimEnd() + ";").Usings.FirstOrDefault();
                if (directive?.Name is { } name && directive.Alias is null && directive.StaticKeyword.RawKind == 0 && !name.ContainsDiagnostics) usings.Add(name.ToString());
            }
        }
        return (ns, usings.Distinct(StringComparer.Ordinal).ToList());
    }
    static string? Directive(NativeRazorDocument document, string name)
    {
        var node = document.Parse.Root?.Descendants().FirstOrDefault(n => n.Kind == "RazorDirectiveSyntax" && n.Name == name);
        return node is null ? null : document.Slice(node).Trim()[(name.Length + 1)..].Trim();
    }
}
