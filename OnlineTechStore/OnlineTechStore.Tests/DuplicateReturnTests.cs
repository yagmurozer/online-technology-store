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

public sealed class DuplicateReturnTests
{
    private readonly ITestOutputHelper log;
    public DuplicateReturnTests(ITestOutputHelper log) => this.log = log;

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
                Customer = buyer, Status = OrderStatus.Delivered,
                PaymentStatus = PaymentStatus.Paid,
                OrderedAt = Delivery.UtcDateTime.AddDays(-1),
                DeliveredAt = Delivery.UtcDateTime
            };
            foreach (var name in new[] { "Item A", "Item B" })
                order.Items.Add(new OrderItem
                {
                    Product = new Product { Name = name, Price = 100m,
                        Category = cat, StockQuantity = 4 },
                    Quantity = 1, UnitPrice = 100m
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
                BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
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
    [InlineData(ReturnStatus.Requested)]
    [InlineData(ReturnStatus.Approved)]
    [InlineData(ReturnStatus.Rejected)]
    [InlineData(ReturnStatus.Completed)]
    public async Task RepeatPreservesOriginal(ReturnStatus state)
    {
        using var store = new Store("Laptops", TimeSpan.FromDays(1));
        int item = store.Items[0];
        var first = await store.Post(item, "Original");
        Assert.Equal(201, first.Code);
        using (var setup = store.Open())
        {
            var r = await setup.ReturnRequests.SingleAsync();
            if (state != ReturnStatus.Requested)
            {
                r.Status = state;
                r.DecidedByStaffId = store.StaffId;
                r.DecidedAt = r.RequestedAt.AddMinutes(1);
                if (state == ReturnStatus.Rejected)
                    typeof(ReturnRequest).GetProperty("RejectionReason")
                        ?.SetValue(r, "Not eligible");
                if (state == ReturnStatus.Completed)
                    typeof(ReturnRequest).GetProperty("CompletedAt")
                        ?.SetValue(r, r.RequestedAt.AddMinutes(2));
                await setup.SaveChangesAsync();
            }
        }
        using var before = store.Open();
        var original = await before.ReturnRequests.SingleAsync();
        var values = before.Entry(original).CurrentValues.Clone();
        var repeat = await store.Post(item, "Second reason");
        Assert.Equal(409, repeat.Code);
        using var after = store.Open();
        var saved = await after.ReturnRequests.SingleAsync();
        foreach (var prop in values.Properties)
            Assert.Equal(values[prop.Name], after.Entry(saved).Property(prop.Name).CurrentValue);
        Assert.Equal(first.Id, saved.Id);
        Assert.All(await after.Products.ToListAsync(), p => Assert.Equal(4, p.StockQuantity));
        log.WriteLine($"State={state} repeat={repeat.Code} original={saved.Id} rows=1");
    }

    [Fact]
    public async Task TwoItemsInOneOrderAreIndependent()
    {
        using var store = new Store("Laptops", TimeSpan.FromDays(1));
        foreach (int item in store.Items)
            Assert.Equal(201, (await store.Post(item, "Wrong size")).Code);
        using var db = store.Open();
        Assert.Equal(store.Items, await db.ReturnRequests.OrderBy(x => x.OrderItemId)
            .Select(x => x.OrderItemId).ToArrayAsync());
        Assert.All(await db.Products.ToListAsync(), p => Assert.Equal(4, p.StockQuantity));
    }

    private sealed class Gate : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource<bool> both =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> saved =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int count;
        public Guid[] Ids { get; } = new Guid[2];
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var db = eventData.Context!;
            if (!db.ChangeTracker.Entries<ReturnRequest>()
                .Any(e => e.State == EntityState.Added)) return result;
            int i = Interlocked.Increment(ref count) - 1;
            Assert.InRange(i, 0, 1);
            Ids[i] = db.ContextId.InstanceId;
            if (i == 1) both.TrySetResult(true);
            await both.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            if (i == 1)
                await saved.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            return result;
        }
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data,
            int result, CancellationToken cancellationToken = default)
        {
            if (data.Context!.ContextId.InstanceId == Ids[0]) saved.TrySetResult(true);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task CompetingSubmissionsReturnOneCreatedAndOneConflict()
    {
        var gate = new Gate();
        using var store = new Store("Accessories", TimeSpan.FromDays(1), gate);
        var item = store.Items[0];
        var replies = await Task.WhenAll(store.Post(item, "A"), store.Post(item, "B"));
        Assert.DoesNotContain(Guid.Empty, gate.Ids);
        Assert.NotEqual(gate.Ids[0], gate.Ids[1]);
        log.WriteLine($"Contexts={gate.Ids[0]}, {gate.Ids[1]} " +
            $"HTTP={replies[0].Code}, {replies[1].Code}");
        var winner = Assert.Single(replies.Where(x => x.Code == 201));
        Assert.Single(replies.Where(x => x.Code == 409));
        using var db = store.Open();
        var row = await db.ReturnRequests.SingleAsync();
        Assert.Equal(winner.Id, row.Id);
        Assert.Equal(winner.Reason, row.Reason);
        Assert.Equal(item, row.OrderItemId);
        Assert.Equal(store.CustomerId, row.RequestedByUserId);
        Assert.Equal(ReturnStatus.Requested, row.Status);
        Assert.All(await db.Products.ToListAsync(), p => Assert.Equal(4, p.StockQuantity));
        log.WriteLine($"SQLite winner={row.Id} reason={row.Reason} rows=1 stock=4");
    }
}
