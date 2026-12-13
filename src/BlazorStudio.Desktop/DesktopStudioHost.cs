using BlazorStudio.Core;
using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components.WebView.WindowsForms;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorStudio.Desktop;

/// <summary>Starts Studio with native dialogs and services supplied by the calling edition.</summary>
public static class DesktopStudioHost
{
    public static void Run(string title, string storageName, Action<IServiceCollection>? configure = null)
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainWindow(title, storageName, configure));
    }
}

/// <summary>The WinForms shell: one window hosting the Blazor designer in a WebView2.</summary>
internal sealed class MainWindow : Form
{
    public MainWindow(string title, string storageName, Action<IServiceCollection>? configure)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1500, 920);
        MinimumSize = new Size(1000, 640);
        BackColor = Color.FromArgb(15, 17, 21);

        var services = new ServiceCollection();
        var closeGuard = new WorkspaceCloseGuard();
        services.AddSingleton(closeGuard);
        services.AddWindowsFormsBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        services.AddScoped<IWorkspaceExecution, DotNetWorkspaceExecution>();
        var workspaceDialog = new DesktopWorkspaceDialog(this);
        services.AddSingleton<IWorkspaceDialog>(workspaceDialog);
        services.AddSingleton<IWorkspaceService>(new DotNetWorkspaceService(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), storageName == "BlazorStudio" ? "Blazor Studio" : title),
            workspaceDialog,
            restrictToDefaultDirectory: false));

        configure?.Invoke(services);
        var webView = new BlazorWebView
        {
            Dock = DockStyle.Fill,
            HostPage = "wwwroot\\index.html",
            Services = services.BuildServiceProvider()
        };
        // WebView2 defaults to a data folder beside the exe, which is read-only under Program Files.
        webView.BlazorWebViewInitializing += (_, e) => e.UserDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), storageName, "WebView2");
        webView.RootComponents.Add<Studio>("#app");
        Controls.Add(webView);
        var closeApproved = false;
        var closePending = false;
        FormClosing += async (_, e) =>
        {
            if (closeApproved) return;
            e.Cancel = true;
            if (closePending) return;
            closePending = true;
            try
            {
                if (await closeGuard.RequestCloseAsync())
                {
                    closeApproved = true;
                    // Let the first closing event finish before asking Windows to close again.
                    BeginInvoke((Action)Close);
                }
            }
            catch (Exception ex) { MessageBox.Show(this, "The workspace could not close safely. Your source edits are still open.\n\n" + ex.Message, "Blazor Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { closePending = false; }
        };
    }
}

/// <summary>Native solution and destination pickers used only by the trusted desktop host.</summary>
internal sealed class DesktopWorkspaceDialog(Form owner) : IWorkspaceDialog
{
    public bool IsAvailable => true;

    private T OnUi<T>(Func<T> action) => owner.InvokeRequired ? owner.Invoke(action) : action();

    public Task<string?> ChooseExistingAsync(CancellationToken cancellationToken = default) => Task.FromResult(OnUi(() =>
    {
        using var dialog = new OpenFileDialog
        {
            Filter = ".NET solutions and projects (*.slnx;*.sln;*.csproj)|*.slnx;*.sln;*.csproj|All files (*.*)|*.*",
            Title = "Open solution or project",
            CheckFileExists = true
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }));

    public Task<string?> ChooseDestinationAsync(CancellationToken cancellationToken = default) => Task.FromResult(OnUi(() =>
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose where the new solution folder will be created",
            UseDescriptionForTitle = true
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }));
}
