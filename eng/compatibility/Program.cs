using System.Reflection;
using System.Runtime.CompilerServices;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;
using BlazorStudio.Designer;
using BlazorStudio.Forms;

// Load the added deployment dependency before JIT resolves references compiled against the old assemblies.
Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory,"BlazorStudio.Contracts.dll"));
Verify();

[MethodImpl(MethodImplOptions.NoInlining)]
static void Verify()
{
    var control=new FsControl { Name="LegacyButton",Kind=ControlKind.Button,Text="Old binary" };
    var page=new PageDocument { Controls=[control] };
    if(PageDocument.FromJson(page.ToJson()).Controls.Single().Text!="Old binary") throw new Exception("Legacy page contract changed.");
    var definition=new DesignerDefinition { Controls=[control] };
    var form=new FormDefinition { Name="Legacy form",Layout=definition };
    if(FormDefinition.FromJson(form.ToJson()).Clone().Name!="Legacy form") throw new Exception("Legacy form contract changed.");
    var actor=new FormActor("tenant","user",["reader"]);
    if(actor.TenantId!="tenant"||typeof(FsControl).Assembly.GetName().Name!="BlazorStudio.Contracts") throw new Exception("Type forwarding failed.");
    Console.WriteLine("Old compiled binary ran against the new assemblies and Contracts dependency without recompilation.");
}
