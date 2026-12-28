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

public sealed class StaffReturnDecisionTests(ITestOutputHelper output)
{
    private const string Queue = "/api/returns/actionable";
    private const string Original = "Customer note";
    private const string Rejection = "Seal broken";
    private static readonly DateTime Submitted = new(2035, 1, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Decision = Submitted.AddHours(2);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Decision);
    }

    private sealed class Store : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"ots16-{Guid.NewGuid():N}.db");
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

        public Store(ITestOutputHelper log, ReturnStatus state = ReturnStatus.Requested)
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
                Customer = buyer, Status = OrderStatus.Delivered, PaymentStatus = PaymentStatus.Paid,
                OrderedAt = Submitted.AddDays(-2), DeliveredAt = Submitted.AddDays(-1)
            };
            var item = new OrderItem
            {
                Order = order, Quantity = 3, UnitPrice = 15m,
                Product = new Product { Name = "Cable", Price = 15m, StockQuantity = 7,
                    Category = new Category { Name = "Accessories" } }
            };
            var row = new ReturnRequest
            {
                OrderItem = item, RequestedByUser = buyer, Status = state, Reason = Original,
                RequestedAt = Submitted, UpdatedAt = Submitted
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

        public Task<(int Code, string Body)> Decide(string? caller, string? decision,
            string? reason = null, int? id = null) =>
            Send(caller, $"/api/returns/{id ?? Id}/decision", new { decision, rejectionReason = reason });

        public ReturnRequest Read()
        {
            using var db = Open();
            var r = db.ReturnRequests.AsNoTracking().Single();
            Assert.Equal(7, db.Products.Single().StockQuantity);
            Assert.Equal(Id, r.Id);
            Assert.Equal(ItemId, r.OrderItemId);
            Assert.Equal(Owner, r.RequestedByUserId.ToString());
            Assert.Equal(Original, r.Reason);
            Assert.Equal(Submitted, r.RequestedAt);
            output.WriteLine($"DB status={r.Status} staff={r.DecidedByStaffId} updated={r.UpdatedAt:O} stock=7");
            return r;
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

    private static void VerifyDecision(ReturnRequest r, ReturnStatus status, string staff)
    {
        Assert.Equal(status, r.Status);
        Assert.Equal(int.Parse(staff), r.DecidedByStaffId);
        Assert.Equal(Decision, r.DecidedAt);
        Assert.Equal(Decision, r.UpdatedAt);
        Assert.Equal(status == ReturnStatus.Rejected ? Rejection : null, r.RejectionReason);
        Assert.Null(r.CompletedAt);
        Assert.False(r.RestockEligible);
    }

    [Theory]
    [InlineData("approve", ReturnStatus.Approved)]
    [InlineData("reject", ReturnStatus.Rejected)]
    public async Task DecisionIsVisibleToOwner(string action, ReturnStatus status)
    {
        using var s = new Store(output);
        var reason = action == "reject" ? Rejection : null;
        var result = await s.Decide(s.Staff, action, reason);
        Assert.Equal(200, result.Code);
        using var ack = JsonDocument.Parse(result.Body);
        Assert.Equal(s.Id, ack.RootElement.GetProperty("returnId").GetInt32());
        Assert.Equal(status.ToString(), ack.RootElement.GetProperty("status").GetString());
        VerifyDecision(s.Read(), status, s.Staff);
        var view = await s.Send(s.Owner, $"/api/returns/{s.Id}");
        Assert.Equal(200, view.Code);
        using var doc = JsonDocument.Parse(view.Body);
        var root = doc.RootElement;
        Assert.Equal(status.ToString(), root.GetProperty("status").GetString());
        Assert.Equal(reason, root.GetProperty("rejectionReason").GetString());
        var timestamp = root.GetProperty("updatedAt").GetDateTime();
        Assert.Equal(DateTimeKind.Utc, timestamp.Kind);
        Assert.Equal(Decision, timestamp);
    }

    [Theory]
    [InlineData("missing", 401)]
    [InlineData("invalid", 401)]
    [InlineData("unknown", 401)]
    [InlineData("customer", 403)]
    public async Task BothOperationsRequireStaff(string scenario, int code)
    {
        using var s = new Store(output);
        string? caller = scenario switch
        {
            "missing" => null, "invalid" => "abc", "unknown" => "999999", _ => s.Owner
        };
        var before = s.Read();
        var list = await s.Send(caller, Queue);
        var result = await s.Decide(caller, "approve");
        Assert.Equal(code, list.Code);
        Assert.Equal(code, result.Code);
        Assert.DoesNotContain(Original, list.Body + result.Body);
        Assert.Equivalent(before, s.Read(), strict: true);
    }

    [Theory]
    [InlineData("reject", null, 1, 400)]
    [InlineData("reject", "", 1, 400)]
    [InlineData("reject", "   ", 1, 400)]
    [InlineData("complete", null, 1, 400)]
    [InlineData(null, null, 1, 400)]
    [InlineData("approve", "Unexpected reason", 1, 400)]
    [InlineData("approve", null, 0, 400)]
    [InlineData("approve", null, -1, 400)]
    [InlineData("approve", null, 999999, 404)]
    public async Task InvalidDecisionCannotChangeData(string? action, string? reason, int target, int code)
    {
        using var s = new Store(output);
        var before = s.Read();
        var response = await s.Decide(s.Staff, action, reason, target == 1 ? s.Id : target);
        Assert.Equal(code, response.Code);
        Assert.Equivalent(before, s.Read(), strict: true);
    }

    [Theory]
    [InlineData(ReturnStatus.Approved, "approve")]
    [InlineData(ReturnStatus.Approved, "reject")]
    [InlineData(ReturnStatus.Rejected, "approve")]
    [InlineData(ReturnStatus.Rejected, "reject")]
    [InlineData(ReturnStatus.Completed, "reject")]
    [InlineData(ReturnStatus.Completed, "approve")]
    public async Task CannotReplaceExistingDecision(ReturnStatus state, string action)
    {
        using var s = new Store(output, state);
        var before = s.Read();
        var result = await s.Decide(s.Staff, action, action == "reject" ? Rejection : null);
        Assert.Equal(409, result.Code);
        Assert.Equivalent(before, s.Read(), strict: true);
    }

    [Theory]
    [InlineData(ReturnStatus.Requested, true)]
    [InlineData(ReturnStatus.Approved, true)]
    [InlineData(ReturnStatus.Rejected, false)]
    [InlineData(ReturnStatus.Completed, false)]
    public async Task QueueOnlyContainsActionableReturns(ReturnStatus state, bool visible)
    {
        using var s = new Store(output, state);
        var before = s.Read();
        var response = await s.Send(s.Staff, Queue);
        Assert.Equal(200, response.Code);
        using var doc = JsonDocument.Parse(response.Body);
        var list = doc.RootElement;
        Assert.Equal(visible ? 1 : 0, list.GetArrayLength());
        if (visible)
        {
            var row = list[0];
            Assert.Equal(s.Id, row.GetProperty("returnId").GetInt32());
            Assert.Equal(s.ItemId, row.GetProperty("orderItemId").GetInt32());
            Assert.Equal(state.ToString(), row.GetProperty("status").GetString());
            Assert.Equal(Original, row.GetProperty("reason").GetString());
            Assert.Equal("Cable", row.GetProperty("productName").GetString());
            Assert.Equal(3, row.GetProperty("quantity").GetInt32());
        }
        Assert.Equivalent(before, s.Read(), strict: true);
    }

    [Fact]
    public async Task CompetingStaffDecisionsHaveOneWinner()
    {
        using var s = new Store(output);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<int> Submit(string staff, string action, string? reason)
        {
            await gate.Task;
            return (await s.Decide(staff, action, reason)).Code;
        }
        var yes = Submit(s.Staff, "approve", null);
        var no = Submit(s.Second, "reject", Rejection);
        gate.SetResult(true);
        var codes = await Task.WhenAll(yes, no);
        Assert.Equal(new[] { 200, 409 }, codes.OrderBy(x => x).ToArray());
        if (codes[0] == 200) VerifyDecision(s.Read(), ReturnStatus.Approved, s.Staff);
        else VerifyDecision(s.Read(), ReturnStatus.Rejected, s.Second);
    }
}
