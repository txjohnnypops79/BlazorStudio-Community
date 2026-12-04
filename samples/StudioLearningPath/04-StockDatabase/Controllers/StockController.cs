using Microsoft.AspNetCore.Mvc;
using StudioStock.Models;
using StudioStock.Services;

namespace StudioStock.Controllers;

[ApiController]
[Route("api/stock")]
public sealed class StockController(StockService stock) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<StockItem>> List(CancellationToken ct) => stock.ListAsync(ct);

    [HttpPost]
    public async Task<ActionResult<StockItem>> Create(NewStockItem value, CancellationToken ct)
    {
        // ApiController checks the DTO annotations before this method is called.
        var saved = await stock.AddAsync(value, ct);
        return Created("/api/stock", saved);
    }
}
