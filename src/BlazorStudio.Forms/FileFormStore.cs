using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BlazorStudio.Forms;

/// <summary>Stores forms in a private folder on one server. Keep this folder outside wwwroot so browsers cannot download saved data.</summary>
public sealed class FileFormStore
    : IFormStore
{
    readonly string root;
    const int MaximumBytes = 16 * 1024 * 1024;
    public FileFormStore(string directory) { root = Path.GetFullPath(directory); Directory.CreateDirectory(root); }
    sealed class TenantData
    {
        public Dictionary<Guid, StoredForm> Forms { get; set; } = [];
        public Dictionary<Guid, FormResponse> Responses { get; set; } = [];
    }
    async Task<T> AccessAsync<T>(string tenant, Func<TenantData, T> operation, bool write, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tenant) || tenant.Length > 160) throw new FormAccessException();
        // Hash the company ID so it cannot introduce slashes or other characters into a filename.
        var partition = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tenant)));
        var path = Path.Combine(root, partition + ".json");
        FileStream? gate = null; var wait = Stopwatch.StartNew();
        while (gate is null)
        {
            ct.ThrowIfCancellationRequested();
            // Only one request may update this company's file at a time, including requests from another process.
            try { gate = new FileStream(Path.Combine(root, partition + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (wait.Elapsed < TimeSpan.FromSeconds(5)) { await Task.Delay(25, ct); }
        }
        await using (gate)
        {
            if (File.Exists(path) && new FileInfo(path).Length > MaximumBytes) throw new InvalidDataException("Tenant storage limit exceeded.");
            var data = File.Exists(path) ? JsonSerializer.Deserialize<TenantData>(await File.ReadAllTextAsync(path, ct), FormJson.Options) ?? throw new InvalidDataException("Invalid form storage.") : new();
            var result = operation(data);
            if (write)
            {
                if (data.Forms.Count > 100 || data.Responses.Count > 500) throw new InvalidDataException("Reference storage quota reached.");
                var bytes = JsonSerializer.SerializeToUtf8Bytes(data, FormJson.Options);
                if (bytes.Length > MaximumBytes) throw new InvalidDataException("Tenant storage limit exceeded.");
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { await file.WriteAsync(bytes, ct); file.Flush(true); }
                    // Write a complete temporary file first. Replacing the old file avoids saving half a JSON document.
                    ct.ThrowIfCancellationRequested(); File.Move(temporary, path, true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            return result;
        }
    }
    public Task<StoredForm?> GetAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default) => AccessAsync(tenantId, data => data.Forms.GetValueOrDefault(formId), false, cancellationToken);
    public async Task WriteAsync(StoredForm form, string? expectedToken, CancellationToken cancellationToken = default) =>
        _ = await AccessAsync(form.TenantId, data => { FormStoreRules.CheckWrite(data.Forms.GetValueOrDefault(form.Id), form, expectedToken); data.Forms[form.Id] = form; return true; }, true, cancellationToken);
    public Task<FormResponse?> GetResponseAsync(string tenantId, Guid responseId, CancellationToken cancellationToken = default) => AccessAsync(tenantId, data => data.Responses.GetValueOrDefault(responseId), false, cancellationToken);
    public Task<FormResponse> WriteResponseAsync(FormResponse response, string? expectedToken, CancellationToken cancellationToken = default) => AccessAsync(response.TenantId, data =>
    {
        var saved = FormStoreRules.CheckResponse(data.Forms.GetValueOrDefault(response.FormId), data.Responses.GetValueOrDefault(response.Id), response, expectedToken);
        data.Responses[response.Id] = saved; return saved;
    }, true, cancellationToken);
}
