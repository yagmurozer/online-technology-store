using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Models;

namespace OnlineTechStore.Api.Data;

/// <summary>
/// Entity Framework Core database context defining the MVP tables and relational constraints.
/// Targets SQL Server in local/production environments and SQLite in-memory during automated tests.
/// </summary>
public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<ReturnRequest> ReturnRequests => Set<ReturnRequest>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Category>(entity =>
        {
            // Prevent duplicate category names in the catalogue
            entity.HasIndex(c => c.Name).IsUnique();
        });

        modelBuilder.Entity<Product>(entity =>
        {
            // Fixed precision for monetary values to avoid rounding/truncation warnings in SQL Server
            entity.Property(p => p.Price).HasPrecision(18, 2);

            // Existing and newly created products are active by default.
            entity.Property(p => p.IsActive)
                .HasDefaultValue(true);

            // Optimistic concurrency token used to prevent overselling on simultaneous orders (SR-02 / OTS-13)
            entity.Property(p => p.Version).IsConcurrencyToken();

            // Restrict delete so removing a category cannot cascade-delete historical products
            entity.HasOne(p => p.Category)
                  .WithMany(c => c.Products)
                  .HasForeignKey(p => p.CategoryId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Order>(entity =>
        {
            // Restrict delete to preserve order history and avoid multiple cascade paths in SQL Server
            entity.HasOne(o => o.Customer)
                  .WithMany()
                  .HasForeignKey(o => o.CustomerId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OrderItem>(entity =>
        {
            entity.Property(oi => oi.UnitPrice).HasPrecision(18, 2);

            // Order items belong exclusively to an order and are removed if the parent order is deleted
            entity.HasOne(oi => oi.Order)
                  .WithMany(o => o.Items)
                  .HasForeignKey(oi => oi.OrderId)
                  .OnDelete(DeleteBehavior.Cascade);

            // Prevent deleting a product that is referenced by existing order items
            entity.HasOne(oi => oi.Product)
                  .WithMany()
                  .HasForeignKey(oi => oi.ProductId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ReturnRequest>(entity =>
        {
            // Enforce at most one return request per order item at the database level (OTS-15)
            entity.HasIndex(r => r.OrderItemId).IsUnique();

            entity.HasOne(r => r.OrderItem)
                  .WithOne(oi => oi.ReturnRequest)
                  .HasForeignKey<ReturnRequest>(r => r.OrderItemId)
                  .OnDelete(DeleteBehavior.Restrict);

            // Restrict delete on both User references to prevent SQL Server multiple cascade paths errors
            entity.HasOne(r => r.RequestedByUser)
                  .WithMany()
                  .HasForeignKey(r => r.RequestedByUserId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(r => r.DecidedByStaff)
                  .WithMany()
                  .HasForeignKey(r => r.DecidedByStaffId)
                  .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
