using OnlineTechStore.Api.DTOs;

namespace OnlineTechStore.Api.Services;

/// <summary>
/// Core order processing business rules (SR-01, SR-02, SR-06, UR-03, UR-04, UR-08).
/// </summary>
public interface IOrderService
{
    Task<PlaceOrderResult> PlaceOrderAsync(PlaceOrderRequestDto request, CancellationToken cancellationToken = default);
    Task<DeliverOrderResult> DeliverOrderAsync(int orderId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CustomerPurchaseDto>> GetCustomerPurchasesAsync(
    int customerId,
    CancellationToken cancellationToken = default);
}
