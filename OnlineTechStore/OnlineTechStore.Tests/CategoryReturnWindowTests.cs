using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OnlineTechStore.Api.Controllers;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using Xunit;
using Xunit.Abstractions;

namespace OnlineTechStore.Tests;

public sealed class CategoryReturnWindowTests
{
    private readonly ITestOutputHelper log;
    public CategoryReturnWindowTests(ITestOutputHelper log) => this.log = log;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Store : IDisposable
    {
        public static readonly DateTimeOffset Delivery =
            new(2035, 1, 10, 10, 30, 0, TimeSpan.Zero);
        private readonly string path = Path.Combine(Path.GetTempPath(),
            $"ots-{Guid.NewGuid():N}.db");
        private readonly WebApplicationFactory<ProductsController> factory = new();
        private readonly WebApplicationFactory<ProductsController> app;
        private readonly Clock clock = new();
        private readonly SaveChangesInterceptor? gate;
        public int CustomerId { get; }
        public int StaffId { get; }
        public int[] Items { get; }

        public AppDbContext Open(bool intercept = false)
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False;Default Timeout=15");
            if (intercept && gate != null) options.AddInterceptors(gate);
            return new AppDbContext(options.Options);
        }

        public Store(string category, TimeSpan elapsed,
            SaveChangesInterceptor? gate = null)
        {
            this.gate = gate;
            clock.Now = Delivery.Add(elapsed);
            using var db = Open();
            db.Database.EnsureCreated();
            db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
            var buyer = new User { Name = "Alice", Role = UserRole.Customer };
            var staff = new User { Name = "Sam", Role = UserRole.Staff };
            var cat = new Category { Name = category };
            var order = new Order
            {
                Customer = buyer,
                Status = OrderStatus.Delivered,
                PaymentStatus = PaymentStatus.Paid,
                OrderedAt = Delivery.UtcDateTime.AddDays(-1),
                DeliveredAt = Delivery.UtcDateTime
            };
            foreach (var name in new[] { "Item A", "Item B" })
                order.Items.Add(new OrderItem
                {
                    Product = new Product
                    {
                        Name = name,
                        Price = 100m,
                        Category = cat,
                        StockQuantity = 4
                    },
                    Quantity = 1,
                    UnitPrice = 100m
                });
            db.Users.Add(staff);
            db.Orders.Add(order);
            db.SaveChanges();
            CustomerId = buyer.Id;
            StaffId = staff.Id;
            Items = order.Items.Select(x => x.Id).OrderBy(x => x).ToArray();
            app = factory.WithWebHostBuilder(web =>
            {
                web.UseEnvironment("Testing");
                web.ConfigureServices(s =>
                {
                    s.RemoveAll<AppDbContext>();
                    s.AddScoped<AppDbContext>(_ => Open(true));
                    s.RemoveAll<TimeProvider>();
                    s.AddSingleton<TimeProvider>(clock);
                });
            });
        }

        public async Task<(int Code, int Id, string Reason)> Post(
            int item, string reason, int? caller = null)
        {
            using var client = app.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
            client.DefaultRequestHeaders.Add("X-User-Id", (caller ?? CustomerId).ToString());
            using var response = await client.PostAsJsonAsync("/api/returns",
                new { orderItemId = item, reason });
            var id = 0;
            if ((int)response.StatusCode == 201)
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                id = json.RootElement.GetProperty("returnId").GetInt32();
                Assert.Equal("Requested", json.RootElement.GetProperty("status").GetString());
            }
            return ((int)response.StatusCode, id, reason);
        }

        public void Dispose()
        {
            app.Dispose();
            factory.Dispose();
            using var db = Open();
            db.Database.EnsureDeleted();
        }
    }

    [Theory]
    [InlineData("Accessories", 168, -1, 201)]
    [InlineData("Accessories", 168, 0, 201)]
    [InlineData("Accessories", 168, 1, 400)]
    [InlineData("Accessories", 192, 0, 400)]
    [InlineData("Accessories", 336, 0, 400)]
    [InlineData("Laptops", 192, 0, 201)]
    [InlineData("Laptops", 336, -1, 201)]
    [InlineData("Laptops", 336, 0, 201)]
    [InlineData("Laptops", 336, 1, 400)]
    [InlineData("Smartphones", 192, 0, 201)]
    [InlineData("Smartphones", 336, -1, 201)]
    [InlineData("Smartphones", 336, 0, 201)]
    [InlineData("Smartphones", 336, 1, 400)]
    [InlineData("Accessories", 0, -1, 400)]
    [InlineData("Laptops", 0, -1, 400)]
    [InlineData("Smartphones", 0, -1, 400)]
    [InlineData("Accessories", 0, 0, 201)]
    [InlineData("Laptops", 0, 0, 201)]
    [InlineData("Smartphones", 0, 0, 201)]
    [InlineData("Accessories", 360, 0, 400)]
    [InlineData("Laptops", 360, 0, 400)]
    [InlineData("Smartphones", 360, 0, 400)]
    public async Task CheckWindow(string category, int hours, int ticks, int expected)
    {
        var elapsed = TimeSpan.FromHours(hours) + TimeSpan.FromTicks(ticks);
        using var store = new Store(category, elapsed);
        var result = await store.Post(store.Items[0], "Wrong size");
        using var db = store.Open();
        var rows = await db.ReturnRequests.AsNoTracking().ToListAsync();
        log.WriteLine($"{category} at {Store.Delivery.Add(elapsed):O}: " +
            $"expected={expected} actual={result.Code} rows={rows.Count}");
        Assert.Equal(expected, result.Code);
        Assert.All(await db.Products.ToListAsync(), x => Assert.Equal(4, x.StockQuantity));
        if (expected == 400) { Assert.Empty(rows); return; }
        var row = Assert.Single(rows);
        Assert.Equal(result.Id, row.Id);
        Assert.Equal(store.Items[0], row.OrderItemId);
        Assert.Equal(store.CustomerId, row.RequestedByUserId);
        Assert.Equal(ReturnStatus.Requested, row.Status);
        Assert.Equal(Store.Delivery.Add(elapsed).UtcDateTime, row.RequestedAt);
    }
}