using BlazorStudio.Core;
using BlazorStudio.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;
using Photino.NET;

namespace BlazorStudio.Photino;

/// <summary>
/// Starts Blazor Studio inside a Photino window.
/// Photino works on Windows, Mac and Linux, so this one host can run Studio everywhere.
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var builder = PhotinoBlazorAppBuilder.CreateDefault(args);

        // The window doesn't exist until the app is built, so the dialogs
        // hold this holder and look up the real window when they open.
        var windowHolder = new StudioWindowHolder();

        AddStudioServices(builder.Services, windowHolder);

        // Studio is the main Razor component. It fills the <div id="app"> in wwwroot/index.html.
        builder.RootComponents.Add<Studio>("#app");

        var app = builder.Build();
        windowHolder.Window = app.MainWindow;

        SetUpWindow(app);

        app.Run();
    }

    /// <summary>Registers everything the Studio component asks for.</summary>
    private static void AddStudioServices(IServiceCollection services, StudioWindowHolder windowHolder)
    {
        // Asks Studio for permission before the window closes, so unsaved edits are not lost.
        services.AddSingleton(new WorkspaceCloseGuard());

        // Open, Save and Export use the operating system's own file dialogs.
        services.AddSingleton<IProjectFiles>(new PhotinoProjectFiles(windowHolder));

        // Build and Run call the dotnet command line.
        services.AddScoped<IWorkspaceExecution, DotNetWorkspaceExecution>();

        // Pickers for opening a solution or choosing where a new one goes.
        var workspaceDialog = new PhotinoWorkspaceDialog(windowHolder);
        services.AddSingleton<IWorkspaceDialog>(workspaceDialog);

        // New solutions are created in Documents/Blazor Studio by default.
        string documentsFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string defaultSolutionsFolder = Path.Combine(documentsFolder, "Blazor Studio");
        services.AddSingleton<IWorkspaceService>(new DotNetWorkspaceService(
            defaultSolutionsFolder,
            workspaceDialog,
            restrictToDefaultDirectory: false));
    }

    /// <summary>Sets the window's title, size and behaviour.</summary>
    private static void SetUpWindow(PhotinoBlazorApp app)
    {
        PhotinoWindow window = app.MainWindow;

        window.SetTitle("Blazor Studio Community");
        window.SetSize(1500, 920);
        window.SetMinSize(1000, 640);
        window.Center();

        // Photino prints every message between .NET and the page unless we quiet it down.
        window.SetLogVerbosity(0);

        // Lets Paste read the clipboard without the page asking for permission.
        window.SetGrantBrowserPermissions(true);

        // F12 developer tools are handy while debugging, but stay off in a release build.
#if DEBUG
        window.SetDevToolsEnabled(true);
#else
        window.SetDevToolsEnabled(false);
#endif

        // On Windows the web view needs a writable folder for its cache.
        // The folder next to the .exe is read-only once installed under Program Files.
        if (OperatingSystem.IsWindows())
        {
            window.SetTemporaryFilesPath(Path.Combine(AppFolders.AppData, "WebView2"));
        }

        // Check for unsaved work before closing.
        var closeGuard = app.Services.GetRequiredService<WorkspaceCloseGuard>();
        var closer = new StudioWindowCloser(window, closeGuard);
        window.RegisterWindowClosingHandler(closer.OnWindowClosing);

        // Show crashes in a message box instead of the app vanishing.
        AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
        {
            string message = "Blazor Studio hit an unexpected error.\n\n" + e.ExceptionObject;
            window.ShowMessage("Blazor Studio", message, PhotinoDialogButtons.Ok, PhotinoDialogIcon.Error);
        };
    }
}
