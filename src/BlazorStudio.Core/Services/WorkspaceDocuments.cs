using System.Security.Cryptography;
using System.Text;

namespace BlazorStudio.Core.Services;

public sealed class WorkspaceDocumentConflictException(string message) : IOException(message);

public sealed partial class DotNetWorkspaceService
{
    private readonly SemaphoreSlim documentWrites = new(1, 1);
    private static readonly HashSet<string> EditableExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".cs", ".razor", ".xaml", ".css", ".scss", ".js", ".ts", ".json", ".xml", ".csproj", ".sln", ".slnx", ".props", ".targets", ".config", ".html", ".cshtml", ".md", ".txt", ".yml", ".yaml", ".sql", ".resx", ".svg", ".gitignore", ".editorconfig" };

    public async Task<WorkspaceDocument> OpenDocumentAsync(WorkspaceSolution solution, string path, CancellationToken cancellationToken = default)
    {
        var fullPath = WorkspacePaths.Document(solution, path);
        EnsureAllowed(fullPath);
        if (!EditableExtensions.Contains(Path.GetExtension(fullPath)) && !EditableExtensions.Contains(Path.GetFileName(fullPath)))
            throw new WorkspaceOperationException("This file type is not supported by the source editor.");
        if (new FileInfo(fullPath).Length > 4 * 1024 * 1024)
            throw new WorkspaceOperationException("Files larger than 4 MB are not opened in the editor.");
        var bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken);
        var (encoding, bom) = DetectEncoding(bytes);
        try
        {
            var text = encoding.GetString(bytes, bom ? encoding.GetPreamble().Length : 0, bytes.Length - (bom ? encoding.GetPreamble().Length : 0));
            if (text.Contains('\0')) throw new WorkspaceOperationException("This looks like a binary file. It was not opened as editable text.");
            return new(fullPath, text, Hash(bytes), encoding.WebName, bom);
        }
        catch (DecoderFallbackException ex) { throw new WorkspaceOperationException("The file's text encoding is unsupported. Convert a copy to UTF-8 before editing it here.", inner: ex); }
    }

    public async Task<byte[]> ReadDesignAssetAsync(WorkspaceSolution solution, string path, CancellationToken cancellationToken = default)
    {
        var fullPath = WorkspacePaths.Document(solution, path);
        EnsureAllowed(fullPath);
        if (NativeDesignAssets.MediaType(fullPath) is null)
            throw new WorkspaceOperationException("Choose an image or font file supported by Design.");
        // Read a bounded buffer, including when another process grows the file during the read.
        const int limit = 4 * 1024 * 1024;
        await using var stream = File.OpenRead(fullPath);
        if (stream.Length > limit) throw new WorkspaceOperationException("Design assets must be 4 MB or smaller.");
        var bytes = new byte[limit + 1];
        var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken);
        if (length > limit) throw new WorkspaceOperationException("Design assets must be 4 MB or smaller.");
        return bytes[..length];
    }

    public async Task<WorkspaceDocument> SaveDocumentAsync(WorkspaceSolution solution, WorkspaceDocument original, string text, CancellationToken cancellationToken = default)
    {
        var path = WorkspacePaths.Document(solution, original.Path);
        EnsureAllowed(path);
        if (File.Exists(Path.Combine(solution.RootDirectory, ".blazorstudio-file-transaction.json")))
            throw new WorkspaceOperationException("An interrupted project file transaction needs recovery before saving. Your source edits remain open.");
        var current = await OpenDocumentAsync(solution, path, cancellationToken);
        if (current.Text == text) return current;

        // Use the same lock, backup and recovery checks as a multi-file save. A last-moment edit
        // from another editor must be preserved, even if it happens after our initial hash check.
        var saved = await ApplyFileChangesAsync(solution, [new(original, path, text)], cancellationToken);
        return saved.Single();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static (Encoding Encoding, bool Bom) DetectEncoding(byte[] bytes)
    {
        foreach (var encoding in new Encoding[] { new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true), new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true) })
            if (bytes.AsSpan().StartsWith(encoding.GetPreamble())) return (encoding, true);
        return (new UTF8Encoding(false, true), false);
    }
    private static Encoding GetEncoding(string name, bool bom) => name switch
    {
        "utf-8" => new UTF8Encoding(bom, true), "utf-16" => new UnicodeEncoding(false, bom, true),
        "utf-16BE" => new UnicodeEncoding(true, bom, true), "utf-32" => new UTF32Encoding(false, bom, true),
        "utf-32BE" => new UTF32Encoding(true, bom, true), _ => throw new WorkspaceOperationException("Unsupported text encoding.")
    };
}

public static class WorkspacePaths
{
    public static string Document(WorkspaceSolution solution, string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new WorkspaceOperationException("The file no longer exists on disk.");
        var roots = solution.Projects.Select(p => Path.GetDirectoryName(p.Path)!).Append(solution.RootDirectory);
        if (!roots.Any(root => full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new WorkspaceOperationException("Choose a file inside this solution or one of its projects.");
        RejectLinks(full);
        return full;
    }

    public static void RejectLinks(string path)
    {
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new WorkspaceOperationException("Symbolic links and junctions are not supported in editable workspaces.");
    }

    public static string Project(WorkspaceSolution solution, string path)
    {
        var full = Path.GetFullPath(path);
        if (!solution.Projects.Any(p => p.Path.Equals(full, StringComparison.OrdinalIgnoreCase)))
            throw new WorkspaceOperationException("Select a project from the opened solution.");
        RejectLinks(full);
        return full;
    }
}
