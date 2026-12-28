using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.DTOs;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;

namespace OnlineTechStore.Api.Services;

/// <summary>
/// Enforces deterministic stock and quantity validation before persisting customer orders (SR-01 / OTS-12).
/// </summary>
public sealed class OrderService : IOrderService
{
    private readonly AppDbContext _dbContext;
    private readonly TimeProvider _timeProvider;

    public OrderService(
        AppDbContext dbContext,
        TimeProvider? timeProvider = null)
    {
        _dbContext = dbContext;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Retrieves purchase history belonging to the verified customer.
    /// Historical prices and inactive products remain accessible.
    /// </summary>
    public async Task<IReadOnlyList<CustomerPurchaseDto>>
        GetCustomerPurchasesAsync(
            int customerId,
            CancellationToken cancellationToken = default)
    {
        var rows = await _dbContext.OrderItems
            .AsNoTracking()
            .Where(item => item.Order.CustomerId == customerId)
            .OrderByDescending(item => item.Order.OrderedAt)
            .ThenByDescending(item => item.Id)
            .Select(item => new
            {
                item.OrderId,
                OrderItemId = item.Id,
                item.ProductId,
                ProductName = item.Product.Name,
                item.Quantity,
                item.UnitPrice,
                OrderStatus = item.Order.Status,
                item.Order.OrderedAt,
                item.Order.DeliveredAt,
                ReturnId = item.ReturnRequest == null
                    ? (int?)null
                    : item.ReturnRequest.Id
            })
            .ToListAsync(cancellationToken);

        return rows.Select(item => new CustomerPurchaseDto(
            item.OrderId,
            item.OrderItemId,
            item.ProductId,
            item.ProductName,
            item.Quantity,
            item.UnitPrice,
            item.OrderStatus.ToString(),
            DateTime.SpecifyKind(item.OrderedAt, DateTimeKind.Utc),
            item.DeliveredAt.HasValue
                ? DateTime.SpecifyKind(
                    item.DeliveredAt.Value, DateTimeKind.Utc)
                : null,
            item.ReturnId
        )).ToList();
    }
    public async Task<PlaceOrderResult> PlaceOrderAsync(
        PlaceOrderRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var inputValidationError = ValidateRequestStructure(request);
        if (inputValidationError is not null)
        {
            return PlaceOrderResult.Fail(inputValidationError);
        }

        // Aggregate duplicate product lines so split lines cannot bypass stock validation
        Dictionary<int, int> requestedByProduct;

        try
        {
            requestedByProduct = AggregateQuantitiesByProduct(request.Items);
        }
        catch (OverflowException)
        {
            return PlaceOrderResult.Fail(
                "Combined product quantity exceeds the supported limit.");
        }
        var products = await LoadProductsAsync(requestedByProduct.Keys, cancellationToken);

        var stockValidationError = ValidateStockAvailability(requestedByProduct, products);
        if (stockValidationError is not null)
        {
            return PlaceOrderResult.Fail(stockValidationError);
        }

        var order = BuildOrderAndDeductStock(request.CustomerId, requestedByProduct, products);
        _dbContext.Orders.Add(order);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return PlaceOrderResult.Ok(order.Id);
    }

    public async Task<DeliverOrderResult> DeliverOrderAsync(
        int orderId,
        CancellationToken cancellationToken = default)
    {
        if (orderId <= 0)
        {
            return DeliverOrderResult.OrderNotFound(orderId);
        }

        var deliveryTimestamp = _timeProvider.GetUtcNow().UtcDateTime;

        // Atomically transition Placed -> Delivered once so concurrent or repeat attempts never overwrite DeliveredAt (SR-06 / OTS-25)
        var updatedRows = await _dbContext.Orders
            .Where(o => o.Id == orderId && o.Status == OrderStatus.Placed && o.DeliveredAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(o => o.Status, OrderStatus.Delivered)
                    .SetProperty(o => o.DeliveredAt, deliveryTimestamp),
                cancellationToken);

        if (updatedRows == 1)
        {
            return DeliverOrderResult.Ok(
                BuildDeliveryResponse(orderId, OrderStatus.Delivered, deliveryTimestamp, alreadyDelivered: false));
        }

        var existingOrder = await _dbContext.Orders
            .AsNoTracking()
            .SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken);

        if (existingOrder is null)
        {
            return DeliverOrderResult.OrderNotFound(orderId);
        }

        if (existingOrder.Status == OrderStatus.Delivered && existingOrder.DeliveredAt.HasValue)
        {
            return DeliverOrderResult.Ok(
                BuildDeliveryResponse(
                    existingOrder.Id,
                    existingOrder.Status,
                    existingOrder.DeliveredAt.Value,
                    alreadyDelivered: true));
        }

        return DeliverOrderResult.Fail(
            $"Order with ID {orderId} cannot be marked as delivered from status '{existingOrder.Status}'.");
    }

    private static DeliverOrderResponseDto BuildDeliveryResponse(
        int orderId,
        OrderStatus status,
        DateTime deliveredAt,
        bool alreadyDelivered) =>
        new()
        {
            OrderId = orderId,
            Status = status.ToString(),
            DeliveredAt = DateTime.SpecifyKind(deliveredAt, DateTimeKind.Utc),
            AlreadyDelivered = alreadyDelivered
        };

    private static string? ValidateRequestStructure(PlaceOrderRequestDto? request)
    {
        if (request is null || request.Items is null || request.Items.Count == 0)
        {
            return "Order must contain at least one item.";
        }

        if (request.Items.Any(i => i is null))
        {
            return "Order items cannot contain null entries.";
        }

        if (request.Items.Any(i => i.Quantity <= 0))
        {
            return "Order quantity must be greater than zero.";
        }

        return null;
    }

    private static Dictionary<int, int> AggregateQuantitiesByProduct(IEnumerable<OrderItemRequestDto> items) =>
        items.GroupBy(i => i.ProductId)
             .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

    private async Task<Dictionary<int, Product>> LoadProductsAsync(
        IEnumerable<int> productIds,
        CancellationToken cancellationToken)
    {
        var ids = productIds.ToList();
        return await _dbContext.Products
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);
    }

    private static string? ValidateStockAvailability(
        Dictionary<int, int> requestedByProduct,
        Dictionary<int, Product> products)
    {
        foreach (var (productId, totalQuantity) in requestedByProduct)
        {
            if (!products.TryGetValue(productId, out var product))
            {
                return $"Product with ID {productId} was not found.";
            }

            // Inactive products cannot be purchased through direct API requests.
            if (!product.IsActive)
            {
                return $"Product '{product.Name}' is no longer available for purchase.";
            }
            if (totalQuantity > product.StockQuantity)
            {
                return $"Insufficient stock for product '{product.Name}'. Available: {product.StockQuantity}, requested: {totalQuantity}.";
            }
        }

        return null;
    }

    private Order BuildOrderAndDeductStock(
        int customerId,
        Dictionary<int, int> requestedByProduct,
        Dictionary<int, Product> products)
    {
        var order = new Order
        {
            CustomerId = customerId,
            Status = OrderStatus.Placed,
            PaymentStatus = PaymentStatus.Paid,
            OrderedAt = _timeProvider.GetUtcNow().UtcDateTime
        };

        foreach (var (productId, totalQuantity) in requestedByProduct)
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

        return order;
    }
}
