using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.DTOs;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Api.Services;
using OnlineTechStore.Tests.Infrastructure;

namespace OnlineTechStore.Tests;

/// <summary>
/// TDD test suite for SR-01 (Jira: OTS-12):
/// Rejects orders when requested quantity exceeds available stock or is non-positive,
/// leaving stock unchanged and creating no order records.
/// </summary>
public class OrderServiceInsufficientStockTddTests
{
    private static async Task<(int CustomerId, int ProductId)> SeedCustomerAndProductAsync(
        TestDbContextFactory factory,
        int initialStock)
    {
        using var setupContext = factory.CreateContext();
        var customer = new User { Name = "Alice", Role = UserRole.Customer };
        var category = new Category { Name = "Laptops" };
        var product = new Product
        {
            Name = "Gaming Laptop",
            Price = 1500.00m,
            StockQuantity = initialStock,
            Category = category
        };

        setupContext.Users.Add(customer);
        setupContext.Products.Add(product);
        await setupContext.SaveChangesAsync();

        return (customer.Id, product.Id);
    }

    [Fact]
    public async Task PlaceOrderAsync_WhenRequestedQuantityExceedsStock_RejectsOrderAndLeavesStockUnchanged()
    {
        // Given: a product with stock 2
        using var factory = new TestDbContextFactory();
        var (customerId, productId) = await SeedCustomerAndProductAsync(factory, initialStock: 2);

        using var dbContext = factory.CreateContext();
        var service = new OrderService(dbContext);

        // When: a customer orders 3 units
        var result = await service.PlaceOrderAsync(new PlaceOrderRequestDto
        {
            CustomerId = customerId,
            Items = new List<OrderItemRequestDto>
            {
                new() { ProductId = productId, Quantity = 3 }
            }


        });

        // Then: the order is rejected, stock stays 2, and no order record is created
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Null(result.OrderId);

        using var verifyContext = factory.CreateContext();
        var product = await verifyContext.Products.SingleAsync(p => p.Id == productId);
        Assert.Equal(2, product.StockQuantity);
        Assert.Equal(0, await verifyContext.Orders.CountAsync());
        Assert.Equal(0, await verifyContext.OrderItems.CountAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-5)]
    public async Task PlaceOrderAsync_WhenQuantityIsZeroOrNegative_RejectsOrderWithErrorMessage(int invalidQuantity)
    {
        // Given: a product with available stock
        using var factory = new TestDbContextFactory();
        var (customerId, productId) = await SeedCustomerAndProductAsync(factory, initialStock: 5);

        using var dbContext = factory.CreateContext();
        var service = new OrderService(dbContext);

        // When: a customer orders 0 or negative quantity
        var result = await service.PlaceOrderAsync(new PlaceOrderRequestDto
        {
            CustomerId = customerId,
            Items = new List<OrderItemRequestDto>
            {
                new() { ProductId = productId, Quantity = invalidQuantity }
            }
        });

        // Then: the request is rejected with an error message, stock stays 5, no order created
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));

        using var verifyContext = factory.CreateContext();
        var product = await verifyContext.Products.SingleAsync(p => p.Id == productId);
        Assert.Equal(5, product.StockQuantity);
        Assert.Equal(0, await verifyContext.Orders.CountAsync());
    }

    [Fact]
    public async Task PlaceOrderAsync_WhenOrderItemsListIsEmpty_RejectsOrderWithErrorMessage()
    {
        using var factory = new TestDbContextFactory();
        var (customerId, _) = await SeedCustomerAndProductAsync(factory, initialStock: 5);

        using var dbContext = factory.CreateContext();
        var service = new OrderService(dbContext);

        var result = await service.PlaceOrderAsync(new PlaceOrderRequestDto
        {
            CustomerId = customerId,
            Items = new List<OrderItemRequestDto>()
        });

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));

        using var verifyContext = factory.CreateContext();
        Assert.Equal(0, await verifyContext.Orders.CountAsync());
    }

    [Fact]
    public async Task PlaceOrderAsync_WhenCombinedDuplicateProductLinesExceedStock_RejectsOrderAndLeavesStockUnchanged()
    {
        // Given: a product with stock 2
        using var factory = new TestDbContextFactory();
        var (customerId, productId) = await SeedCustomerAndProductAsync(factory, initialStock: 2);

        using var dbContext = factory.CreateContext();
        var service = new OrderService(dbContext);

        // When: two lines for the same product request 1 + 2 = 3 units in total
        var result = await service.PlaceOrderAsync(new PlaceOrderRequestDto
        {
            CustomerId = customerId,
            Items = new List<OrderItemRequestDto>
            {
                new() { ProductId = productId, Quantity = 1 },
                new() { ProductId = productId, Quantity = 2 }
            }
        });

        // Then: combined quantity exceeds stock so order is rejected and stock stays 2
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));

        using var verifyContext = factory.CreateContext();
        var product = await verifyContext.Products.SingleAsync(p => p.Id == productId);
        Assert.Equal(2, product.StockQuantity);
        Assert.Equal(0, await verifyContext.Orders.CountAsync());
    }

}

