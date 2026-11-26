using Microsoft.EntityFrameworkCore;

namespace Catalog.Data;

public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options)
{
    public const string Schema = "catalog";

    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Offer> Offers => Set<Offer>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.HasPostgresExtension("vector");

        // Column names are spelled out: the feed importer writes these tables with binary COPY (Feed/FeedImporter).
        modelBuilder.Entity<Category>(e =>
        {
            e.ToTable("categories");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.ParentId).HasColumnName("parent_id");
            e.Property(x => x.Name).HasColumnName("name");
            e.HasIndex(x => x.ParentId);
        });

        modelBuilder.Entity<Offer>(e =>
        {
            e.ToTable("offers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.GroupId).HasColumnName("group_id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.Vendor).HasColumnName("vendor");
            e.Property(x => x.CategoryId).HasColumnName("category_id");
            e.Property(x => x.Url).HasColumnName("url");
            e.Property(x => x.Picture).HasColumnName("picture");
            e.Property(x => x.Price).HasColumnName("price").HasColumnType("numeric(14,2)");
            e.Property(x => x.OldPrice).HasColumnName("old_price").HasColumnType("numeric(14,2)");
            e.Property(x => x.Available).HasColumnName("available");
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.SalesNotes).HasColumnName("sales_notes");
            e.Property(x => x.Params).HasColumnName("params").HasColumnType("jsonb");
            e.Property(x => x.UsersMax).HasColumnName("users_max");
            e.Property(x => x.NodesMax).HasColumnName("nodes_max");
            e.Property(x => x.TermMonths).HasColumnName("term_months");
            e.Property(x => x.LicenseType).HasColumnName("license_type");
            e.Property(x => x.OrgType).HasColumnName("org_type");
            e.Property(x => x.InRuRegistry).HasColumnName("in_ru_registry");
            e.Property(x => x.Platform).HasColumnName("platform");
            e.Property(x => x.ProductType).HasColumnName("product_type");
            e.HasIndex(x => x.GroupId);
            e.HasIndex(x => x.CategoryId);
        });
    }
}
