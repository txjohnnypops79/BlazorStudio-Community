using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using BlazorStudio.Core.Services;

// Reproducible native-project demonstration through the same services used by the IDE.
// Always creates a fresh SDK project; existing user projects are never modified.
var parent = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/ide-demo");
Directory.CreateDirectory(parent);
var workspace = new DotNetWorkspaceService(parent, new NoDialog(), restrictToDefaultDirectory: true);
var solution = await workspace.CreateAsync(new() { ProjectName="PublicIdeDemo",SolutionName="PublicIdeDemo",DestinationDirectory=parent,Template=ProjectTemplateKind.BlazorWebApp,TargetFramework="net10.0",InitializeGit=false });
var app = solution.Projects.Single(p=>p.IsRunnable);
var projectRoot = Path.GetDirectoryName(app.Path)!;
var components = Path.Combine(projectRoot,"Components");
var custom = Path.Combine(components,"ApprovedBadge.razor");
await workspace.ApplyFileChangesAsync(solution,[new(null,custom,"""
    @namespace PublicIdeDemo.Components
    <aside class="approved-badge">@Caption</aside>
    @code { [Microsoft.AspNetCore.Components.Parameter] public string Caption { get; set; } = "Approved component"; }
    """ + "\n")]);
solution = await workspace.OpenAsync(solution.Path);
var pages = Path.Combine(components,"Pages");
var created = await NativeRazorFiles.CreateAsync(solution,app.Path,pages,"StockPage","/stock-demo",true);
await workspace.ApplyFileChangesAsync(solution,created);
solution = await workspace.OpenAsync(solution.Path);
var pagePath = Path.Combine(pages,"StockPage.razor");
var original = await workspace.OpenDocumentAsync(solution,pagePath);
var model = await NativeRazorDocument.OpenAsync(original.Text,pagePath);
var state = await CustomComponentRegistrations.LoadAsync(solution,workspace,pagePath,model);
var descriptor = await CustomComponentDiscovery.DiscoverAsync(solution,workspace,app.Path,custom);
state = await CustomComponentRegistrations.SaveAsync(solution,workspace,state,descriptor); model.SetComponents(state.Registry);
await model.AddComponentAsync(model.Elements.Single(e=>e.Tag=="section").Id,descriptor.Id);
var node = model.Elements.Single(e=>e.Component?.Id==descriptor.Id);
await model.SetParameterAsync(node.Id,"Caption",ComponentParameterValues.Value("Visually added approved component"));
await workspace.SaveDocumentAsync(solution,original,model.Text);
var behind = await workspace.OpenDocumentAsync(solution,pagePath+".cs");
await workspace.SaveDocumentAsync(solution,behind,"""
    namespace PublicIdeDemo;
    public partial class StockPage
    {
        // Developer-owned business logic: visual edits must preserve this method.
        private string NormalizeSku(string sku) => sku.Trim().ToUpperInvariant();
    }
    """ + "\n");
await using var execution = new DotNetWorkspaceExecution();
var logs = new ConcurrentQueue<WorkspaceLog>();
var built = await execution.BuildAsync(solution,app.Path,"Debug","",logs.Enqueue,CancellationToken.None);
if(built.ExitCode!=0) throw new InvalidOperationException(string.Join('\n',logs.Select(l=>l.Text)));
var socket = new TcpListener(IPAddress.Loopback,0); socket.Start(); var port=((IPEndPoint)socket.LocalEndpoint).Port; socket.Stop();
var settings = Path.Combine(projectRoot,"Properties","launchSettings.json");
var settingsOriginal = await workspace.OpenDocumentAsync(solution,settings);
var json = System.Text.Json.JsonSerializer.Serialize(new { profiles = new { demo = new { commandName="Project",applicationUrl=$"http://127.0.0.1:{port}", environmentVariables=new { ASPNETCORE_ENVIRONMENT="Development" } } } });
await workspace.SaveDocumentAsync(solution,settingsOriginal,json+"\n");
solution = await workspace.OpenAsync(solution.Path);
await execution.StartAsync(solution,new(app.Path,"demo"),logs.Enqueue,CancellationToken.None);
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
while(execution.Running.Single().Url is null) { if(execution.Running.Single().HasExited) throw new InvalidOperationException(string.Join('\n',logs.Select(l=>l.Text))); await Task.Delay(100,timeout.Token); }
using var http=new HttpClient();
var html=await http.GetStringAsync(execution.Running.Single().Url!.TrimEnd('/')+"/stock-demo",timeout.Token);
if(!html.Contains("Visually added approved component",StringComparison.Ordinal)) throw new InvalidOperationException("Running SDK project did not render the saved custom component.");
var reloaded=await workspace.OpenAsync(solution.Path);
var saved=await workspace.OpenDocumentAsync(reloaded,pagePath);
if(!saved.Text.Contains(descriptor.TypeName,StringComparison.Ordinal)||!(await workspace.OpenDocumentAsync(reloaded,pagePath+".cs")).Text.Contains("NormalizeSku",StringComparison.Ordinal)) throw new InvalidOperationException("Saved source did not reopen correctly.");
await execution.StopAsync();
Console.WriteLine("IDE demo passed: SDK creation -> real page -> registered custom component -> C# -> build -> HTTP render -> reopen.");
Console.WriteLine("Open in the desktop IDE: "+solution.Path);
Console.WriteLine("Page: "+pagePath);

sealed class NoDialog:IWorkspaceDialog
{
    public bool IsAvailable=>false;
    public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken=default)=>Task.FromResult<string?>(null);
    public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken=default)=>Task.FromResult<string?>(null);
}
