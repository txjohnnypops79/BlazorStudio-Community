using BlazorStudio.Core.Services;
using Microsoft.JSInterop;

namespace BlazorStudio.Core;

public partial class WorkspacePane
{
    bool stylesOpen, stylesBusy;
    string stylePath = "", styleError = "";
    sealed record SavedStyles(string[] Paths, string? Error);
    string StylesKey(SourceDocument page) => Solution.RootDirectory + "|" + page.Snapshot.Path;

    async Task RestoreStylesAsync(SourceDocument page)
    {
        if (page.StylesRestored) return;
        page.StylesRestored = true;
        try
        {
            await using var storage = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/BlazorStudio.Core/designer-preferences.js");
            var saved = await storage.InvokeAsync<SavedStyles>("readStyles", StylesKey(page));
            page.StyleNotice = saved.Error ?? "";
            var project = NativeDesignAssets.ProjectFor(Solution, page.Snapshot.Path);
            if (project is null) return;
            foreach (var relative in saved.Paths.Take(32))
            {
                try
                {
                    var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project.Path)!, relative));
                    if (!path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)) continue;
                    await Workspace.OpenDocumentAsync(Solution, path, lifetime.Token);
                    if (!page.Styles.AdditionalFiles.Contains(path, StringComparer.OrdinalIgnoreCase)) page.Styles.AdditionalFiles.Add(path);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { page.StyleNotice = "A saved stylesheet is missing or unavailable. Select it again under Styles."; }
            }
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        { page.StyleNotice = "Browser storage is unavailable. Stylesheet choices will last for this tab only."; }
    }

    async Task RememberStylesAsync(SourceDocument page)
    {
        try
        {
            var project = NativeDesignAssets.ProjectFor(Solution, page.Snapshot.Path);
            if (project is null) return;
            var paths = page.Styles.AdditionalFiles.Select(path => Path.GetRelativePath(Path.GetDirectoryName(project.Path)!, path)).ToArray();
            await using var storage = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/BlazorStudio.Core/designer-preferences.js");
            page.StyleNotice = await storage.InvokeAsync<string?>("writeStyles", StylesKey(page), paths) ?? "";
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        { page.StyleNotice = "Stylesheet choices work in this tab but could not be saved in browser storage."; }
    }
    IEnumerable<WorkspaceNode> StyleFiles => Solution.Projects.SelectMany(p => NativeRazorFiles.Flatten(p.Children))
        .Where(n => !n.IsDirectory && n.Path.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
        .DistinctBy(n => n.Path, StringComparer.OrdinalIgnoreCase).OrderBy(n => n.Path);

    string StyleDisplayPath(string path)
    {
        var project = NativeDesignAssets.ProjectFor(Solution, path);
        return project is null ? path : project.Name + " / " + Path.GetRelativePath(Path.GetDirectoryName(project.Path)!, path);
    }

    async Task UpdateStylesAsync(string? remove = null, bool refresh = false)
    {
        if (Active is not { } active || stylesBusy) return;
        stylesBusy = true; styleError = "";
        try
        {
            if (remove is not null) active.Styles.AdditionalFiles.Remove(remove);
            else if (!refresh)
            {
                var project = NativeDesignAssets.ProjectFor(Solution, active.Snapshot.Path)
                    ?? throw new WorkspaceOperationException("Choose a page in an opened project.");
                var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project.Path)!, stylePath.Trim().Trim('"')));
                if (!path.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
                    throw new WorkspaceOperationException("Choose a .css file.");
                // The workspace enforces its normal solution and filesystem restrictions.
                await Workspace.OpenDocumentAsync(Solution, path, lifetime.Token);
                if (active.Styles.AdditionalFiles.Count >= 32 && !active.Styles.AdditionalFiles.Contains(path, StringComparer.OrdinalIgnoreCase))
                    throw new WorkspaceOperationException("Choose at most 32 additional stylesheets.");
                // Apply means "use this last", including when it was selected before.
                active.Styles.AdditionalFiles.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
                active.Styles.AdditionalFiles.Add(path);
                stylePath = "";
            }
            await RefreshDesignViewAsync();
            if (!refresh) await RememberStylesAsync(active);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { styleError = ex.Message; }
        finally { stylesBusy = false; }
    }
}
