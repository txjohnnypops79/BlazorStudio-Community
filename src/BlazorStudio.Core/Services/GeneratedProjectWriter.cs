namespace BlazorStudio.Core.Services;

public static class GeneratedProjectWriter
{
    public static async Task<string> WriteBundleAsync(string destination, string folderName,
        IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folderName) || folderName is "." or ".." ||
            folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folderName.EndsWith('.') || folderName.EndsWith(' '))
            throw new InvalidOperationException("Choose a valid name for the export folder.");
        var root = Path.GetFullPath(destination);
        if (!Directory.Exists(root)) throw new InvalidOperationException("Choose an existing destination directory.");
        for (var ancestor = new DirectoryInfo(root); ancestor is not null; ancestor = ancestor.Parent)
            if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Choose a destination without symbolic links or junctions.");
        var target = Path.Combine(root, folderName);
        if (Directory.Exists(target) || File.Exists(target)) throw new InvalidOperationException("The project destination already exists. Choose a new application name.");
        var staging = Path.Combine(root, ".blazorstudio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var (relative, content) in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = Path.GetFullPath(Path.Combine(staging, relative));
                if (!path.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Invalid generated file path.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, content, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, target);
            return target;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }
}
