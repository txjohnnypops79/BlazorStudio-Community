using BlazorStudio.Designer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BlazorStudio.Forms;

public sealed class FormActionRegistry
{
    readonly Dictionary<string, FormActionRegistration> actions = new(StringComparer.Ordinal);
    public IReadOnlyCollection<FormActionRegistration> Actions => actions.Values;
    public FormActionRegistry Add(string id, string label, FormActionKind kind, string? approvedRoute = null)
    {
        if (!FormSchema.IsKey(id) || string.IsNullOrWhiteSpace(label) || label.Length > 120 || !Enum.IsDefined(kind) ||
            (kind == FormActionKind.NavigateToApprovedRoute ? approvedRoute is null || !DesignerDefinitionValidator.SafeUrl(approvedRoute) || !approvedRoute.StartsWith('/') || approvedRoute.StartsWith("//") : approvedRoute is not null)) throw new ArgumentException("Invalid approved action.");
        actions.Add(id, new(id, label, kind, approvedRoute)); return this;
    }
    public FormActionRegistration? Find(string id) => actions.GetValueOrDefault(id);
}
public sealed class FormDataSourceRegistry
{
    readonly Dictionary<string, Func<FormDataContext, CancellationToken, Task<IReadOnlyList<FormOption>>>> sources = new(StringComparer.Ordinal);
    public IReadOnlyCollection<string> Ids => sources.Keys;
    public FormDataSourceRegistry Add(string id, Func<FormDataContext, CancellationToken, Task<IReadOnlyList<FormOption>>> source)
    { if (!FormSchema.IsKey(id)) throw new ArgumentException("Invalid data source ID."); sources.Add(id, source); return this; }
    public bool Contains(string id) => sources.ContainsKey(id);
    public async Task<IReadOnlyList<FormOption>> LoadAsync(string id, FormDataContext context, CancellationToken cancellationToken)
    {
        if (!sources.TryGetValue(id, out var source)) throw new FormAccessException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var values = await source(context, timeout.Token).WaitAsync(timeout.Token);
        if (values is null || !FormSchema.ValidOptions(values)) throw new InvalidDataException("The approved data source returned invalid/excessive options.");
        return values.ToArray();
    }
}
public sealed class FormComponentCatalog(IDesignerComponentCatalog components, FormActionRegistry actions) : IDesignerComponentCatalog
{
    public IReadOnlyList<DesignerComponentRegistration> Components => components.Components;
    public IReadOnlyList<DesignerActionDefinition> Actions => actions.Actions.Select(a => new DesignerActionDefinition(a.Id, a.Label)).ToArray();
}
public static class FormServiceCollectionExtensions
{
    public static IServiceCollection AddBlazorForms(this IServiceCollection services, FormRuntimeOptions options,
        Action<FormActionRegistry>? actions = null, Action<FormDataSourceRegistry>? sources = null)
    {
        var actionRegistry = new FormActionRegistry().Add("SubmitForm", "Submit", FormActionKind.SubmitForm).Add("SaveDraft", "Save my draft", FormActionKind.SaveDraft).Add("Cancel", "Clear", FormActionKind.Cancel);
        actions?.Invoke(actionRegistry); var dataRegistry = new FormDataSourceRegistry(); sources?.Invoke(dataRegistry);
        services.AddSingleton(options); services.AddSingleton(actionRegistry); services.AddSingleton(dataRegistry);
        services.TryAddSingleton(TimeProvider.System); services.TryAddSingleton<FormRequestLimiter>();
        services.AddScoped<FormComponentCatalog>(); services.AddScoped<FormSchema>(); services.AddScoped<FormService>();
        services.TryAddScoped<IFormActorProvider, NoActor>(); services.TryAddScoped<IFormAuthorization, DenyActions>();
        return services;
    }
    sealed class NoActor : IFormActorProvider { public ValueTask<FormActor?> GetActorAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<FormActor?>(null); }
    sealed class DenyActions : IFormAuthorization { public ValueTask<bool> IsAllowedAsync(FormActor actor, FormOperation operation, StoredForm? form, CancellationToken cancellationToken = default) => ValueTask.FromResult(false); }
}
