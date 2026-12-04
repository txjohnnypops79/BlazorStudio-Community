using System.Globalization;
using System.Reflection;
using System.Text;

// An intentionally small public-surface gate. SDK package validation adds assembly checks during pack.
// Baselines are reviewed source artifacts; normal verification never rewrites them.
var root = Path.GetFullPath(args.ElementAtOrDefault(1) ?? ".");
var record = args.FirstOrDefault() == "record";
var baseline = args.FirstOrDefault() == "baseline";
var assemblies = new[] { typeof(BlazorStudio.Designer.EmbeddedFormDesigner).Assembly, typeof(BlazorStudio.Forms.FormRuntime).Assembly, typeof(BlazorStudio.Forms.SqlServer.FormsDbContext).Assembly }.ToList();
var contracts = assemblies.SelectMany(a => a.GetReferencedAssemblies()).FirstOrDefault(a => a.Name == "BlazorStudio.Contracts");
if (contracts is not null) assemblies.Insert(0, Assembly.Load(contracts));
Directory.CreateDirectory(Path.Combine(root, "eng", "api"));
foreach (var assembly in assemblies)
{
    var lines = new SortedSet<string>(StringComparer.Ordinal);
    foreach (var type in assembly.GetExportedTypes().Concat(assembly.GetForwardedTypes()).Distinct())
    {
        lines.Add($"TYPE {Name(type)} : {Name(type.BaseType)} [{string.Join(',', type.GetInterfaces().Select(Name).Order(StringComparer.Ordinal))}]");
        foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            var text = member switch
            {
                MethodInfo m when !m.IsSpecialName => $"METHOD {Name(m.ReturnType)} {m.Name}({Params(m.GetParameters())})" + (m.IsGenericMethod ? " <" + string.Join(',',m.GetGenericArguments().Select(Name)) + ">" : ""),
                ConstructorInfo c => $"CTOR ({Params(c.GetParameters())})",
                PropertyInfo p => $"PROPERTY {Name(p.PropertyType)} {p.Name} {p.CanRead}/{p.SetMethod?.IsPublic == true}",
                FieldInfo f when !f.IsSpecialName => $"FIELD {Name(f.FieldType)} {f.Name}" + (f.IsLiteral ? "=" + Convert.ToString(f.GetRawConstantValue(),CultureInfo.InvariantCulture) : ""),
                EventInfo e => $"EVENT {Name(e.EventHandlerType)} {e.Name}",
                _ => null
            };
            if (text is not null) lines.Add(Name(type) + " " + text);
        }
    }
    var path = Path.Combine(root,"eng","api",assembly.GetName().Name + ".txt");
    if (record || baseline && !File.Exists(path)) { File.WriteAllText(path,string.Join('\n',lines)+"\n",new UTF8Encoding(false)); Console.WriteLine("Recorded " + Path.GetFileName(path)); continue; }
    var expected = File.ReadAllLines(path).ToHashSet(StringComparer.Ordinal);
    var removed = expected.Except(lines).ToArray();
    if (removed.Length > 0) { Console.Error.WriteLine("Public API removed/changed in " + assembly.GetName().Name + ":\n" + string.Join('\n', removed.Take(20))); Environment.ExitCode=1; }
    else Console.WriteLine($"API compatible: {assembly.GetName().Name} ({lines.Count} entries)");
}
static string Name(Type? type) => type is null ? "-" : type.IsByRef ? Name(type.GetElementType())+"&" : type.IsArray ? Name(type.GetElementType())+"[]" : type.IsGenericType ? type.GetGenericTypeDefinition().FullName!.Split('`')[0]+"<"+string.Join(',',type.GetGenericArguments().Select(Name))+">" : type.FullName ?? type.Name;
static string Params(ParameterInfo[] values) => string.Join(',', values.Select(p=>Name(p.ParameterType)+" "+p.Name+(p.IsOptional?"="+(p.DefaultValue is null?"null":Convert.ToString(p.DefaultValue,CultureInfo.InvariantCulture)):"")));
