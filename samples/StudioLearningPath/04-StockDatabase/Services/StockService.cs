using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using StudioStock.Models;

namespace StudioStock.Services;

public sealed class StockService(IDbContextFactory<StockDbContext> contexts)
{
    public async Task<IReadOnlyList<StockItem>> ListAsync(CancellationToken ct = default)
    {
        // Each operation gets its own context. A Blazor circuit must not hold one forever.
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Stock.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new StockItem(x.Id, x.Sku, x.Name, x.Quantity)).ToListAsync(ct);
    }

    public async Task<StockItem> AddAsync(NewStockItem value, CancellationToken ct = default)
    {
        Validator.ValidateObject(value, new ValidationContext(value), validateAllProperties: true);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = new StockRow { Sku = value.Sku.Trim(), Name = value.Name.Trim(), Quantity = value.Quantity };
        db.Stock.Add(row);
        await db.SaveChangesAsync(ct);
        return new(row.Id, row.Sku, row.Name, row.Quantity);
    }
}
