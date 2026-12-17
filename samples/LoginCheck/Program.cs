using LoginCheck.Components;
using LoginCheck.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton<SampleUsers>();
builder.Services.AddHttpClient();
builder.Services.AddControllers();
var app = builder.Build();
app.UseExceptionHandler("/error", createScopeForErrors: true);
app.UseAntiforgery();
app.MapGet("/error", () => Results.Problem("The request could not be completed."));
app.MapControllers();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
