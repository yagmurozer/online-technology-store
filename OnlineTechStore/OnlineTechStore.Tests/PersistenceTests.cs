using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Tests.Infrastructure;

namespace OnlineTechStore.Tests;

/// <summary>
/// Persistence integration tests verifying database schema creation, relational integrity,
/// unique return constraints, and optimistic concurrency behavior.
/// </summary>
public class PersistenceTests
{
    [Fact]
    public async Task CanPersistAndReadCategoryAndProduct()
    {
        using var factory = new TestDbContextFactory();

        // Arrange & Act: persist a category and linked product using a write context
        using (var writeContext = factory.CreateContext())
        {
            var category = new Category { Name = "Laptops" };
            var product = new Product
            {
                Name = "ThinkPad X1",
                Price = 1499.99m,
                StockQuantity = 5,
                Category = category
            };

            writeContext.Products.Add(product);
            await writeContext.SaveChangesAsync();
        }

        // Assert: query from a fresh context to confirm data was committed to the database
        using var readContext = factory.CreateContext();
        var savedProduct = await readContext.Products
            .Include(p => p.Category)
            .SingleAsync();

        Assert.Equal("ThinkPad X1", savedProduct.Name);
        Assert.Equal("Laptops", savedProduct.Category.Name);
        Assert.Equal(5, savedProduct.StockQuantity);
    }

    [Fact]
    public async Task DuplicateReturnRequestForSameOrderItem_ThrowsDbUpdateException()
    {
        using var factory = new TestDbContextFactory();
        int orderItemId;
        int customerId;

        // Arrange: create a delivered order item eligible for a return request
        using (var setupContext = factory.CreateContext())
        {
            var category = new Category { Name = "Audio" };
            var product = new Product { Name = "Headphones", Price = 199.99m, StockQuantity = 10, Category = category };
            var customer = new User { Name = "Alice", Role = UserRole.Customer };
            var order = new Order
            {
                Customer = customer,
                Status = OrderStatus.Delivered,
                OrderedAt = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
                DeliveredAt = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc)
            };
            var orderItem = new OrderItem
            {
                Order = order,
                Product = product,
                Quantity = 1,
                UnitPrice = product.Price
            };

            setupContext.OrderItems.Add(orderItem);
            await setupContext.SaveChangesAsync();

            orderItemId = orderItem.Id;
            customerId = customer.Id;
        }

        // Act: insert the first return request (should succeed)
        using var context = factory.CreateContext();
        context.ReturnRequests.Add(new ReturnRequest
        {
            OrderItemId = orderItemId,
            RequestedByUserId = customerId,
            Reason = "Defective",
            Status = ReturnStatus.Requested,
            RequestedAt = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc)
        });
        await context.SaveChangesAsync();

        // Act & Assert: a second return request for the same OrderItemId must violate the unique index
        context.ReturnRequests.Add(new ReturnRequest
        {
            OrderItemId = orderItemId,
            RequestedByUserId = customerId,
            Reason = "Second attempt",
            Status = ReturnStatus.Requested,
            RequestedAt = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc)
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task ConcurrentProductStockUpdate_ThrowsDbUpdateConcurrencyException()
    {
        using var factory = new TestDbContextFactory();
        int productId;

        // Arrange: seed a product with only 1 unit remaining in stock
        using (var setupContext = factory.CreateContext())
        {
            var category = new Category { Name = "Smartphones" };
            var product = new Product { Name = "Flagship Phone", Price = 999.00m, StockQuantity = 1, Category = category };
            setupContext.Products.Add(product);
            await setupContext.SaveChangesAsync();
            productId = product.Id;
        }

        // Simulate two concurrent requests loading the same product at Version = 1
        using var context1 = factory.CreateContext();
        using var context2 = factory.CreateContext();

        var productInContext1 = await context1.Products.SingleAsync(p => p.Id == productId);
        var productInContext2 = await context2.Products.SingleAsync(p => p.Id == productId);

        // Act: first request decrements stock and increments the concurrency token
        productInContext1.StockQuantity -= 1;
        productInContext1.Version += 1;
        await context1.SaveChangesAsync();

        // Act & Assert: second request holds a stale Version token and must fail with a concurrency exception
        productInContext2.StockQuantity -= 1;
        productInContext2.Version += 1;

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => context2.SaveChangesAsync());
    }
}
