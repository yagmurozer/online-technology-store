using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.DTOs;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Api.Services;
using OnlineTechStore.Tests.Infrastructure;
using Xunit;

namespace OnlineTechStore.Tests;

// OTS-10: regression coverage for UR-03, SR-09 and the price snapshot in SR-11.
public sealed class OrderServiceRegressionTests
{
    private static async Task<(int Customer, int A, int B)> SeedAsync(TestDbContextFactory factory)
    {
        using var db = factory.CreateContext();
        var customer = new User { Name = "Alice", Role = UserRole.Customer };
        var category = new Category { Name = "Accessories" };
        var mouse = new Product { Name = "Mouse", Category = category, Price = 100m, StockQuantity = 5 };
        var keyboard = new Product { Name = "Keyboard", Category = category, Price = 200m, StockQuantity = 4 };
        db.Users.Add(customer);
        db.Products.AddRange(mouse, keyboard);
        await db.SaveChangesAsync();
        return (customer.Id, mouse.Id, keyboard.Id);
    }

    private static async Task<PlaceOrderResult> PlaceAsync(
        TestDbContextFactory factory, int customer, params (int Product, int Quantity)[] lines)
    {
        using var db = factory.CreateContext();
        return await new OrderService(db).PlaceOrderAsync(new PlaceOrderRequestDto
        {
            CustomerId = customer,
            Items = lines.Select(x => new OrderItemRequestDto
            { ProductId = x.Product, Quantity = x.Quantity }).ToList()
        });
    }

    private static async Task CheckOrderAsync(TestDbContextFactory factory,
        PlaceOrderResult result, int customer, params (int Product, int Quantity, int Remaining)[] expected)
    {
        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(result.OrderId);
        using var db = factory.CreateContext();
        var order = await db.Orders.SingleAsync();
        Assert.Equal(order.Id, result.OrderId.Value);
        Assert.Equal(customer, order.CustomerId);
        Assert.Equal(OrderStatus.Placed, order.Status);
        var items = await db.OrderItems.ToListAsync();
        Assert.Equal(expected.Length, items.Count);
        foreach (var line in expected)
        {
            var item = Assert.Single(items.Where(x => x.ProductId == line.Product));
            Assert.Equal(order.Id, item.OrderId);
            Assert.Equal(line.Quantity, item.Quantity);
            var product = await db.Products.SingleAsync(p => p.Id == line.Product);
            Assert.Equal(line.Remaining, product.StockQuantity);
        }
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 0)]
    public async Task SingleProduct_DeductsOrderedQuantity(int quantity, int remaining)
    {
        using var factory = new TestDbContextFactory();
        var (customer, a, _) = await SeedAsync(factory);
        var result = await PlaceAsync(factory, customer, (a, quantity));
        await CheckOrderAsync(factory, result, customer, (a, quantity, remaining));
    }

    [Fact]
    public async Task MultipleProducts_DeductsEachQuantity()
    {
        using var factory = new TestDbContextFactory();
        var (customer, a, b) = await SeedAsync(factory);
        var result = await PlaceAsync(factory, customer, (a, 2), (b, 1));
        await CheckOrderAsync(factory, result, customer, (a, 2, 3), (b, 1, 3));
    }

    [Fact]
    public async Task RepeatedLines_SaveOneCombinedQuantity()
    {
        using var factory = new TestDbContextFactory();
        var (customer, a, _) = await SeedAsync(factory);
        var result = await PlaceAsync(factory, customer, (a, 1), (a, 2));
        await CheckOrderAsync(factory, result, customer, (a, 3, 2));
    }

    [Fact]
    public async Task InsufficientSecondLine_LeavesAllStockAndOrdersUnchanged()
    {
        using var factory = new TestDbContextFactory();
        var (customer, a, b) = await SeedAsync(factory);
        var result = await PlaceAsync(factory, customer, (a, 2), (b, 5));
        Assert.False(result.Success);
        Assert.Null(result.OrderId);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        using var db = factory.CreateContext();
        Assert.Equal(5, (await db.Products.SingleAsync(p => p.Id == a)).StockQuantity);
        Assert.Equal(4, (await db.Products.SingleAsync(p => p.Id == b)).StockQuantity);
        Assert.Empty(await db.Orders.ToListAsync());
        Assert.Empty(await db.OrderItems.ToListAsync());
    }

    [Fact]
    public async Task CataloguePriceChange_PreservesOrderItemUnitPrice()
    {
        using var factory = new TestDbContextFactory();
        var (customer, a, _) = await SeedAsync(factory);
        var result = await PlaceAsync(factory, customer, (a, 2));
        await CheckOrderAsync(factory, result, customer, (a, 2, 3));
        using (var edit = factory.CreateContext())
        {
            var product = await edit.Products.SingleAsync(p => p.Id == a);
            product.Price = 120m;
            await edit.SaveChangesAsync();
        }
        using var verify = factory.CreateContext();
        Assert.Equal(120m, (await verify.Products.SingleAsync(p => p.Id == a)).Price);
        Assert.Equal(100m, (await verify.OrderItems.SingleAsync()).UnitPrice);
    }
}
