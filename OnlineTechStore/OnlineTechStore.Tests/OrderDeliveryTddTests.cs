using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.Controllers;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Tests.Infrastructure;
using Xunit;

namespace OnlineTechStore.Tests;

// OTS-25: HTTP TDD coverage for UR-08 and SR-06 (Staff marks an order as delivered).
public sealed class OrderDeliveryTddTests
{
    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public MutableTimeProvider(DateTimeOffset initialUtcNow) => _utcNow = initialUtcNow;

        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    private sealed class SteppingTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _startUtc;
        private readonly TimeSpan _step;
        private long _ticks = -1;

        public SteppingTimeProvider(DateTimeOffset startUtc, TimeSpan step)
        {
            _startUtc = startUtc;
            _step = step;
        }

        public override DateTimeOffset GetUtcNow()
        {
            var index = Interlocked.Increment(ref _ticks);
            return _startUtc.AddTicks(_step.Ticks * index);
        }
    }

    private sealed class DeliveryResponseBody
    {
        public int OrderId { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTime DeliveredAt { get; set; }
        public bool AlreadyDelivered { get; set; }
    }

    private sealed class OrderCreatedBody
    {
        public int OrderId { get; set; }
    }

    private sealed class ConcurrentSqliteDatabase : IDisposable
    {
        public string DatabasePath { get; }
        public string ConnectionString { get; }

        public ConcurrentSqliteDatabase()
        {
            DatabasePath = Path.Combine(
                Path.GetTempPath(),
                $"ots25-delivery-concurrency-{Guid.NewGuid():N}.db");

            ConnectionString = new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                DefaultTimeout = 30
            }.ToString();

            using var context = CreateContext();
            context.Database.EnsureCreated();
            context.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
            context.Database.ExecuteSqlRaw("PRAGMA busy_timeout=5000;");
        }

        public AppDbContext CreateContext()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(ConnectionString)
                .Options;

            return new AppDbContext(options);
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();

            foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                var path = DatabasePath + suffix;
                if (File.Exists(path))
                {
                    try
                    {
                        File.Delete(path);
                    }
                    catch (IOException)
                    {
                        // Ignore best-effort temp cleanup locks on Windows
                    }
                }
            }
        }
    }

    private static WebApplicationFactory<ProductsController> CreateApplication(
        Func<AppDbContext> contextFactory,
        TimeProvider? timeProvider = null)
    {
        return new WebApplicationFactory<ProductsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();
                    services.AddScoped<AppDbContext>(_ => contextFactory());

                    if (timeProvider is not null)
                    {
                        services.RemoveAll<TimeProvider>();
                        services.AddSingleton<TimeProvider>(timeProvider);
                    }
                });
            });
    }

    private static HttpClient CreateClient(
        WebApplicationFactory<ProductsController> app,
        string? rawUserIdHeader = null)
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        if (rawUserIdHeader is not null)
        {
            client.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, rawUserIdHeader);
        }

        return client;
    }

    private static async Task<(int CustomerId, int StaffId, int OrderId)> SeedPlacedOrderAsync(
        Func<AppDbContext> contextFactory,
        DateTimeOffset orderedAt)
    {
        using var db = contextFactory();

        var customer = new User { Name = "Alice", Role = UserRole.Customer };
        var staff = new User { Name = "Sam", Role = UserRole.Staff };
        var order = new Order
        {
            Customer = customer,
            Status = OrderStatus.Placed,
            PaymentStatus = PaymentStatus.Paid,
            OrderedAt = orderedAt.UtcDateTime
        };

        db.Users.AddRange(customer, staff);
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        return (customer.Id, staff.Id, order.Id);
    }

    private static async Task AssertOrderRemainsPlacedAsync(
        Func<AppDbContext> contextFactory,
        int orderId)
    {
        using var verifyDb = contextFactory();
        var order = await verifyDb.Orders.SingleAsync(o => o.Id == orderId);
        Assert.Equal(OrderStatus.Placed, order.Status);
        Assert.Null(order.DeliveredAt);
    }

    [Fact]
    public async Task DeliverOrder_WithStaffAndPlacedOrderFromCheckout_SavesDeliveredAndDeliveredAt()
    {
        using var factory = new TestDbContextFactory();
        int customerId;
        int staffId;
        int productId;

        using (var db = factory.CreateContext())
        {
            var customer = new User { Name = "Alice", Role = UserRole.Customer };
            var staff = new User { Name = "Sam", Role = UserRole.Staff };
            var category = new Category { Name = "Accessories" };
            var product = new Product { Name = "Mechanical Keyboard", Category = category, Price = 150m, StockQuantity = 5 };

            db.Users.AddRange(customer, staff);
            db.Products.Add(product);
            await db.SaveChangesAsync();

            customerId = customer.Id;
            staffId = staff.Id;
            productId = product.Id;
        }

        var orderedTime = new DateTimeOffset(2035, 1, 15, 10, 30, 0, TimeSpan.Zero);
        var deliveredTime = new DateTimeOffset(2035, 1, 17, 14, 45, 0, TimeSpan.Zero);
        var clock = new MutableTimeProvider(orderedTime);

        using var app = CreateApplication(() => factory.CreateContext(), clock);
        using var customerClient = CreateClient(app, customerId.ToString());

        // Integrated OTS-11 check: customer places order first
        using var checkoutResponse = await customerClient.PostAsJsonAsync("/api/orders", new
        {
            CustomerId = customerId,
            Items = new[] { new { ProductId = productId, Quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.Created, checkoutResponse.StatusCode);

        var created = await checkoutResponse.Content.ReadFromJsonAsync<OrderCreatedBody>();
        Assert.NotNull(created);
        var orderId = created!.OrderId;

        // Advance controlled clock and deliver as Staff
        clock.SetUtcNow(deliveredTime);

        using var staffClient = CreateClient(app, staffId.ToString());
        using var deliverResponse = await staffClient.PostAsync($"/api/orders/{orderId}/deliver", content: null);

        Assert.Equal(HttpStatusCode.OK, deliverResponse.StatusCode);

        var body = await deliverResponse.Content.ReadFromJsonAsync<DeliveryResponseBody>();
        Assert.NotNull(body);
        Assert.Equal(orderId, body!.OrderId);
        Assert.Equal(nameof(OrderStatus.Delivered), body.Status);
        Assert.Equal(deliveredTime.UtcDateTime, body.DeliveredAt.ToUniversalTime());
        Assert.False(body.AlreadyDelivered);

        using var verifyDb = factory.CreateContext();
        var persistedOrder = await verifyDb.Orders.SingleAsync(o => o.Id == orderId);
        Assert.Equal(OrderStatus.Delivered, persistedOrder.Status);
        Assert.Equal(orderedTime.UtcDateTime, persistedOrder.OrderedAt);
        Assert.Equal(deliveredTime.UtcDateTime, persistedOrder.DeliveredAt);
    }

    [Fact]
    public async Task DeliverOrder_WhenCalledAgainLater_PreservesOriginalDeliveredAt()
    {
        using var factory = new TestDbContextFactory();
        var orderedTime = new DateTimeOffset(2035, 2, 1, 9, 0, 0, TimeSpan.Zero);
        var firstDeliveryTime = new DateTimeOffset(2035, 2, 3, 12, 0, 0, TimeSpan.Zero);
        var repeatDeliveryTime = new DateTimeOffset(2035, 2, 8, 18, 30, 0, TimeSpan.Zero);

        var (_, staffId, orderId) = await SeedPlacedOrderAsync(() => factory.CreateContext(), orderedTime);
        var clock = new MutableTimeProvider(firstDeliveryTime);

        using var app = CreateApplication(() => factory.CreateContext(), clock);
        using var staffClient = CreateClient(app, staffId.ToString());

        using var firstResponse = await staffClient.PostAsync($"/api/orders/{orderId}/deliver", content: null);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        var firstBody = await firstResponse.Content.ReadFromJsonAsync<DeliveryResponseBody>();
        Assert.NotNull(firstBody);
        Assert.False(firstBody!.AlreadyDelivered);
        Assert.Equal(firstDeliveryTime.UtcDateTime, firstBody.DeliveredAt.ToUniversalTime());

        // Advance clock and repeat delivery
        clock.SetUtcNow(repeatDeliveryTime);

        using var secondResponse = await staffClient.PostAsync($"/api/orders/{orderId}/deliver", content: null);
        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);

        var secondBody = await secondResponse.Content.ReadFromJsonAsync<DeliveryResponseBody>();
        Assert.NotNull(secondBody);
        Assert.True(secondBody!.AlreadyDelivered);
        Assert.Equal(nameof(OrderStatus.Delivered), secondBody.Status);
        Assert.Equal(firstDeliveryTime.UtcDateTime, secondBody.DeliveredAt.ToUniversalTime());

        using var verifyDb = factory.CreateContext();
        var persistedOrder = await verifyDb.Orders.SingleAsync(o => o.Id == orderId);
        Assert.Equal(OrderStatus.Delivered, persistedOrder.Status);
        Assert.Equal(firstDeliveryTime.UtcDateTime, persistedOrder.DeliveredAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-an-int")]
    [InlineData("999999")]
    public async Task DeliverOrder_WithMissingInvalidOrUnknownUserId_Returns401AndLeavesOrderUnchanged(string? rawHeaderValue)
    {
        using var factory = new TestDbContextFactory();
        var (_, _, orderId) = await SeedPlacedOrderAsync(
            () => factory.CreateContext(),
            new DateTimeOffset(2035, 3, 1, 8, 0, 0, TimeSpan.Zero));

        using var app = CreateApplication(() => factory.CreateContext());
        using var client = CreateClient(app, rawHeaderValue);

        using var response = await client.PostAsync($"/api/orders/{orderId}/deliver", content: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await AssertOrderRemainsPlacedAsync(() => factory.CreateContext(), orderId);
    }

    [Fact]
    public async Task DeliverOrder_WithCustomerRole_Returns403AndLeavesOrderUnchanged()
    {
        using var factory = new TestDbContextFactory();
        var (customerId, _, orderId) = await SeedPlacedOrderAsync(
            () => factory.CreateContext(),
            new DateTimeOffset(2035, 3, 2, 8, 0, 0, TimeSpan.Zero));

        using var app = CreateApplication(() => factory.CreateContext());
        using var client = CreateClient(app, customerId.ToString());

        using var response = await client.PostAsync($"/api/orders/{orderId}/deliver", content: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await AssertOrderRemainsPlacedAsync(() => factory.CreateContext(), orderId);
    }

    [Theory]
    [InlineData(999999)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeliverOrder_WithUnknownOrderId_Returns404AndLeavesExistingOrdersUnchanged(int unknownOrderId)
    {
        using var factory = new TestDbContextFactory();
        var (_, staffId, existingOrderId) = await SeedPlacedOrderAsync(
            () => factory.CreateContext(),
            new DateTimeOffset(2035, 3, 3, 8, 0, 0, TimeSpan.Zero));

        using var app = CreateApplication(() => factory.CreateContext());
        using var client = CreateClient(app, staffId.ToString());

        using var response = await client.PostAsync($"/api/orders/{unknownOrderId}/deliver", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var errorBody = await response.Content.ReadAsStringAsync();
        Assert.Contains("not found", errorBody, StringComparison.OrdinalIgnoreCase);

        await AssertOrderRemainsPlacedAsync(() => factory.CreateContext(), existingOrderId);
    }

    [Fact]
    public async Task DeliverOrder_WithSimultaneousAttempts_PreservesFirstDeliveryTimestamp()
    {
        using var db = new ConcurrentSqliteDatabase();
        var start = new DateTimeOffset(2035, 4, 2, 12, 0, 0, TimeSpan.Zero);
        var (_, staffId, orderId) = await SeedPlacedOrderAsync(
            () => db.CreateContext(), start.AddDays(-1));
        var clock = new SteppingTimeProvider(start, TimeSpan.FromMinutes(1));
        using var app = CreateApplication(() => db.CreateContext(), clock);
        var url = $"/api/orders/{orderId}/deliver";
        var gate = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, 6).Select(async index =>
        {
            using var client = CreateClient(app, staffId.ToString());
            await gate.Task;
            using var response = await client.PostAsync(url, content: null);
            var status = response.StatusCode;
            Assert.True(status == HttpStatusCode.OK ||
                        status == HttpStatusCode.Conflict, $"Unexpected HTTP {(int)status}");
            var body = await response.Content.ReadFromJsonAsync<DeliveryResponseBody>();
            Assert.NotNull(body);
            return (Status: status, Body: body!);
        }).ToArray();

        gate.SetResult(true);
        var results = await Task.WhenAll(tasks);
        var winner = Assert.Single(results.Where(r => r.Status == HttpStatusCode.OK));
        Assert.Equal(5, results.Count(r => r.Status == HttpStatusCode.Conflict));
        var first = winner.Body.DeliveredAt.ToUniversalTime();
        Assert.All(results, r =>
        {
            Assert.Equal(r.Status == HttpStatusCode.Conflict, r.Body.AlreadyDelivered);
            Assert.Equal(orderId, r.Body.OrderId);
            Assert.Equal(nameof(OrderStatus.Delivered), r.Body.Status);
            Assert.Equal(first, r.Body.DeliveredAt.ToUniversalTime());
        });

        using var staff = CreateClient(app, staffId.ToString());
        using var repeat = await staff.PostAsync(url, content: null);
        Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);
        var last = await repeat.Content.ReadFromJsonAsync<DeliveryResponseBody>();
        Assert.NotNull(last);
        Assert.True(last!.AlreadyDelivered);
        Assert.Equal(first, last.DeliveredAt.ToUniversalTime());
        using var verify = db.CreateContext();
        var saved = await verify.Orders.SingleAsync(o => o.Id == orderId);
        Assert.Equal(OrderStatus.Delivered, saved.Status);
        Assert.Equal(first, saved.DeliveredAt);
    }
}
