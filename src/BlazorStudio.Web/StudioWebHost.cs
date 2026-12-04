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
        builder.Services.AddScoped<IProjectFiles, DiskProjectFiles>();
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

/// <summary>No native dialogs in a browser: projects are kept in a "projects" folder beside the app.</summary>
internal sealed class DiskProjectFiles : IProjectFiles
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "projects");

    public Task<OpenedProject?> OpenAsync()
    {
        var latest = Directory.Exists(Root)
            ? new DirectoryInfo(Root).GetFiles("*.json").Where(f => f.Name.EndsWith(".blazorproject.json", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".fsform.json", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
            : null;
        return Task.FromResult(latest is null ? null : new OpenedProject(latest.FullName, File.ReadAllText(latest.FullName)));
    }

    public Task<string?> SaveAsync(string json, string? currentPath, string suggestedName)
    {
        Directory.CreateDirectory(Root);
        if (!Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(suggestedName)) throw new InvalidOperationException("Choose a valid project name.");
        var target = Path.GetFullPath(currentPath ?? Path.Combine(Root, suggestedName + ".blazorproject.json"));
        if (currentPath is null && File.Exists(target))
            target = Path.Combine(Root, suggestedName + "-" + Guid.NewGuid().ToString("N")[..8] + ".blazorproject.json");
        if (!target.StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Save projects inside the browser workspace.");
        ProjectFileWriter.Save(target, json);
        return Task.FromResult<string?>(target);
    }

    public async Task<string?> ExportAsync(string pageName, IReadOnlyDictionary<string, string> files)
    {
        var parent = Path.Combine(Root, "export");
        Directory.CreateDirectory(parent);
        return await GeneratedProjectWriter.WriteBundleAsync(parent,
            pageName + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff"), files);
    }
}
