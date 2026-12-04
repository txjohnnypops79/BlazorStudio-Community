namespace BlazorStudio.Core.Services;

public static class ProjectFileWriter
{
    public static void Save(string target, string json)
    {
        var fullPath = Path.GetFullPath(target);
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // Finish writing first, then replace the saved project in one move.
            // A failed write should leave the last good copy available.
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream)) writer.Write(json);
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
