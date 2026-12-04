using StudioStock.Models;

namespace StudioStock.Components.Pages;

public partial class Home
{
    private NewStockItem entry = new();
    private IReadOnlyList<StockItem> items = [];
    private string message = "";
    private string error = "";
    private bool busy;

    protected override Task OnInitializedAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        if (busy) return;
        busy = true;
        error = "";
        try { items = await Stock.ListAsync(); }
        catch (Exception ex) when (IsExpectedFailure(ex))
        { error = "Could not load stock. Check the API/database and try Reload list."; }
        finally { busy = false; }
    }

    private async Task SaveAsync()
    {
        if (busy) return;
        busy = true;
        error = "";
        try
        {
            await Stock.AddAsync(entry);
            entry = new();
            items = await Stock.ListAsync();
            message = "Item added. The list is up to date.";
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        { error = "Could not confirm the save. Reload the list before retrying."; }
        finally { busy = false; }
    }

    private static bool IsExpectedFailure(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
        or System.ComponentModel.DataAnnotations.ValidationException;
}
