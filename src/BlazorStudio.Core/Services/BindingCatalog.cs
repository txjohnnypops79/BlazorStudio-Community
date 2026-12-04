using BlazorStudio.Core.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace BlazorStudio.Core.Services;

public sealed record BindingMember(string Path, string Type, bool Writable, bool IsBoolean,
    bool IsString, bool IsCollection, bool IsStringCollection, IReadOnlyList<string> Columns);

/// <summary>Reads the page's C# symbols without executing or modifying user code.</summary>
public static class BindingCatalog
{
    public static IReadOnlyList<BindingMember> Inspect(PageDocument project)
    {
        var compilation = CSharpCompilation.Create("BindingInspection",
            [CSharpSyntaxTree.ParseText(PageCompiler.GlobalUsings), CSharpSyntaxTree.ParseText(project.Code)],
            PageCompiler.References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var page = compilation.GetTypeByMetadataName(project.Name);
        if (page is null) return [];
        var result = new List<BindingMember>();
        Visit(page, "", 0);
        return result.OrderBy(m => m.Path).ToList();

        void Visit(INamedTypeSymbol type, string prefix, int depth)
        {
            foreach (var member in type.GetMembers().Where(m => !m.IsStatic && !m.IsImplicitlyDeclared))
            {
                ITypeSymbol? valueType = null;
                var writable = false;
                if (member is IFieldSymbol field && !field.IsConst)
                {
                    valueType = field.Type;
                    writable = !field.IsReadOnly;
                }
                if (member is IPropertySymbol { IsIndexer: false, GetMethod: not null } property)
                {
                    if (!compilation.IsSymbolAccessibleWithin(property.GetMethod, page)) continue;
                    valueType = property.Type;
                    writable = property.SetMethod is { IsInitOnly: false } setter && compilation.IsSymbolAccessibleWithin(setter, page);
                }
                if (valueType is null || !compilation.IsSymbolAccessibleWithin(member, page)) continue;
                var path = prefix + member.Name;
                if (!IsMemberPath(path)) continue;
                var element = ElementType(valueType);
                var isString = valueType.SpecialType == SpecialType.System_String;
                var isBoolean = valueType.SpecialType == SpecialType.System_Boolean;
                if (isString || isBoolean || element is not null)
                    result.Add(new(path, valueType.ToDisplayString(), writable, isBoolean, isString,
                        element is not null, element?.SpecialType == SpecialType.System_String,
                        element?.GetMembers().OfType<IPropertySymbol>()
                            .Where(p => !p.IsStatic && !p.IsIndexer && p.GetMethod?.DeclaredAccessibility == Accessibility.Public)
                            .Select(p => p.Name).ToList() ?? []));
                else if (depth < 2 && valueType is INamedTypeSymbol nested && nested.Locations.Any(l => l.IsInSource))
                    Visit(nested, path + ".", depth + 1);
            }
        }
    }

    public static bool IsMemberPath(string path) => path.Split('.').All(part => SyntaxFacts.IsValidIdentifier(part));

    public static bool SupportsValue(FsControl control, BindingMember member) => control.Kind switch
    {
        _ when ComponentCapabilities.IsBoolean(control.Kind) => member.IsBoolean,
        _ when ComponentCapabilities.IsValueInput(control.Kind) || ComponentCapabilities.IsValueDisplay(control.Kind) || ComponentCapabilities.HasTextBinding(control.Kind) => member.IsString,
        _ => false
    };

    public static bool SupportsCollection(FsControl control, BindingMember member) =>
        control.Kind is ControlKind.Grid or ControlKind.DataList ? member.IsCollection : control.Kind == ControlKind.Dropdown && member.IsStringCollection;

    public static bool CanEdit(FsControl control) => ComponentCapabilities.IsValueInput(control.Kind) || ComponentCapabilities.IsBoolean(control.Kind);

    public static List<CompileError> Validate(PageDocument project, IReadOnlyList<BindingMember>? knownMembers = null)
    {
        if (!project.Controls.Any(c => c.Binding.Source.Length > 0 || c.Binding.CollectionSource.Length > 0)) return [];
        var members = knownMembers ?? Inspect(project);
        var errors = new List<CompileError>();
        foreach (var control in project.Controls)
        {
            var binding = control.Binding;
            if (binding.Source.Length > 0)
            {
                var member = members.FirstOrDefault(m => m.Path == binding.Source);
                if (member is null || !SupportsValue(control, member) ||
                    (binding.Mode == BindingMode.TwoWay && (!CanEdit(control) || !member.Writable)))
                    errors.Add(new(0, 0, "FSB001", $"{control.Name}: '{binding.Source}' is not a compatible {binding.Mode} source. Re-select it in Data Binding.", false));
            }
            if (binding.CollectionSource.Length > 0 && !members.Any(m => m.Path == binding.CollectionSource && SupportsCollection(control, m)))
                errors.Add(new(0, 0, "FSB002", $"{control.Name}: '{binding.CollectionSource}' is not a compatible collection.", false));
        }
        return errors;
    }

    private static ITypeSymbol? ElementType(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String) return null;
        if (type is IArrayTypeSymbol array) return array.ElementType;
        return type.AllInterfaces.Prepend(type).OfType<INamedTypeSymbol>()
            .FirstOrDefault(t => t.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0];
    }
}
