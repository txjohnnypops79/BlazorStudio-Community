namespace LoginCheck.Services;

/// <summary>Demo names only. There are no passwords or secrets.</summary>
public sealed class SampleUsers
{
    public static readonly string[] Names = ["ada", "jordan"];

    public bool Exists(string name) =>
        Names.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase);
}
