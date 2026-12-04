namespace BlazorStudio.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main() => DesktopStudioHost.Run("Blazor Studio Community", "BlazorStudio");
}
