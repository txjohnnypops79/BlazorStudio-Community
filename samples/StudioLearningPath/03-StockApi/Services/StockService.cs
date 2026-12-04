using System.ComponentModel.DataAnnotations;
using StudioStock.Models;

namespace StudioStock.Services;

// One shared list for this classroom app. Restarting the app resets it.
public sealed class StockService
{
    private readonly object gate = new();
    private readonly List<StockItem> items = [new(1, "BOLT-001", "Steel bolt", 12)];
    private int nextId = 2;

    public Task<IReadOnlyList<StockItem>> ListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate) return Task.FromResult<IReadOnlyList<StockItem>>(items.ToArray());
    }

    public Task<StockItem> AddAsync(NewStockItem value, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Validator.ValidateObject(value, new ValidationContext(value), validateAllProperties: true);
        lock (gate)
        {
            var item = new StockItem(nextId++, value.Sku.Trim(), value.Name.Trim(), value.Quantity);
            items.Add(item);
            return Task.FromResult(item);
        }
    }
}
