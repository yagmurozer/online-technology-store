using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;

namespace OnlineTechStore.Api.Services;

public enum ReturnOutcome { Created, Missing, Forbidden, NotDelivered, OutsideWindow, Duplicate }

public sealed record ReturnResult(ReturnOutcome Outcome, int? Id = null);

public sealed record ReturnStatusDto(int ReturnId, string Status, DateTime UpdatedAt, string? RejectionReason);

public sealed class ReturnService
{
    private readonly AppDbContext db;
    private readonly TimeProvider clock;

    public ReturnService(AppDbContext db, TimeProvider clock)
    {
        this.db = db;
        this.clock = clock;
    }

    public async Task<(ReturnStatusDto? Data, bool Forbidden)> GetStatusAsync(
        int customerId, int returnId, CancellationToken ct)
    {
        var row = await db.ReturnRequests.AsNoTracking()
            .Where(r => r.Id == returnId)
            .Select(r => new
            {
                r.RequestedByUserId, r.OrderItem.Order.CustomerId, r.Status, r.UpdatedAt,
                RejectionReason = r.Status == ReturnStatus.Rejected ? r.RejectionReason : null
            })
            .SingleOrDefaultAsync(ct);
        if (row is null) return (null, false);
        if (row.RequestedByUserId != customerId || row.CustomerId != customerId)
            return (null, true);

        var utc = DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc);
        return (new ReturnStatusDto(returnId, row.Status.ToString(), utc, row.RejectionReason), false);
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
        if (await db.ReturnRequests.AnyAsync(r => r.OrderItemId == itemId, ct))
            return new(ReturnOutcome.Duplicate);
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
            UpdatedAt = now,
            Status = ReturnStatus.Requested
        };
        db.ReturnRequests.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsDuplicateReturn(ex, row))
        {
            db.Entry(row).State = EntityState.Detached;
            return new(ReturnOutcome.Duplicate);
        }
        return new(ReturnOutcome.Created, row.Id);
    }

    private static bool IsDuplicateReturn(DbUpdateException ex, ReturnRequest row)
    {
        if (!ex.Entries.Any(entry => ReferenceEquals(entry.Entity, row)))
            return false;

        if (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql)
            return (sql.Number == 2601 || sql.Number == 2627)
                && sql.Message.Contains("IX_ReturnRequests_OrderItemId",
                    StringComparison.OrdinalIgnoreCase);

        // SQLite is supplied by the test project only.
        var error = ex.InnerException;
        if (error is null ||
            error.GetType().FullName != "Microsoft.Data.Sqlite.SqliteException")
            return false;
        var code = error.GetType().GetProperty("SqliteExtendedErrorCode")?.GetValue(error);
        return code is 2067 && error.Message.Contains(
            "UNIQUE constraint failed: ReturnRequests.OrderItemId",
            StringComparison.OrdinalIgnoreCase);
    }
}