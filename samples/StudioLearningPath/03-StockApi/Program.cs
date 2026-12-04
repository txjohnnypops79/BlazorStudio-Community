using StudioStock.Components;
using StudioStock.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton<StockService>();
builder.Services.AddControllers();
builder.Services.AddHttpClient("StockApi", http => {
    http.BaseAddress = new Uri(builder.Configuration["StockApi:BaseUrl"] ?? "http://127.0.0.1:5323/");
    http.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddScoped<StockApiClient>();
var app = builder.Build();
app.UseExceptionHandler("/error", createScopeForErrors: true);
app.UseStaticFiles();
app.UseAntiforgery();
app.MapGet("/error", () => Results.Problem("The request could not be completed. Check the server log."));
app.MapControllers();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
