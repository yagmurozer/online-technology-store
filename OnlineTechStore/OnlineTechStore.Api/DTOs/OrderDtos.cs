namespace OnlineTechStore.Api.DTOs;

/// <summary>
/// Represents a single product line requested by a customer when placing an order.
/// </summary>
public sealed class OrderItemRequestDto
{
    public int ProductId { get; set; }
    public int Quantity { get; set; }
}

/// <summary>
/// Input payload for placing a new customer order.
/// </summary>
public sealed class PlaceOrderRequestDto
{
    public int CustomerId { get; set; }
    public List<OrderItemRequestDto> Items { get; set; } = new();
}

/// <summary>
/// Deterministic result returned by OrderService for order placement validation and persistence.
/// </summary>
public sealed class PlaceOrderResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public int? OrderId { get; init; }

    public static PlaceOrderResult Ok(int orderId) =>
        new() { Success = true, OrderId = orderId };

    public static PlaceOrderResult Fail(string errorMessage) =>
        new() { Success = false, ErrorMessage = errorMessage };
}

/// <summary>
/// Response payload returned when Staff marks an order as delivered (UR-08, SR-06 / OTS-25).
/// </summary>
public sealed class DeliverOrderResponseDto
{
    public int OrderId { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime DeliveredAt { get; set; }
    public bool AlreadyDelivered { get; set; }
}

/// <summary>
/// Deterministic result returned by OrderService when marking an order as delivered.
/// </summary>
public sealed class DeliverOrderResult
{
    public bool Success { get; init; }
    public bool NotFound { get; init; }
    public string? ErrorMessage { get; init; }
    public DeliverOrderResponseDto? Delivery { get; init; }

    public static DeliverOrderResult Ok(DeliverOrderResponseDto delivery) =>
        new() { Success = true, Delivery = delivery };

    public static DeliverOrderResult OrderNotFound(int orderId) =>
        new() { Success = false, NotFound = true, ErrorMessage = $"Order with ID {orderId} was not found." };

    public static DeliverOrderResult Fail(string errorMessage) =>
        new() { Success = false, ErrorMessage = errorMessage };
}

/// <summary>
/// Customer-owned purchase information with historical pricing.
/// </summary>
public sealed record CustomerPurchaseDto(
    int OrderId,
    int OrderItemId,
    int ProductId,
    string ProductName,
    int Quantity,
    decimal UnitPrice,
    string OrderStatus,
    DateTime OrderedAt,
    DateTime? DeliveredAt,
    int? ReturnId
);

