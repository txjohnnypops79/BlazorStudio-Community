using Photino.NET;

namespace BlazorStudio.Photino;

/// <summary>Where Blazor Studio keeps its own files on each operating system.</summary>
internal static class AppFolders
{
    /// <summary>
    /// The per-user settings folder.
    /// Windows: C:\Users\you\AppData\Local\BlazorStudio
    /// Mac:     /Users/you/Library/Application Support/BlazorStudio
    /// Linux:   /home/you/.local/share/BlazorStudio
    /// </summary>
    public static string AppData { get; } = FindAppDataFolder();

    private static string FindAppDataFolder()
    {
        if (OperatingSystem.IsMacOS())
        {
            // .NET's LocalApplicationData points somewhere unusual on Mac, so we use the Mac standard folder.
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "BlazorStudio");
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "BlazorStudio");
    }
}

/// <summary>
/// Holds the Photino window once it exists.
/// Services are created before the window, so they keep this holder and read the window later.
/// </summary>
internal sealed class StudioWindowHolder
{
    public PhotinoWindow? Window { get; set; }

    /// <summary>The window, or a clear error if something asks for it too early.</summary>
    public PhotinoWindow Get()
    {
        if (Window is null)
        {
            throw new InvalidOperationException("The Studio window is not open yet.");
        }

        return Window;
    }
}
