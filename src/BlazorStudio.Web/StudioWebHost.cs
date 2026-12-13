using BlazorStudio.Core.Services;
using BlazorStudio.Web.Components;
using Microsoft.AspNetCore.DataProtection;

namespace BlazorStudio.Web;

public static class StudioWebHost
{
    public static void Run(string[] args, Action<IServiceCollection>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.UseStaticWebAssets(); // serve the designer's css/js/monaco from BlazorStudio.Core in any environment
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents()
            .AddHubOptions(o => o.MaximumReceiveMessageSize = 4 * 1024 * 1024); // code editors send whole files
        builder.Services.AddScoped<IWorkspaceExecution, UnavailableWorkspaceExecution>();
        builder.Services.AddScoped<WorkspaceCloseGuard>();
        var workspaceRoot = Path.Combine(AppContext.BaseDirectory, "projects", "workspaces");
        var keyRoot = Path.Combine(AppContext.BaseDirectory, "projects", ".data-protection");
        Directory.CreateDirectory(keyRoot);
        builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keyRoot));
        builder.Services.AddSingleton<IWorkspaceDialog, NoWorkspaceDialog>();
        builder.Services.AddSingleton<IWorkspaceService>(services => new DotNetWorkspaceService(
            workspaceRoot,
            services.GetRequiredService<IWorkspaceDialog>(),
            restrictToDefaultDirectory: true));

        configure?.Invoke(builder.Services);
        var app = builder.Build();
        app.UseAntiforgery();
        app.MapStaticAssets();
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
        app.Run();
    }
}

/// <summary>The browser host accepts server-side paths only inside its isolated workspace root.</summary>
internal sealed class NoWorkspaceDialog : IWorkspaceDialog
{
    public bool IsAvailable => false;
    public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}
