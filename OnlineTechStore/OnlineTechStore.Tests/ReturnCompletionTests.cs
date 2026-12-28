using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.Controllers;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using Xunit.Abstractions;

namespace OnlineTechStore.Tests;

public sealed class ReturnCompletionTests(ITestOutputHelper output)
{
    private const string Queue = "/api/returns/actionable";
    private const string Original = "Customer note";
    private static readonly DateTime Submitted = new(2035, 1, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Completion = Submitted.AddHours(2);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Completion);
    }

    private sealed class Store : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"ots17-{Guid.NewGuid():N}.db");
        private readonly WebApplicationFactory<ProductsController> host = new();
        private readonly WebApplicationFactory<ProductsController> app;
        private readonly HttpClient client;
        private readonly ITestOutputHelper output;
        public int Id { get; }
        public int ItemId { get; }
        public string Staff { get; }
        public string Second { get; }
        public string Owner { get; }

        public AppDbContext Open() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False;Default Timeout=15").Options);

        public Store(ITestOutputHelper log, ReturnStatus state = ReturnStatus.Approved, int quantity = 3)
        {
            output = log;
            using var db = Open();
            db.Database.EnsureCreated();
            db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
            var buyer = new User { Name = "Alice", Role = UserRole.Customer };
            var staff = new User { Name = "Sam", Role = UserRole.Staff };
            var second = new User { Name = "Alex", Role = UserRole.Staff };
            db.Users.AddRange(buyer, staff, second);
            var order = new Order
            {
                Customer = buyer,
                Status = OrderStatus.Delivered,
                PaymentStatus = PaymentStatus.Paid,
                OrderedAt = Submitted.AddDays(-2),
                DeliveredAt = Submitted.AddDays(-1)
            };
            var item = new OrderItem
            {
                Order = order,
                Quantity = quantity,
                UnitPrice = 15m,
                Product = new Product
                {
                    Name = "Cable",
                    Price = 15m,
                    StockQuantity = 7,
                    Category = new Category { Name = "Accessories" }
                }
            };
            var row = new ReturnRequest
            {
                OrderItem = item,
                RequestedByUser = buyer,
                Status = state,
                Reason = Original,
                RequestedAt = Submitted,
                UpdatedAt = Submitted
            };
            if (state != ReturnStatus.Requested)
            {
                row.DecidedByStaff = second;
                row.DecidedAt = Submitted.AddMinutes(10);
                row.UpdatedAt = row.DecidedAt.Value;
                if (state == ReturnStatus.Rejected) row.RejectionReason = "Earlier reason";
                if (state == ReturnStatus.Completed)
                {
                    row.CompletedAt = Submitted.AddMinutes(30);
                    row.UpdatedAt = row.CompletedAt.Value;
                }
            }
            db.ReturnRequests.Add(row);
            db.SaveChanges();
            Id = row.Id;
            ItemId = item.Id;
            Owner = buyer.Id.ToString();
            Staff = staff.Id.ToString();
            Second = second.Id.ToString();
            app = host.WithWebHostBuilder(web =>
            {
                web.UseEnvironment("Testing");
                web.ConfigureServices(s =>
                {
                    s.RemoveAll<AppDbContext>();
                    s.AddScoped<AppDbContext>(_ => Open());
                    s.RemoveAll<TimeProvider>();
                    s.AddSingleton<TimeProvider>(new Clock());
                });
            });
            client = app.CreateClient(new WebApplicationFactoryClientOptions
            { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        }

        public async Task<(int Code, string Body)> Send(string? caller, string path, object? data = null)
        {
            using var req = new HttpRequestMessage(data is null ? HttpMethod.Get : HttpMethod.Post, path);
            if (caller != null) req.Headers.Add(AuthConstants.UserIdHeaderName, caller);
            if (data != null) req.Content = JsonContent.Create(data);
            using var response = await client.SendAsync(req);
            var text = await response.Content.ReadAsStringAsync();
            output.WriteLine($"{req.Method} {path} HTTP={(int)response.StatusCode} {text}");
            return ((int)response.StatusCode, text);
        }

        public void Dispose()
        {
            client.Dispose();
            app.Dispose();
            host.Dispose();
            using var db = Open();
            db.Database.EnsureDeleted();
        }
    }

    private static string Route(int id) => $"/api/returns/{id}/complete";

    private (ReturnRequest Row, int Stock, int Version) Read(Store s)
    {
        using var db = s.Open();
        var row = db.ReturnRequests.AsNoTracking().Single();
        var product = db.Products.AsNoTracking().Single();
        output.WriteLine($"DB status={row.Status} eligible={row.RestockEligible} " +
            $"stock={product.StockQuantity} version={product.Version} completed={row.CompletedAt:O}");
        return (row, product.StockQuantity, product.Version);
    }

    private void CheckCompleted(Store s, bool eligible, int quantity)
    {
        var (r, stock, version) = Read(s);
        Assert.Equal(ReturnStatus.Completed, r.Status);
        Assert.Equal(eligible, r.RestockEligible);
        Assert.Equal(7 + (eligible ? quantity : 0), stock);
        Assert.Equal(eligible ? 2 : 1, version);
        Assert.Equal(Completion, r.CompletedAt);
        Assert.Equal(Completion, r.UpdatedAt);
        Assert.Equal(Submitted, r.RequestedAt);
        Assert.Equal(Submitted.AddMinutes(10), r.DecidedAt);
        Assert.Equal(int.Parse(s.Second), r.DecidedByStaffId);
        Assert.Equal(Original, r.Reason);
        Assert.Null(r.RejectionReason);
        Assert.Equal(int.Parse(s.Owner), r.RequestedByUserId);
        Assert.Equal(s.ItemId, r.OrderItemId);
        Assert.Equal(s.Id, r.Id);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 3)]
    [InlineData(false, 3)]
    public async Task CompleteOnceAndExposeResultToOwner(bool eligible, int quantity)
    {
        using var s = new Store(output, quantity: quantity);
        var initial = Read(s);
        Assert.Equal(ReturnStatus.Approved, initial.Row.Status);
        Assert.Equal(7, initial.Stock);
        var result = await s.Send(s.Staff, Route(s.Id), new { restockEligible = eligible });
        Assert.Equal(200, result.Code);
        using var doc = JsonDocument.Parse(result.Body);
        var ack = doc.RootElement;
        Assert.Equal(s.Id, ack.GetProperty("returnId").GetInt32());
        Assert.Equal("Completed", ack.GetProperty("status").GetString());
        Assert.Equal(eligible, ack.GetProperty("restockEligible").GetBoolean());
        Assert.Equal(eligible ? quantity : 0, ack.GetProperty("restoredQuantity").GetInt32());
        Assert.Equal(7 + (eligible ? quantity : 0), ack.GetProperty("stockQuantity").GetInt32());
        var stamp = ack.GetProperty("completedAt").GetDateTime();
        Assert.Equal(DateTimeKind.Utc, stamp.Kind);
        Assert.Equal(Completion, stamp);
        CheckCompleted(s, eligible, quantity);

        var repeat = await s.Send(s.Second, Route(s.Id), new { restockEligible = true });
        Assert.Equal(409, repeat.Code);
        CheckCompleted(s, eligible, quantity);
        var status = await s.Send(s.Owner, $"/api/returns/{s.Id}");
        Assert.Equal(200, status.Code);
        using var view = JsonDocument.Parse(status.Body);
        var owner = view.RootElement;
        Assert.Equal("Completed", owner.GetProperty("status").GetString());
        var updated = owner.GetProperty("updatedAt").GetDateTime();
        Assert.Equal(DateTimeKind.Utc, updated.Kind);
        Assert.Equal(Completion, updated);
        Assert.Equal(JsonValueKind.Null, owner.GetProperty("rejectionReason").ValueKind);
        var queue = await s.Send(s.Staff, Queue);
        Assert.Equal(200, queue.Code);
        using var list = JsonDocument.Parse(queue.Body);
        Assert.Equal(0, list.RootElement.GetArrayLength());
    }

    [Theory]
    [InlineData("missing", 401)]
    [InlineData("invalid", 401)]
    [InlineData("unknown", 401)]
    [InlineData("customer", 403)]
    [InlineData("zero", 400)]
    [InlineData("negative", 400)]
    [InlineData("absent", 404)]
    [InlineData("omitted", 400)]
    [InlineData("null", 400)]
    [InlineData("wrong-type", 400)]
    [InlineData("requested", 409)]
    [InlineData("rejected", 409)]
    [InlineData("completed", 409)]
    public async Task DeniedRequestsPreserveData(string scenario, int expected)
    {
        var state = scenario switch
        {
            "requested" => ReturnStatus.Requested,
            "rejected" => ReturnStatus.Rejected,
            "completed" => ReturnStatus.Completed,
            _ => ReturnStatus.Approved
        };
        using var s = new Store(output, state);
        string? caller = scenario switch
        {
            "missing" => null,
            "invalid" => "abc",
            "unknown" => "999999",
            "customer" => s.Owner,
            _ => s.Staff
        };
        object body = scenario switch
        {
            "omitted" => new { unrelated = true },
            "null" => new { restockEligible = (bool?)null },
            "wrong-type" => new { restockEligible = "yes" },
            _ => new { restockEligible = true }
        };
        var id = scenario switch { "zero" => 0, "negative" => -1, "absent" => s.Id + 100, _ => s.Id };
        var before = Read(s);
        var response = await s.Send(caller, Route(id), body);
        Assert.Equal(expected, response.Code);
        var after = Read(s);
        Assert.Equivalent(before.Row, after.Row, strict: true);
        Assert.Equal(before.Stock, after.Stock);
        Assert.Equal(before.Version, after.Version);
    }

    [Fact]
    public async Task CompetingCompletionsRestoreThreeUnitsOnlyOnce()
    {
        using var s = new Store(output);
        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<int> Submit(string staff)
        {
            await start.Task;
            return (await s.Send(staff, Route(s.Id), new { restockEligible = true })).Code;
        }
        var first = Submit(s.Staff);
        var second = Submit(s.Second);
        start.SetResult(true);
        var codes = await Task.WhenAll(first, second);
        Assert.Equal(new[] { 200, 409 }, codes.OrderBy(c => c).ToArray());
        CheckCompleted(s, true, 3);
    }

    [Fact]
    public async Task StockUpdateFailureRollsBackCompletion()
    {
        using var s = new Store(output);
        // Only this disposable SQLite test database is affected.
        using (var db = s.Open())
        {
            db.Database.ExecuteSqlRaw(
                "CREATE TRIGGER SkipStock BEFORE UPDATE OF StockQuantity ON Products " +
                "BEGIN SELECT RAISE(IGNORE); END;");
        }
        var before = Read(s);
        var response = await s.Send(s.Staff, Route(s.Id), new { restockEligible = true });
        Assert.Equal(409, response.Code);
        var after = Read(s);
        Assert.Equivalent(before.Row, after.Row, strict: true);
        Assert.Equal(before.Stock, after.Stock);
        Assert.Equal(before.Version, after.Version);
    }
}