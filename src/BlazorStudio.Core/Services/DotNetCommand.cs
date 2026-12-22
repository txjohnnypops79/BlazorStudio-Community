namespace BlazorStudio.Core.Services;

/// <summary>
/// Finds the dotnet command line tool.
///
/// On Windows, "dotnet" is always on the PATH, so the plain name works.
/// On a Mac, an app opened from Finder or the Dock does NOT get the PATH from your terminal,
/// so "dotnet" alone is not found. We look in the folders where the .NET installers put it instead.
/// </summary>
public static class DotNetCommand
{
    /// <summary>The full path to dotnet, or just "dotnet" when we should let the system find it.</summary>
    public static string Path { get; } = Find();

    private static string Find()
    {
        // Windows: the installer always adds dotnet to the PATH.
        if (OperatingSystem.IsWindows())
        {
            return "dotnet";
        }

        foreach (string candidate in PlacesToLook())
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        // Not found in the usual places. Fall back to the PATH and hope for the best.
        return "dotnet";
    }

    /// <summary>The usual install folders on Mac and Linux, most likely first.</summary>
    private static IEnumerable<string> PlacesToLook()
    {
        // 1. Someone set DOTNET_ROOT on purpose, so trust it first.
        string? dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrEmpty(dotnetRoot))
        {
            yield return System.IO.Path.Combine(dotnetRoot, "dotnet");
        }

        // 2. The official Microsoft installer for Mac.
        yield return "/usr/local/share/dotnet/dotnet";

        // 3. Homebrew on Apple silicon, then on Intel Macs.
        yield return "/opt/homebrew/bin/dotnet";
        yield return "/usr/local/bin/dotnet";

        // 4. The dotnet-install script, which installs into your home folder.
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return System.IO.Path.Combine(home, ".dotnet", "dotnet");

        // 5. Linux package managers.
        yield return "/usr/share/dotnet/dotnet";
        yield return "/usr/lib/dotnet/dotnet";
        yield return "/usr/bin/dotnet";
    }
}
