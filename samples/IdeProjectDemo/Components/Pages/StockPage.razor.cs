namespace PublicIdeDemo;
public partial class StockPage
{
    private string Status { get; set; } = "Ready";
    private void CheckSku() => Status = NormalizeSku(" demo-1 ");
    // Reusable application logic is developer-owned, even when its button is removed visually.
    private string NormalizeSku(string sku) => sku.Trim().ToUpperInvariant();
}
