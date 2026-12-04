using System.Net.Http.Json;
using StudioStock.Models;

namespace StudioStock.Services;

// The page asks this client for stock. The client talks to the controller over HTTP.
public sealed class StockApiClient(IHttpClientFactory clients)
{
    public async Task<IReadOnlyList<StockItem>> ListAsync(CancellationToken ct = default)
    {
        using var http = clients.CreateClient("StockApi");
        return await http.GetFromJsonAsync<List<StockItem>>("api/stock", ct) ?? [];
    }

    public async Task AddAsync(NewStockItem value, CancellationToken ct = default)
    {
        using var http = clients.CreateClient("StockApi");
        using var response = await http.PostAsJsonAsync("api/stock", value, ct);
        response.EnsureSuccessStatusCode();
    }
}
