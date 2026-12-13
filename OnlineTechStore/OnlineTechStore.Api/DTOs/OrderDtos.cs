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

