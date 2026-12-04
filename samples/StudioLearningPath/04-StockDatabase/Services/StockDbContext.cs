using Microsoft.EntityFrameworkCore;

namespace StudioStock.Services;

public sealed class StockDbContext(DbContextOptions<StockDbContext> options) : DbContext(options)
{
    public DbSet<StockRow> Stock => Set<StockRow>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<StockRow>().ToTable("Stock", "dbo");
        model.Entity<StockRow>().Property(x => x.Sku).HasMaxLength(40).IsRequired();
        model.Entity<StockRow>().Property(x => x.Name).HasMaxLength(100).IsRequired();
    }
}

public sealed class StockRow
{
    public int Id { get; set; }
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public int Quantity { get; set; }
}
