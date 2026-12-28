using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;

namespace OnlineTechStore.Api.Services;

public enum ReturnOutcome { Created, Missing, Forbidden, NotDelivered, OutsideWindow, Duplicate }

public sealed record ReturnResult(ReturnOutcome Outcome, int? Id = null);

public sealed record ReturnStatusDto(int ReturnId, string Status, DateTime UpdatedAt, string? RejectionReason);

public sealed record StaffReturnDto(int ReturnId, int OrderItemId, string ProductName,
    int Quantity, string Reason, string Status);

public enum DecisionOutcome { Saved, Invalid, Missing, Conflict }

public sealed record DecisionResult(DecisionOutcome Outcome, ReturnStatus? Status = null);

public sealed class ReturnService
{
    private readonly AppDbContext db;
    private readonly TimeProvider clock;

    public ReturnService(AppDbContext db, TimeProvider clock)
    {
        this.db = db;
        this.clock = clock;
    }

    public enum CompletionOutcome { Saved, Missing, Conflict }

    public sealed record CompletionReceipt(int ReturnId, string Status,
        bool RestockEligible, int RestoredQuantity, int StockQuantity, DateTime CompletedAt);

    public async Task<(CompletionOutcome Outcome, CompletionReceipt? Data)> CompleteAsync(
        int returnId, bool eligible, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;

        // Only one writer can claim the Approved row in this transaction.
        var claimed = await db.ReturnRequests
            .Where(r => r.Id == returnId && r.Status == ReturnStatus.Approved)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, ReturnStatus.Completed)
                .SetProperty(r => r.RestockEligible, eligible)
                .SetProperty(r => r.CompletedAt, (DateTime?)now)
                .SetProperty(r => r.UpdatedAt, now), ct);

        if (claimed == 0)
        {
            var exists = await db.ReturnRequests.AnyAsync(r => r.Id == returnId, ct);
            await tx.RollbackAsync(ct);
            return (exists ? CompletionOutcome.Conflict : CompletionOutcome.Missing, null);
        }

        var item = await db.ReturnRequests.AsNoTracking()
            .Where(r => r.Id == returnId)
            .Select(r => new { r.OrderItem.ProductId, r.OrderItem.Quantity })
            .SingleAsync(ct);
        var restored = eligible ? item.Quantity : 0;

        if (eligible)
        {
            // Advance the same version used by checkout to detect stale stock reads.
            var changed = await db.Products
                .Where(p => p.Id == item.ProductId &&
                            p.StockQuantity <= int.MaxValue - restored)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(p => p.StockQuantity, p => p.StockQuantity + restored)
                    .SetProperty(p => p.Version, p => p.Version + 1), ct);
            if (changed != 1)
            {
                await tx.RollbackAsync(ct);
                return (CompletionOutcome.Conflict, null);
            }
        }

        var stock = await db.Products.AsNoTracking()
            .Where(p => p.Id == item.ProductId)
            .Select(p => p.StockQuantity).SingleAsync(ct);
        await tx.CommitAsync(ct);
        return (CompletionOutcome.Saved, new CompletionReceipt(returnId,
            ReturnStatus.Completed.ToString(), eligible, restored, stock, now));
    }
    public async Task<List<StaffReturnDto>> ListActionableAsync(CancellationToken ct)
    {
        var rows = await db.ReturnRequests.AsNoTracking()
            .Where(r => r.Status == ReturnStatus.Requested || r.Status == ReturnStatus.Approved)
            .OrderBy(r => r.Id)
            .Select(r => new
            {
                r.Id,
                r.OrderItemId,
                r.OrderItem.Product.Name,
                r.OrderItem.Quantity,
                r.Reason,
                r.Status
            })
            .ToListAsync(ct);
        return rows.Select(r => new StaffReturnDto(r.Id, r.OrderItemId, r.Name,
            r.Quantity, r.Reason, r.Status.ToString())).ToList();
    }

    public async Task<DecisionResult> DecideAsync(int staffId, int returnId,
        string? decision, string? rejectionReason, CancellationToken ct)
    {
        if (returnId <= 0) return new(DecisionOutcome.Invalid);
        ReturnStatus next;
        string? reason = rejectionReason?.Trim();
        switch (decision)
        {
            case "approve" when string.IsNullOrEmpty(reason):
                next = ReturnStatus.Approved;
                reason = null;
                break;
            case "reject" when !string.IsNullOrEmpty(reason):
                next = ReturnStatus.Rejected;
                break;
            default:
                return new(DecisionOutcome.Invalid);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        // A single conditional UPDATE prevents a second writer from replacing the decision.
        var count = await db.ReturnRequests
            .Where(r => r.Id == returnId && r.Status == ReturnStatus.Requested)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, next)
                .SetProperty(r => r.DecidedByStaffId, (int?)staffId)
                .SetProperty(r => r.DecidedAt, (DateTime?)now)
                .SetProperty(r => r.UpdatedAt, now)
                .SetProperty(r => r.RejectionReason, reason), ct);

        if (count == 1) return new(DecisionOutcome.Saved, next);
        var exists = await db.ReturnRequests.AnyAsync(r => r.Id == returnId, ct);
        return new(exists ? DecisionOutcome.Conflict : DecisionOutcome.Missing);
    }

    public async Task<(ReturnStatusDto? Data, bool Forbidden)> GetStatusAsync(
        int customerId, int returnId, CancellationToken ct)
    {
        var row = await db.ReturnRequests.AsNoTracking()
            .Where(r => r.Id == returnId)
            .Select(r => new
            {
                r.RequestedByUserId,
                r.OrderItem.Order.CustomerId,
                r.Status,
                r.UpdatedAt,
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