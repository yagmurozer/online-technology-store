using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.DTOs;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;

namespace OnlineTechStore.Api.Services;

public sealed class OrderService : IOrderService
{
    private readonly AppDbContext _dbContext;

    public OrderService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<PlaceOrderResult> PlaceOrderAsync(
        PlaceOrderRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || request.Items is null || request.Items.Count == 0)
        {
            return PlaceOrderResult.Fail("Order must contain at least one item.");
        }

        foreach (var item in request.Items)
        {
            if (item.Quantity <= 0)
            {
                return PlaceOrderResult.Fail("Order quantity must be greater than zero.");
            }
        }

        var requestedQuantitiesByProduct = request.Items
            .GroupBy(i => i.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        var productIds = requestedQuantitiesByProduct.Keys.ToList();
        var products = await _dbContext.Products
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        foreach (var (productId, totalQuantity) in requestedQuantitiesByProduct)
        {
            if (!products.TryGetValue(productId, out var product))
            {
                return PlaceOrderResult.Fail($"Product with ID {productId} was not found.");
            }

            if (totalQuantity > product.StockQuantity)
            {
                return PlaceOrderResult.Fail(
                    $"Insufficient stock for product '{product.Name}'. Available: {product.StockQuantity}, requested: {totalQuantity}.");
            }
        }

        var order = new Order
        {
            CustomerId = request.CustomerId,
            Status = OrderStatus.Placed,
            OrderedAt = DateTime.UtcNow
        };

        foreach (var (productId, totalQuantity) in requestedQuantitiesByProduct)
        {
            var product = products[productId];
            product.StockQuantity -= totalQuantity;
            product.Version += 1;

            order.Items.Add(new OrderItem
            {
                ProductId = product.Id,
                Quantity = totalQuantity,
                UnitPrice = product.Price
            });
        }

        _dbContext.Orders.Add(order);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return PlaceOrderResult.Ok(order.Id);
    }
}




