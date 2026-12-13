using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.DTOs;

namespace OnlineTechStore.Api.Services;

public sealed class OrderService : IOrderService
{
    private readonly AppDbContext _dbContext;

    public OrderService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<PlaceOrderResult> PlaceOrderAsync(
    PlaceOrderRequestDto request,
    CancellationToken cancellationToken = default)
    {
        // RED phase stub: intentionally unimplemented until failing TDD tests are committed
        throw new NotImplementedException();
    }
}



