using BlazorStudio.Designer;
using EmbeddedDesignerHost;
using EmbeddedDesignerHost.Components;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using BlazorStudio.Forms;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddScoped<ProtectedSessionStorage>();
builder.Services.AddScoped<SessionDocumentStore>();
builder.Services.AddScoped<IDesignerDocumentStore>(sp => sp.GetRequiredService<SessionDocumentStore>());
builder.Services.AddScoped<SampleMessageService>();
builder.Services.AddBlazorForms(new() { AllowedComponentIds = FormDemo.Allowed },
    actions => actions.Add("GoToBuilder", "Back to builder", FormActionKind.NavigateToApprovedRoute, "/forms/designer"),
    sources => sources.Add("company-locations", (context, ct) =>
    {
        // Replace this finite sample with a company-filtered service query; never accept CompanyID from a field.
        IReadOnlyList<FormOption> choices = context.Actor.TenantId == "sample-company" ? [new("main", "Main warehouse"), new("receiving", "Receiving dock")] : [];
        return Task.FromResult(choices);
    }));
builder.Services.AddSingleton<IFormStore>(new FileFormStore(Path.Combine(builder.Environment.ContentRootPath, "App_Data", "forms")));
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddScoped<IFormActorProvider, DevelopmentFormActor>();
    builder.Services.AddScoped<IFormAuthorization, SampleFormAuthorization>();
}
builder.Services.AddBlazorDesigner(catalog => catalog.AddAction("show-message", "Show host message")
    .Add<ApprovedCounter>("sample:counter", "Approved counter", registration =>
    {
        registration.Parameter(nameof(ApprovedCounter.Caption)).DefaultValue = DesignerValues.Json("Stock check");
        registration.Parameter(nameof(ApprovedCounter.Caption)).MaximumLength = 80;
        registration.Parameter(nameof(ApprovedCounter.Quantity)).DefaultValue = DesignerValues.Json(5);
        registration.Parameter(nameof(ApprovedCounter.Quantity)).Minimum = 0;
        registration.Parameter(nameof(ApprovedCounter.Quantity)).Maximum = 500;
    }));
var app = builder.Build();
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/error");
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
