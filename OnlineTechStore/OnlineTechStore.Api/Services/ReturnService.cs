using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;

namespace OnlineTechStore.Api.Services;

public enum ReturnOutcome { Created, Missing, Forbidden, NotDelivered, OutsideWindow }

public sealed record ReturnResult(ReturnOutcome Outcome, int? Id = null);

public sealed class ReturnService
{
    private readonly AppDbContext db;
    private readonly TimeProvider clock;

    public ReturnService(AppDbContext db, TimeProvider clock)
    {
        this.db = db;
        this.clock = clock;
    }

    public async Task<ReturnResult> RequestAsync(
        int customerId, int itemId, string reason, CancellationToken ct)
    {
        var item = await db.OrderItems
            .Include(i => i.Order)
            .Include(i => i.Product).ThenInclude(p => p.Category)
            .SingleOrDefaultAsync(i => i.Id == itemId, ct);
        if (item is null) return new(ReturnOutcome.Missing);
        var order = item.Order;
        if (order.CustomerId != customerId) return new(ReturnOutcome.Forbidden);
        if (order.Status != OrderStatus.Delivered ||
            order.DeliveredAt is not DateTime deliveredAt)
            return new(ReturnOutcome.NotDelivered);

        // Stored delivery timestamps represent UTC, even when Kind is unspecified.
        var now = clock.GetUtcNow().UtcDateTime;
        var start = DateTime.SpecifyKind(deliveredAt, DateTimeKind.Utc);
        var days = item.Product.Category.Name == "Accessories" ? 7 : 14;
        if (now < start || now - start > TimeSpan.FromDays(days))
            return new(ReturnOutcome.OutsideWindow);

        var row = new ReturnRequest
        {
            OrderItemId = itemId,
            RequestedByUserId = customerId,
            Reason = reason.Trim(),
            RequestedAt = now,
            Status = ReturnStatus.Requested
        };
        db.ReturnRequests.Add(row);
        await db.SaveChangesAsync(ct);
        return new(ReturnOutcome.Created, row.Id);
    }
}