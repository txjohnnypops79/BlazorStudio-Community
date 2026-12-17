namespace BlazorStudio.Core.Runtime;

/// <summary>In-memory names for the sample login page. There are no passwords or secrets.</summary>
public static class SampleUserDirectory
{
    static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase) { "ada", "jordan" };

    public static Task<string> CheckAsync(string? name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) return Task.FromResult("Enter a username.");
        return Task.FromResult(Names.Contains(trimmed) ? "User exists." : "User not found.");
    }
}
