using BlazorStudio.Core.Services;
using Microsoft.AspNetCore.Components;

namespace BlazorStudio.Core;

public partial class WorkspacePane
{
    IWorkspaceDesigner? ActiveExtensionDesigner
    {
        get
        {
            if (Active is not { } active) return null;
            var project = Solution.Projects.OrderByDescending(p => System.IO.Path.GetDirectoryName(p.Path)!.Length).FirstOrDefault(p =>
                active.Snapshot.Path.StartsWith(System.IO.Path.GetDirectoryName(p.Path) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (project is null) return null;
            return ExtensionDesigners.FirstOrDefault(provider => provider.CanDesign(project, active.Snapshot.Path));
        }
    }

    bool CanDesignActive => Active?.Snapshot.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) == true || ActiveExtensionDesigner is not null;

    IDictionary<string, object> ExtensionParameters(SourceDocument document) => new Dictionary<string, object>
    {
        ["Context"] = new WorkspaceDesignerContext(document.Snapshot.Path, document.Text, busy,
            EventCallback.Factory.Create<WorkspaceDesignerEdit>(this, ApplyExtensionEditAsync),
            EventCallback.Factory.Create(this, SaveActiveRequestedAsync),
            EventCallback.Factory.Create(this, ShowCode),
            EventCallback.Factory.Create(this, () => HandleFileRequestAsync(new(document.Snapshot.Path, "", WorkspaceFileAction.CodeBehind))))
    };

    Task ApplyExtensionEditAsync(WorkspaceDesignerEdit edit)
    {
        var document = documents.FirstOrDefault(d => d.Snapshot.Path == edit.Path);
        if (busy || document is null || document.Text != edit.Before)
            throw new WorkspaceOperationException("Source changed before the visual edit completed. Reopen Design and try again.");
        SourceChanged(document, edit.After);
        return Task.CompletedTask;
    }
}
