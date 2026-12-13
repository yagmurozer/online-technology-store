using OnlineTechStore.Api.DTOs;

namespace OnlineTechStore.Api.Services;

/// <summary>
/// Core order processing business rules (SR-01, SR-02, UR-03, UR-04).
/// </summary>
public interface IOrderService
{
    Task<PlaceOrderResult> PlaceOrderAsync(PlaceOrderRequestDto request, CancellationToken cancellationToken = default);
}
