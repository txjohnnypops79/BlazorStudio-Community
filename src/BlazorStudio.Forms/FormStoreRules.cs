namespace BlazorStudio.Forms;

/// <summary>Rules shared by file and SQL storage. Call them while holding the storage lock or transaction so two requests cannot approve the same update.</summary>
public static class FormStoreRules
{
    public static void CheckWrite(StoredForm? current, StoredForm next, string? expectedToken)
    {
        // The token must match the version the editor loaded. Keep ownership and earlier revisions unchanged.
        if (current?.Token != expectedToken || next.Id == Guid.Empty || next.Token == expectedToken || next.Versions.Count is < 1 or > 32 || current is not null && (current.Id != next.Id || current.TenantId != next.TenantId || current.OwnerId != next.OwnerId || current.CreatedAt != next.CreatedAt || current.CreatedBy != next.CreatedBy || next.Current.Number != current.Current.Number + 1 || !current.Versions.SequenceEqual(next.Versions.Take(current.Versions.Count)))) throw new FormConflictException();
        if (current is null && (expectedToken is not null || next.Current.Number != 1) || next.PublishedRevision is { } published && !next.Versions.Any(v => v.Number == published && v.State == FormState.Published)) throw new FormConflictException();
    }
    public static FormResponse CheckResponse(StoredForm? form, FormResponse? current, FormResponse next, string? expectedToken)
    {
        if (form is null || form.TenantId != next.TenantId || form.Id != next.FormId || form.PublishedRevision != next.FormRevision) throw new FormConflictException();
        if (current is null) { if (expectedToken is not null) throw new FormConflictException(); return next; }
        if (current.TenantId != next.TenantId || current.FormId != next.FormId || current.UserId != next.UserId || current.FormRevision != next.FormRevision) throw new FormAccessException();
        // A submitted response cannot be edited. Retrying the same submission returns the existing result
        // instead of creating another response; this makes retries safe after a network interruption.
        if (current.State == ResponseState.Submitted)
        { if (next.State == ResponseState.Submitted && current.DataHash == next.DataHash) return current; throw new FormConflictException(); }
        if (current.Token != expectedToken) throw new FormConflictException();
        return next with { CreatedAt = current.CreatedAt };
    }
}
