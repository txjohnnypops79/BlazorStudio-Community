using Microsoft.EntityFrameworkCore;

namespace BlazorStudio.Forms.SqlServer;

public sealed class FormsDbContext(DbContextOptions<FormsDbContext> options) : DbContext(options)
{
    public DbSet<StoredFormRow> Forms => Set<StoredFormRow>();
    public DbSet<FormResponseRow> Responses => Set<FormResponseRow>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<StoredFormRow>(row =>
        {
            row.ToTable("StudioForms"); row.HasKey(r => new { r.TenantId, r.Id });
            row.Property(r => r.TenantId).HasMaxLength(160).UseCollation("Latin1_General_100_BIN2"); row.Property(r => r.OwnerId).HasMaxLength(200);
            row.Property(r => r.Token).HasMaxLength(32).IsConcurrencyToken();
            row.Property(r => r.Json).IsRequired();
        });
        model.Entity<FormResponseRow>(row =>
        {
            row.ToTable("StudioFormResponses"); row.HasKey(r => new { r.TenantId, r.Id });
            row.Property(r => r.TenantId).HasMaxLength(160).UseCollation("Latin1_General_100_BIN2"); row.Property(r => r.UserId).HasMaxLength(200);
            row.Property(r => r.Token).HasMaxLength(32).IsConcurrencyToken(); row.Property(r => r.Json).IsRequired();
            row.HasIndex(r => new { r.TenantId, r.FormId, r.UserId });
            row.HasOne<StoredFormRow>().WithMany().HasForeignKey(r => new { r.TenantId, r.FormId }).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
public sealed class StoredFormRow
{
    public string TenantId { get; set; } = ""; public Guid Id { get; set; }
    public string OwnerId { get; set; } = ""; public string Token { get; set; } = "";
    public int? PublishedRevision { get; set; }
    public string Json { get; set; } = "";
}
public sealed class FormResponseRow
{
    public string TenantId { get; set; } = ""; public Guid Id { get; set; } public Guid FormId { get; set; }
    public string UserId { get; set; } = ""; public string Token { get; set; } = "";
    public string Json { get; set; } = "";
}
