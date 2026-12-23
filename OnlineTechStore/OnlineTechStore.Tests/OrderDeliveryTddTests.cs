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

        public MutableTimeProvider(DateTimeOffset initialUtcNow)
        {
            _utcNow = initialUtcNow;
        }

        public void SetUtcNow(DateTimeOffset utcNow)
        {
            _utcNow = utcNow;
        }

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

        using var app = new WebApplicationFactory<ProductsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();
                    services.AddScoped<AppDbContext>(_ => factory.CreateContext());
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(clock);
                });
            });

        using var customerClient = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        customerClient.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, customerId.ToString());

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

        using var staffClient = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        staffClient.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, staffId.ToString());

        using var deliverResponse = await staffClient.PostAsync($"/api/orders/{orderId}/deliver", content: null);

        Assert.Equal(HttpStatusCode.OK, deliverResponse.StatusCode);

        var body = await deliverResponse.Content.ReadFromJsonAsync<DeliveryResponseBody>();
        Assert.NotNull(body);
        Assert.Equal(orderId, body!.OrderId);
        Assert.Equal(nameof(OrderStatus.Delivered), body.Status);
        Assert.Equal(deliveredTime.UtcDateTime, body.DeliveredAt.ToUniversalTime());
        Assert.False(body.AlreadyDelivered);

        using var verifyDb = factory.CreateContext();
        var order = await verifyDb.Orders.SingleAsync(o => o.Id == orderId);
        Assert.Equal(OrderStatus.Delivered, order.Status);
        Assert.Equal(orderedTime.UtcDateTime, order.OrderedAt);
        Assert.Equal(deliveredTime.UtcDateTime, order.DeliveredAt);
    }

    [Fact]
    public async Task DeliverOrder_WhenCalledAgainLater_PreservesOriginalDeliveredAt()
    {
        using var factory = new TestDbContextFactory();
        int staffId;
        int orderId;

        var orderedTime = new DateTimeOffset(2035, 2, 1, 9, 0, 0, TimeSpan.Zero);
        var firstDeliveryTime = new DateTimeOffset(2035, 2, 3, 12, 0, 0, TimeSpan.Zero);
        var repeatDeliveryTime = new DateTimeOffset(2035, 2, 8, 18, 30, 0, TimeSpan.Zero);

        using (var db = factory.CreateContext())
        {
            var customer = new User { Name = "Alice", Role = UserRole.Customer };
            var staff = new User { Name = "Sam", Role = UserRole.Staff };
            var order = new Order
            {
                Customer = customer,
                Status = OrderStatus.Placed,
                PaymentStatus = PaymentStatus.Paid,
                OrderedAt = orderedTime.UtcDateTime
            };

            db.Users.AddRange(customer, staff);
            db.Orders.Add(order);
            await db.SaveChangesAsync();

            staffId = staff.Id;
            orderId = order.Id;
        }

        var clock = new MutableTimeProvider(firstDeliveryTime);

        using var app = new WebApplicationFactory<ProductsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();
                    services.AddScoped<AppDbContext>(_ => factory.CreateContext());
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(clock);
                });
            });

        using var staffClient = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        staffClient.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, staffId.ToString());

        using var firstResponse = await staffClient.PostAsync($"/api/orders/{orderId}/deliver", content: null);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        var firstBody = await firstResponse.Content.ReadFromJsonAsync<DeliveryResponseBody>();
        Assert.NotNull(firstBody);
        Assert.False(firstBody!.AlreadyDelivered);
        Assert.Equal(firstDeliveryTime.UtcDateTime, firstBody.DeliveredAt.ToUniversalTime());

        // Advance clock and repeat delivery
        clock.SetUtcNow(repeatDeliveryTime);

        using var secondResponse = await staffClient.PostAsync($"/api/orders/{orderId}/deliver", content: null);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);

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
        int orderId;

        using (var db = factory.CreateContext())
        {
            var customer = new User { Name = "Alice", Role = UserRole.Customer };
            var order = new Order
            {
                Customer = customer,
                Status = OrderStatus.Placed,
                PaymentStatus = PaymentStatus.Paid,
                OrderedAt = new DateTime(2035, 3, 1, 8, 0, 0, DateTimeKind.Utc)
            };

            db.Users.Add(customer);
            db.Orders.Add(order);
            await db.SaveChangesAsync();

            orderId = order.Id;
        }

        using var app = new WebApplicationFactory<ProductsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();
                    services.AddScoped<AppDbContext>(_ => factory.CreateContext());
                });
            });

        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        if (rawHeaderValue is not null)
        {
            client.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, rawHeaderValue);
        }

        using var response = await client.PostAsync($"/api/orders/{orderId}/deliver", content: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        using var verifyDb = factory.CreateContext();
        var persistedOrder = await verifyDb.Orders.SingleAsync(o => o.Id == orderId);
        Assert.Equal(OrderStatus.Placed, persistedOrder.Status);
        Assert.Null(persistedOrder.DeliveredAt);
    }

    [Fact]
    public async Task DeliverOrder_WithCustomerRole_Returns403AndLeavesOrderUnchanged()
    {
        using var factory = new TestDbContextFactory();
        int customerId;
        int orderId;

        using (var db = factory.CreateContext())
        {
            var customer = new User { Name = "Alice", Role = UserRole.Customer };
            var order = new Order
            {
                Customer = customer,
                Status = OrderStatus.Placed,
                PaymentStatus = PaymentStatus.Paid,
                OrderedAt = new DateTime(2035, 3, 2, 8, 0, 0, DateTimeKind.Utc)
            };

            db.Users.Add(customer);
            db.Orders.Add(order);
            await db.SaveChangesAsync();

            customerId = customer.Id;
            orderId = order.Id;
        }

        using var app = new WebApplicationFactory<ProductsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();
                    services.AddScoped<AppDbContext>(_ => factory.CreateContext());
                });
            });

        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, customerId.ToString());

        using var response = await client.PostAsync($"/api/orders/{orderId}/deliver", content: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        using var verifyDb = factory.CreateContext();
        var persistedOrder = await verifyDb.Orders.SingleAsync(o => o.Id == orderId);
        Assert.Equal(OrderStatus.Placed, persistedOrder.Status);
        Assert.Null(persistedOrder.DeliveredAt);
    }

    [Theory]
    [InlineData(999999)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeliverOrder_WithUnknownOrderId_Returns404AndLeavesExistingOrdersUnchanged(int unknownOrderId)
    {
        using var factory = new TestDbContextFactory();
        int staffId;
        int existingOrderId;

        using (var db = factory.CreateContext())
        {
            var customer = new User { Name = "Alice", Role = UserRole.Customer };
            var staff = new User { Name = "Sam", Role = UserRole.Staff };
            var order = new Order
            {
                Customer = customer,
                Status = OrderStatus.Placed,
                PaymentStatus = PaymentStatus.Paid,
                OrderedAt = new DateTime(2035, 3, 3, 8, 0, 0, DateTimeKind.Utc)
            };

            db.Users.AddRange(customer, staff);
            db.Orders.Add(order);
            await db.SaveChangesAsync();

            staffId = staff.Id;
            existingOrderId = order.Id;
        }

        using var app = new WebApplicationFactory<ProductsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();
                    services.AddScoped<AppDbContext>(_ => factory.CreateContext());
                });
            });

        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, staffId.ToString());

        using var response = await client.PostAsync($"/api/orders/{unknownOrderId}/deliver", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var errorBody = await response.Content.ReadAsStringAsync();
        Assert.Contains("not found", errorBody, StringComparison.OrdinalIgnoreCase);

        using var verifyDb = factory.CreateContext();
        var existingOrder = await verifyDb.Orders.SingleAsync(o => o.Id == existingOrderId);
        Assert.Equal(OrderStatus.Placed, existingOrder.Status);
        Assert.Null(existingOrder.DeliveredAt);
    }

    [Fact]
    public async Task DeliverOrder_WithSimultaneousAttempts_PreservesFirstDeliveryTimestamp()
    {
        using var concurrentDb = new ConcurrentSqliteDatabase();
        int staffId;
        int orderId;

        using (var db = concurrentDb.CreateContext())
        {
            var customer = new User { Name = "Alice", Role = UserRole.Customer };
            var staff = new User { Name = "Sam", Role = UserRole.Staff };
            var order = new Order
            {
                Customer = customer,
                Status = OrderStatus.Placed,
                PaymentStatus = PaymentStatus.Paid,
                OrderedAt = new DateTime(2035, 4, 1, 10, 0, 0, DateTimeKind.Utc)
            };

            db.Users.AddRange(customer, staff);
            db.Orders.Add(order);
            await db.SaveChangesAsync();

            staffId = staff.Id;
            orderId = order.Id;
        }

        var startTime = new DateTimeOffset(2035, 4, 2, 12, 0, 0, TimeSpan.Zero);
        var steppingClock = new SteppingTimeProvider(startTime, TimeSpan.FromMinutes(1));

        using var app = new WebApplicationFactory<ProductsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();
                    services.AddScoped<AppDbContext>(_ => concurrentDb.CreateContext());
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(steppingClock);
                });
            });

        const int concurrentRequests = 6;
        using var startGate = new ManualResetEventSlim(false);

        var tasks = Enumerable.Range(0, concurrentRequests).Select(async _ =>
        {
            using var client = app.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
            client.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, staffId.ToString());

            await Task.Run(() => startGate.Wait());

            using var response = await client.PostAsync($"/api/orders/{orderId}/deliver", content: null);
            var body = response.StatusCode == HttpStatusCode.OK
                ? await response.Content.ReadFromJsonAsync<DeliveryResponseBody>()
                : null;

            return (response.StatusCode, body);
        }).ToArray();

        startGate.Set();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.All(results, r => Assert.NotNull(r.body));

        var bodies = results.Select(r => r.body!).ToList();

        // Exactly one simultaneous request performs the initial transition; the rest preserve it
        Assert.Equal(1, bodies.Count(b => !b.AlreadyDelivered));
        Assert.Equal(concurrentRequests - 1, bodies.Count(b => b.AlreadyDelivered));

        var winningTimestamp = bodies.Single(b => !b.AlreadyDelivered).DeliveredAt.ToUniversalTime();
        Assert.All(bodies, b =>
        {
            Assert.Equal(orderId, b.OrderId);
            Assert.Equal(nameof(OrderStatus.Delivered), b.Status);
            Assert.Equal(winningTimestamp, b.DeliveredAt.ToUniversalTime());
        });

        using var verifyDb = concurrentDb.CreateContext();
        var persistedOrder = await verifyDb.Orders.SingleAsync(o => o.Id == orderId);
        Assert.Equal(OrderStatus.Delivered, persistedOrder.Status);
        Assert.Equal(winningTimestamp, persistedOrder.DeliveredAt);

        // Follow-up delivery later must still preserve the winning first timestamp
        using var followUpClient = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        followUpClient.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, staffId.ToString());

        using var followUpResponse = await followUpClient.PostAsync($"/api/orders/{orderId}/deliver", content: null);
        Assert.Equal(HttpStatusCode.OK, followUpResponse.StatusCode);

        var followUpBody = await followUpResponse.Content.ReadFromJsonAsync<DeliveryResponseBody>();
        Assert.NotNull(followUpBody);
        Assert.True(followUpBody!.AlreadyDelivered);
        Assert.Equal(winningTimestamp, followUpBody.DeliveredAt.ToUniversalTime());
    }
}
