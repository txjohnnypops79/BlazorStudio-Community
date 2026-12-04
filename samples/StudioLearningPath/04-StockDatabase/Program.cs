using Microsoft.EntityFrameworkCore;
using StudioStock.Components;
using StudioStock.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
var connection = builder.Configuration.GetConnectionString("StockDatabase")
    ?? throw new InvalidOperationException("Set ConnectionStrings__StockDatabase to the tutorial database before running.");
builder.Services.AddDbContextFactory<StockDbContext>(options => options.UseSqlServer(connection));
builder.Services.AddScoped<StockService>();
builder.Services.AddControllers();
builder.Services.AddHttpClient("StockApi", http => {
    http.BaseAddress = new Uri(builder.Configuration["StockApi:BaseUrl"] ?? "http://127.0.0.1:5324/");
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
