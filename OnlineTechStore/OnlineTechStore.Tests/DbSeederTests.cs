using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Tests.Infrastructure;

namespace OnlineTechStore.Tests;

/// <summary>
/// Automated tests for repeatable synthetic seeding and database reset (DEV-04 / OTS-24).
/// </summary>
public class DbSeederTests
{
    [Fact]
    public async Task SeedAsync_WhenDatabaseIsEmpty_CreatesCategoriesProductsCustomerAndStaff()
    {
        using var factory = new TestDbContextFactory();
        using var dbContext = factory.CreateContext();

        await DbSeeder.SeedAsync(dbContext);

        Assert.Equal(3, await dbContext.Categories.CountAsync());
        Assert.Equal(6, await dbContext.Products.CountAsync());
        Assert.Equal(1, await dbContext.Users.CountAsync(u => u.Role == UserRole.Customer));
        Assert.Equal(1, await dbContext.Users.CountAsync(u => u.Role == UserRole.Staff));
    }

    [Fact]
    public async Task SeedAsync_WhenRunMultipleTimes_DoesNotDuplicateRecords()
    {
        using var factory = new TestDbContextFactory();
        using var dbContext = factory.CreateContext();

        await DbSeeder.SeedAsync(dbContext);
        await DbSeeder.SeedAsync(dbContext);

        Assert.Equal(3, await dbContext.Categories.CountAsync());
        Assert.Equal(6, await dbContext.Products.CountAsync());
        Assert.Equal(2, await dbContext.Users.CountAsync());
    }

    [Fact]
    public async Task ResetAndSeedAsync_WhenDatabaseWasModified_RestoresInitialSyntheticState()
    {
        using var factory = new TestDbContextFactory();
        using var dbContext = factory.CreateContext();

        await DbSeeder.SeedAsync(dbContext);

        // Modify database state: mutate stock, add an extra product, and create an order
        var customer = await dbContext.Users.SingleAsync(u => u.Role == UserRole.Customer);
        var laptopCategory = await dbContext.Categories.SingleAsync(c => c.Name == "Laptops");
        var ultraBook = await dbContext.Products.SingleAsync(p => p.Name == "UltraBook Pro 14");

        ultraBook.StockQuantity = 0;
        dbContext.Products.Add(new Product
        {
            Name = "Temporary Demo Item",
            Price = 10.00m,
            StockQuantity = 99,
            CategoryId = laptopCategory.Id
        });
        dbContext.Orders.Add(new Order
        {
            CustomerId = customer.Id,
            Status = OrderStatus.Placed,
            OrderedAt = DateTime.UtcNow,
            Items = new List<OrderItem>
            {
                new() { ProductId = ultraBook.Id, Quantity = 1, UnitPrice = ultraBook.Price }
            }
        });
        await dbContext.SaveChangesAsync();

        // Act: run documented reset procedure
        await DbSeeder.ResetAndSeedAsync(dbContext);

        // Assert: clean initial synthetic seed state is restored
        Assert.Equal(0, await dbContext.Orders.CountAsync());
        Assert.Equal(0, await dbContext.OrderItems.CountAsync());
        Assert.Equal(3, await dbContext.Categories.CountAsync());
        Assert.Equal(6, await dbContext.Products.CountAsync());
        Assert.Equal(2, await dbContext.Users.CountAsync());
        Assert.False(await dbContext.Products.AnyAsync(p => p.Name == "Temporary Demo Item"));

        var restoredUltraBook = await dbContext.Products.SingleAsync(p => p.Name == "UltraBook Pro 14");
        Assert.Equal(10, restoredUltraBook.StockQuantity);
    }
}
