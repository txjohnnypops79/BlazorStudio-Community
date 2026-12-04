using System.Data;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorStudio.Forms.SqlServer;

/// <summary>Filters every query by company and creates a separate DbContext for each operation. Concurrent Blazor requests never share a DbContext.</summary>
public sealed class SqlServerFormStore(IDbContextFactory<FormsDbContext> contexts) : IFormStore
{
    static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, FormJson.Options) ?? throw new InvalidDataException("Invalid stored form.");
    public async Task<StoredForm?> GetAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var row = await db.Forms.AsNoTracking().SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == formId, cancellationToken);
        return row is null ? null : Read<StoredForm>(row.Json);
    }
    public async Task WriteAsync(StoredForm form, string? expectedToken, CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var row = await db.Forms.SingleOrDefaultAsync(r => r.TenantId == form.TenantId && r.Id == form.Id, cancellationToken);
        FormStoreRules.CheckWrite(row is null ? null : Read<StoredForm>(row.Json), form, expectedToken);
        var json = FormJson.Write(form);
        if (Encoding.UTF8.GetByteCount(json) > 12 * 1024 * 1024) throw new InvalidDataException("Form history limit exceeded.");
        if (row is null) { row = new() { TenantId = form.TenantId, Id = form.Id }; db.Forms.Add(row); }
        row.OwnerId = form.OwnerId; row.Token = form.Token; row.PublishedRevision = form.PublishedRevision; row.Json = json;
        await SaveAsync(db, cancellationToken);
    }
    public async Task<FormResponse?> GetResponseAsync(string tenantId, Guid responseId, CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var row = await db.Responses.AsNoTracking().SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Id == responseId, cancellationToken);
        return row is null ? null : Read<FormResponse>(row.Json);
    }
    public async Task<FormResponse> WriteResponseAsync(FormResponse response, string? expectedToken, CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        // Keep the published version locked until this response is saved. Otherwise, a new version
        // could be published after validation, leaving the response attached to an outdated form.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var formRow = await db.Forms.AsNoTracking().SingleOrDefaultAsync(r => r.TenantId == response.TenantId && r.Id == response.FormId, cancellationToken);
        var row = await db.Responses.SingleOrDefaultAsync(r => r.TenantId == response.TenantId && r.Id == response.Id, cancellationToken);
        var saved = FormStoreRules.CheckResponse(formRow is null ? null : Read<StoredForm>(formRow.Json), row is null ? null : Read<FormResponse>(row.Json), response, expectedToken);
        if (row is null) { row = new() { TenantId = saved.TenantId, Id = saved.Id, FormId = saved.FormId, UserId = saved.UserId }; db.Responses.Add(row); }
        row.Token = saved.Token; row.Json = FormJson.Write(saved);
        await SaveAsync(db, cancellationToken); await transaction.CommitAsync(cancellationToken); return saved;
    }
    static async Task SaveAsync(FormsDbContext db, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new FormConflictException(); }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 }) { throw new FormConflictException(); }
    }
}
public static class SqlServerFormsExtensions
{
    public static IServiceCollection AddSqlServerFormStore(this IServiceCollection services, string connectionString)
    {
        services.AddDbContextFactory<FormsDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IFormStore, SqlServerFormStore>(); return services;
    }
}
