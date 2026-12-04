using System.ComponentModel.DataAnnotations;

namespace StudioStock.Models;

// This is the shape of one row shown on the Stock desk.
public sealed record StockItem(int Id, string Sku, string Name, int Quantity);

// The page and API use the same rules, but the API checks them again on the server.
public sealed class NewStockItem
{
    [Required, StringLength(40)] public string Sku { get; set; } = "";
    [Required, StringLength(100)] public string Name { get; set; } = "";
    [Range(0, 1000000)] public int Quantity { get; set; }
}
