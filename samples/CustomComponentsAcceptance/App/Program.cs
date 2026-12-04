using StudioSample.App.Components;
using StudioSample.Controls;
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddScoped<IWidgetGreeting, WidgetGreeting>();
var app = builder.Build();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
internal sealed class WidgetGreeting : IWidgetGreeting { public string Message => "Real RCL dependency injection"; }
