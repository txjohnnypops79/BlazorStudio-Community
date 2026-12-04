using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlazorStudio.Designer;

namespace BlazorStudio.Forms;

/// <summary>Checks the signed-in user's company and permissions before reading or changing forms. User and company IDs come from the host, not form fields.</summary>
public sealed class FormService(IFormStore store, IFormActorProvider actors, IFormAuthorization authorization,
    FormSchema schema, FormActionRegistry actions, FormDataSourceRegistry sources, FormRuntimeOptions limits,
    IEnumerable<IFormSubmissionValidator> validators, FormRequestLimiter budget)
{
    async Task<FormActor> ActorAsync(CancellationToken ct)
    {
        var actor = await actors.GetActorAsync(ct);
        if (actor is null || !DesignerDefinitionValidator.IsToken(actor.TenantId) || actor.UserId is not { Length: > 0 and <= 200 } || actor.UserId.Any(char.IsControl)) throw new FormAccessException();
        budget.Check(actor);
        return actor;
    }
    async Task CheckAsync(FormActor actor, FormOperation operation, StoredForm? form, CancellationToken ct)
    {
        if (form is not null && form.TenantId != actor.TenantId || !await authorization.IsAllowedAsync(actor, operation, form, ct)) throw new FormAccessException();
    }
    async Task<StoredForm> OwnedAsync(FormActor actor, Guid id, FormOperation operation, CancellationToken ct)
    {
        var form = await store.GetAsync(actor.TenantId, id, ct) ?? throw new FormAccessException();
        await CheckAsync(actor, operation, form, ct); return form;
    }
    public async Task<LoadedForm> LoadDraftAsync(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct); var form = await OwnedAsync(actor, id, FormOperation.ReadDraft, ct);
        var definition = ReadRevision(form, form.Current.Number); schema.Ensure(definition);
        return new(definition, form.Token, await ChoicesAsync(actor, definition, ct), form.PublishedRevision);
    }
    public async Task<IReadOnlyList<FormRevision>> LoadHistoryAsync(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct); var form = await OwnedAsync(actor, id, FormOperation.ReadDraft, ct);
        return form.Versions.ToArray();
    }
    public async Task<LoadedForm> LoadPublishedAsync(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct); var form = await OwnedAsync(actor, id, FormOperation.Use, ct);
        return await PublishedAsync(actor, form, ct);
    }
    async Task<LoadedForm> PublishedAsync(FormActor actor, StoredForm form, CancellationToken ct)
    {
        if (form.PublishedRevision is not { } revision) throw new FormAccessException();
        var definition = ReadRevision(form, revision);
        if (definition.State != FormState.Published) throw new FormAccessException();
        schema.Ensure(definition);
        return new(definition, form.Token, await ChoicesAsync(actor, definition, ct), form.PublishedRevision);
    }
    static FormDefinition ReadRevision(StoredForm form, int revision)
    {
        var entry = form.Versions.SingleOrDefault(v => v.Number == revision) ?? throw new FormAccessException();
        var definition = FormDefinition.FromJson(entry.DefinitionJson);
        if (definition.Id != form.Id || definition.Revision != entry.Number || definition.State != entry.State) throw new FormAccessException();
        return definition;
    }
    public async Task<StoredForm> SaveDraftAsync(FormDefinition definition, string? expectedToken, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct); var current = await store.GetAsync(actor.TenantId, definition.Id, ct);
        await CheckAsync(actor, FormOperation.Design, current, ct);
        if (current?.Token != expectedToken) throw new FormConflictException();
        schema.Ensure(definition);
        // Saving always creates a draft. The server chooses the revision, author and timestamps;
        // changing those values in the browser must not grant publishing permission.
        var owned = definition.Clone(); owned.State = FormState.Draft; owned.Revision = (current?.Current.Number ?? 0) + 1;
        schema.Ensure(owned); return await WriteRevisionAsync(actor, current, owned, false, ct);
    }
    public async Task<StoredForm> PublishAsync(Guid id, string expectedToken, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct); var form = await OwnedAsync(actor, id, FormOperation.Publish, ct);
        if (form.Token != expectedToken) throw new FormConflictException();
        var definition = ReadRevision(form, form.Current.Number);
        if (definition.State != FormState.Draft) throw new FormConflictException();
        schema.Ensure(definition);
        // Check the host's dropdown data before publishing, so missing configuration is caught here.
        var choices = await ChoicesAsync(actor, definition, ct);
        var defaultIssues = FormValidation.Validate(definition, FormValidation.Defaults(definition), choices, false);
        if (defaultIssues.Count > 0) throw new FormValidationException(defaultIssues);
        definition.Revision++; definition.State = FormState.Published;
        return await WriteRevisionAsync(actor, form, definition, true, ct);
    }
    async Task<StoredForm> WriteRevisionAsync(FormActor actor, StoredForm? previous, FormDefinition definition, bool publish, CancellationToken ct)
    {
        if ((previous?.Versions.Count ?? 0) >= Math.Min(limits.MaxVersions, 32)) throw new InvalidDataException("The revision limit was reached; archive this form through an approved administrative workflow.");
        var now = DateTimeOffset.UtcNow;
        var versions = (previous?.Versions ?? []).Append(new FormRevision(definition.Revision, definition.State, definition.ToJson(), actor.UserId, now)).ToArray();
        var result = new StoredForm(actor.TenantId, definition.Id, previous?.OwnerId ?? actor.UserId, Guid.NewGuid().ToString("N"), publish ? definition.Revision : previous?.PublishedRevision, versions,
            previous?.CreatedBy ?? actor.UserId, previous?.CreatedAt ?? now, actor.UserId, now);
        await store.WriteAsync(result, previous?.Token, ct); return result;
    }
    async Task<IReadOnlyDictionary<string, IReadOnlyList<FormOption>>> ChoicesAsync(FormActor actor, FormDefinition definition, CancellationToken ct)
    {
        var values = new Dictionary<string, IReadOnlyList<FormOption>>(StringComparer.Ordinal);
        foreach (var field in definition.Fields.Where(f => f.Type is FormFieldType.Choice or FormFieldType.TextCollection))
            values[field.Key] = field.DataSourceId is { } source ? await sources.LoadAsync(source, new(actor, definition.Id, field.Key), ct) : field.Options.ToArray();
        return values;
    }
    public async Task<FormResponse> LoadOwnResponseAsync(Guid formId, Guid responseId, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct); await OwnedAsync(actor, formId, FormOperation.ReadOwnResponse, ct);
        var response = await store.GetResponseAsync(actor.TenantId, responseId, ct);
        if (response is null || response.TenantId != actor.TenantId || response.FormId != formId || response.UserId != actor.UserId) throw new FormAccessException();
        return response;
    }
    public async Task<IReadOnlyList<FormIssue>> ValidateAsync(Guid formId, int revision, FormInput input, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct); var form = await OwnedAsync(actor, formId, FormOperation.Use, ct);
        var loaded = await PublishedAsync(actor, form, ct); if (loaded.Definition.Revision != revision) throw new FormConflictException();
        var owned = CheckedInput(input);
        return await ValidateInputAsync(actor, loaded, owned, true, ct);
    }
    public async Task<FormActionResult> ExecuteAsync(Guid formId, int revision, string actionId, FormInput input,
        Guid responseId, string? expectedResponseToken = null, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct); var form = await OwnedAsync(actor, formId, FormOperation.Use, ct);
        var loaded = await PublishedAsync(actor, form, ct);
        if (loaded.Definition.Revision != revision) throw new FormConflictException();
        var action = actions.Find(actionId);
        if (action is null || !loaded.Definition.Actions.Contains(actionId, StringComparer.Ordinal)) throw new FormAccessException();
        if (action.Kind == FormActionKind.Cancel) return new("Values cleared.");
        if (action.Kind == FormActionKind.NavigateToApprovedRoute) return new("Navigation approved.", ApprovedRoute: action.ApprovedRoute);
        await CheckAsync(actor, action.Kind == FormActionKind.SubmitForm ? FormOperation.Submit : FormOperation.SaveResponseDraft, form, ct);
        if (responseId == Guid.Empty) throw new InvalidDataException("Supply a response identifier.");
        var owned = CheckedInput(input);
        var issues = await ValidateInputAsync(actor, loaded, owned, action.Kind == FormActionKind.SubmitForm, ct);
        if (issues.Count > 0) throw new FormValidationException(issues);
        var data = FormJson.Write(new FormInput(owned.Values.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value)));
        var now = DateTimeOffset.UtcNow;
        var response = new FormResponse(actor.TenantId, responseId, formId, revision, actor.UserId, action.Kind == FormActionKind.SubmitForm ? ResponseState.Submitted : ResponseState.Draft,
            Guid.NewGuid().ToString("N"), data, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data))), now, now);
        var saved = await store.WriteResponseAsync(response, expectedResponseToken, ct);
        return new(action.Kind == FormActionKind.SubmitForm ? "Submitted successfully." : "Your response draft was saved.", saved);
    }
    static FormInput CheckedInput(FormInput input)
    {
        if (input.Values is null || input.Values.Count > 80 || Encoding.UTF8.GetByteCount(FormJson.Write(input)) > FormJson.MaxInputBytes) throw new FormValidationException([new("input-limit", "The submission is too large.")]);
        return input.Clone();
    }
    async Task<IReadOnlyList<FormIssue>> ValidateInputAsync(FormActor actor, LoadedForm form, FormInput input, bool complete, CancellationToken ct)
    {
        var issues = FormValidation.Validate(form.Definition, input, form.Choices, complete).ToList();
        if (complete && issues.Count == 0)
            foreach (var validator in validators) issues.AddRange(await validator.ValidateAsync(actor, form.Definition.Clone(), input.Clone(), ct));
        return issues;
    }
}
