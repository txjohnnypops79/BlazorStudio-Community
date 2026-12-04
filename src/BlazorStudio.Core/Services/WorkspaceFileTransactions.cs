using System.Text;
using System.Text.Json;

namespace BlazorStudio.Core.Services;

public sealed partial class DotNetWorkspaceService
{
    public async Task<IReadOnlyList<WorkspaceDocument>> ApplyFileChangesAsync(WorkspaceSolution solution, IReadOnlyList<WorkspaceFileChange> changes, CancellationToken cancellationToken = default)
    {
        if (changes.Count is < 1 or > 100) throw new WorkspaceOperationException("Choose between one and 100 files per operation.");
        await documentWrites.WaitAsync(cancellationToken);
        var staged = new List<(WorkspaceFileChange Change, string? Destination, byte[] Bytes, string? Backup, string? Temporary)>();
        var published = new List<(string Path, string Hash)>();
        var journal = Path.Combine(solution.RootDirectory, ".blazorstudio-file-transaction.json");
        bool ownsJournal = false, committed = false;
        try
        {
            WorkspacePaths.RejectLinks(journal); EnsureAllowed(journal);
            if (File.Exists(journal)) throw new WorkspaceOperationException("An interrupted file transaction needs recovery. Read .blazorstudio-file-transaction.json before changing project files.");
            var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var change in changes)
            {
                string? destination = null;
                if (change.Original is { } original)
                {
                    var path = WorkspacePaths.Document(solution, original.Path); EnsureAllowed(path);
                    if (!sources.Add(path)) throw new WorkspaceOperationException("A file was included twice.");
                    if ((await OpenDocumentAsync(solution, path, cancellationToken)).ContentHash != original.ContentHash) throw new WorkspaceDocumentConflictException("A file changed on disk. Review external edits before saving or changing files.");
                    if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) throw new WorkspaceOperationException("A selected file is read-only.");
                }
                if (change.Destination is { } target)
                {
                    destination = Path.GetFullPath(target);
                    if (Path.GetFileName(destination).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new WorkspaceOperationException("Invalid destination filename.");
                    if (!solution.Projects.Any(p => destination.StartsWith(Path.GetDirectoryName(p.Path)! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) throw new WorkspaceOperationException("New files must stay inside an opened project.");
                    WorkspacePaths.RejectLinks(destination); EnsureAllowed(destination);
                    if (!Directory.Exists(Path.GetDirectoryName(destination))) throw new WorkspaceOperationException("Choose an existing project folder.");
                    if (!EditableExtensions.Contains(Path.GetExtension(destination)) || !destinations.Add(destination)) throw new WorkspaceOperationException("Invalid or duplicate destination file.");
                    if (File.Exists(destination) && !destination.Equals(change.Original?.Path, StringComparison.OrdinalIgnoreCase)) throw new WorkspaceOperationException("A destination file already exists. Nothing was replaced.");
                }
                var encoding = change.Original is { } snapshot ? GetEncoding(snapshot.EncodingName, snapshot.HasBom) : new UTF8Encoding(false, true);
                var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(change.Text)).ToArray();
                if (bytes.Length > 4 * 1024 * 1024) throw new WorkspaceOperationException("A file exceeds the 4 MB editor limit.");
                var suffix = ".blazorstudio-" + Guid.NewGuid().ToString("N");
                staged.Add((change, destination, bytes, change.Original is null ? null : change.Original.Path + suffix + ".bak", destination is null ? null : destination + suffix + ".tmp"));
            }
            // Prepare every replacement before touching the originals. The journal records where originals
            // and temporary files belong, so an interrupted save can be investigated without guessing.
            foreach (var item in staged.Where(s => s.Temporary is not null)) await File.WriteAllBytesAsync(item.Temporary!, item.Bytes, cancellationToken);
            using (var stream = new FileStream(journal, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsJournal = true;
                await JsonSerializer.SerializeAsync(stream, staged.Select(s => new { Original = s.Change.Original?.Path, Destination = s.Destination, s.Backup, s.Temporary, OriginalHash = s.Change.Original?.ContentHash, NewHash = Hash(s.Bytes) }), new JsonSerializerOptions { WriteIndented = true }, cancellationToken);
                stream.Flush(true);
            }
            foreach (var item in staged.Where(s => s.Change.Original is not null && !s.Change.Original.Path.Equals(s.Destination, StringComparison.OrdinalIgnoreCase)))
            {
                var original = item.Change.Original!;
                if (Hash(await File.ReadAllBytesAsync(original.Path, cancellationToken)) != original.ContentHash) throw new WorkspaceDocumentConflictException("A file changed while staging. Your changes remain open.");
                File.Move(original.Path, item.Backup!);
                if (Hash(await File.ReadAllBytesAsync(item.Backup!, cancellationToken)) != original.ContentHash) throw new WorkspaceDocumentConflictException("An external edit was detected while moving a file. Recovery kept its contents.");
            }
            foreach (var item in staged.Where(s => s.Destination is not null))
            {
                if (item.Change.Original is { } original && original.Path.Equals(item.Destination, StringComparison.OrdinalIgnoreCase))
                {
                    if (Hash(await File.ReadAllBytesAsync(original.Path, cancellationToken)) != original.ContentHash) throw new WorkspaceDocumentConflictException("A file changed while staging. Your changes remain open.");
                    // Replace this file in one filesystem operation and keep its original as a backup.
                    File.Replace(item.Temporary!, original.Path, item.Backup);
                }
                else File.Move(item.Temporary!, item.Destination!); // Never replace a new destination that appeared concurrently.
                published.Add((item.Destination!, Hash(item.Bytes)));
                if (item.Change.Original is { } savedOriginal && savedOriginal.Path.Equals(item.Destination, StringComparison.OrdinalIgnoreCase) && Hash(await File.ReadAllBytesAsync(item.Backup!, cancellationToken)) != savedOriginal.ContentHash)
                    throw new WorkspaceDocumentConflictException("An external edit was captured while saving. Recovery kept its contents.");
            }
            var result = staged.Where(s => s.Destination is not null).Select(s => new WorkspaceDocument(s.Destination!, s.Change.Text, Hash(s.Bytes), s.Change.Original?.EncodingName ?? "utf-8", s.Change.Original?.HasBom ?? false)).ToArray();
            committed = true;
            foreach (var item in staged.Where(s => s.Backup is not null)) File.Delete(item.Backup!);
            File.Delete(journal);
            return result;
        }
        catch
        {
            if (committed) throw new WorkspaceOperationException("Files were saved, but backup cleanup was interrupted. Inspect the file transaction journal before the next save.");
            // Undo only files that still match what we wrote. An external editor's newer changes must survive recovery.
            var recovered = true;
            foreach (var item in published.AsEnumerable().Reverse())
            {
                if (File.Exists(item.Path) && Hash(await File.ReadAllBytesAsync(item.Path, CancellationToken.None)) == item.Hash) File.Delete(item.Path);
                else recovered = false;
            }
            foreach (var item in staged.Where(s => s.Backup is not null && File.Exists(s.Backup)))
            {
                if (!File.Exists(item.Change.Original!.Path)) File.Move(item.Backup!, item.Change.Original.Path);
                else recovered = false;
            }
            if (ownsJournal && recovered && File.Exists(journal)) File.Delete(journal);
            throw;
        }
        finally
        {
            foreach (var item in staged.Where(s => s.Temporary is not null)) { try { if (File.Exists(item.Temporary)) File.Delete(item.Temporary!); } catch (IOException) { } }
            documentWrites.Release();
        }
    }
}
