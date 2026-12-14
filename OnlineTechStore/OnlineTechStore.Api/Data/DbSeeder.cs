using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;

namespace OnlineTechStore.Api.Data;

/// <summary>
/// Provides repeatable synthetic seed data and a deterministic reset procedure
/// for local demos and automated testing (DEV-04 / OTS-24).
/// </summary>
public static class DbSeeder
{
    public const string DefaultCustomerName = "Alice Customer";
    public const string DefaultStaffName = "Sam Staff";

    /// <summary>
    /// Seeds synthetic users, categories, and products without duplicating existing records on rerun.
    /// </summary>
    public static async Task SeedAsync(AppDbContext dbContext, CancellationToken cancellationToken = default)
    {
        await SeedUsersAsync(dbContext, cancellationToken);
        var categories = await SeedCategoriesAsync(dbContext, cancellationToken);
        await SeedProductsAsync(dbContext, categories, cancellationToken);
    }

    /// <summary>
    /// Clears all operational and catalogue data in foreign-key safe order,
    /// then re-applies the initial synthetic seed dataset.
    /// </summary>
    public static async Task ResetAndSeedAsync(AppDbContext dbContext, CancellationToken cancellationToken = default)
    {
        // Delete child tables before parent tables to satisfy Restrict/Cascade FK constraints
        dbContext.ReturnRequests.RemoveRange(await dbContext.ReturnRequests.ToListAsync(cancellationToken));
        dbContext.OrderItems.RemoveRange(await dbContext.OrderItems.ToListAsync(cancellationToken));
        dbContext.Orders.RemoveRange(await dbContext.Orders.ToListAsync(cancellationToken));
        dbContext.Products.RemoveRange(await dbContext.Products.ToListAsync(cancellationToken));
        dbContext.Categories.RemoveRange(await dbContext.Categories.ToListAsync(cancellationToken));
        dbContext.Users.RemoveRange(await dbContext.Users.ToListAsync(cancellationToken));

        await dbContext.SaveChangesAsync(cancellationToken);

        await SeedAsync(dbContext, cancellationToken);
    }

    private static async Task SeedUsersAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        var existingNames = await dbContext.Users
            .Select(u => u.Name)
            .ToListAsync(cancellationToken);

        var usersToAdd = new List<User>();

        if (!existingNames.Contains(DefaultCustomerName))
        {
            usersToAdd.Add(new User { Name = DefaultCustomerName, Role = UserRole.Customer });
        }

        if (!existingNames.Contains(DefaultStaffName))
        {
            usersToAdd.Add(new User { Name = DefaultStaffName, Role = UserRole.Staff });
        }

        if (usersToAdd.Count > 0)
        {
            dbContext.Users.AddRange(usersToAdd);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private static async Task<Dictionary<string, Category>> SeedCategoriesAsync(
        AppDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var requiredNames = new[] { "Laptops", "Smartphones", "Accessories" };
        var existingCategories = await dbContext.Categories.ToListAsync(cancellationToken);
        var existingNames = existingCategories.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var categoriesToAdd = requiredNames
            .Where(name => !existingNames.Contains(name))
            .Select(name => new Category { Name = name })
            .ToList();

        if (categoriesToAdd.Count > 0)
        {
            dbContext.Categories.AddRange(categoriesToAdd);
            await dbContext.SaveChangesAsync(cancellationToken);
            existingCategories.AddRange(categoriesToAdd);
        }

        return existingCategories.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
    }

    private static async Task SeedProductsAsync(
        AppDbContext dbContext,
        Dictionary<string, Category> categories,
        CancellationToken cancellationToken)
    {
        var existingProductNames = (await dbContext.Products
            .Select(p => p.Name)
            .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var syntheticProducts = new[]
        {
            new Product { Name = "UltraBook Pro 14", Price = 1299.99m, StockQuantity = 10, CategoryId = categories["Laptops"].Id },
            new Product { Name = "WorkStation 16", Price = 1899.00m, StockQuantity = 5, CategoryId = categories["Laptops"].Id },
            new Product { Name = "NovaPhone X", Price = 899.50m, StockQuantity = 8, CategoryId = categories["Smartphones"].Id },
            new Product { Name = "PixelLite 5G", Price = 549.00m, StockQuantity = 12, CategoryId = categories["Smartphones"].Id },
            new Product { Name = "USB-C Multiport Hub", Price = 49.99m, StockQuantity = 25, CategoryId = categories["Accessories"].Id },
            new Product { Name = "Wireless Mechanical Keyboard", Price = 119.90m, StockQuantity = 1, CategoryId = categories["Accessories"].Id }
        };

        var productsToAdd = syntheticProducts
            .Where(p => !existingProductNames.Contains(p.Name))
            .ToList();

        if (productsToAdd.Count > 0)
        {
            dbContext.Products.AddRange(productsToAdd);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }
}
