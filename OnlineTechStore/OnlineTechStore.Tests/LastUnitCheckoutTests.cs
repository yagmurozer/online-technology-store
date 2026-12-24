using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.Controllers;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using Xunit;
using Xunit.Abstractions;

namespace OnlineTechStore.Tests;

public sealed class LastUnitCheckoutTests
{
    private readonly ITestOutputHelper log;
    public LastUnitCheckoutTests(ITestOutputHelper output) => log = output;

    private sealed class Gate : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource<bool> ready =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> committed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int arrivals;
        public bool ForceStale { get; init; }
        public readonly Guid[] Ids = new Guid[2];
        public readonly int[] Versions = new int[2];

        public override async ValueTask<InterceptionResult<int>>
            SavingChangesAsync(DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            var db = eventData.Context!;
            if (!db.ChangeTracker.Entries<Order>()
                .Any(e => e.State == EntityState.Added))
                return result;

            var index = Interlocked.Increment(ref arrivals) - 1;
            Assert.InRange(index, 0, 1);
            var entry = db.ChangeTracker.Entries<Product>().Single();
            Assert.Equal(1, entry.Property(p => p.StockQuantity).OriginalValue);
            Ids[index] = db.ContextId.InstanceId;
            Versions[index] = entry.Property(p => p.Version).OriginalValue;
            if (index == 1) ready.TrySetResult(true);
            var limit = TimeSpan.FromSeconds(30);
            await ready.Task.WaitAsync(limit, cancellationToken);
            if (ForceStale && index == 1)
                await committed.Task.WaitAsync(limit, cancellationToken);
            return result;
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ContextId.InstanceId == Ids[0])
                committed.TrySetResult(true);
            return ValueTask.FromResult(result);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyOneCheckoutCommits(bool forceStale)
    {
        var sql = Environment.GetEnvironmentVariable("OTS13_PROVIDER") switch
        {
            null or "" => false,
            "LocalDB" => true,
            _ => throw new InvalidOperationException("Unknown provider")
        };
        var name = $"OTS13_{Guid.NewGuid():N}";
        var path = Path.Combine(Path.GetTempPath(), name + ".db");
        var gate = new Gate { ForceStale = forceStale };

        AppDbContext Open(bool intercept = false)
        {
            var opts = new DbContextOptionsBuilder<AppDbContext>();
            if (sql)
                opts.UseSqlServer(@"Server=(localdb)\MSSQLLocalDB;Database=" +
                    name + ";Trusted_Connection=True;Pooling=False;" +
                    "TrustServerCertificate=True");
            else
                opts.UseSqlite($"Data Source={path};Pooling=False;Default Timeout=30");
            if (intercept) opts.AddInterceptors(gate);
            return new AppDbContext(opts.Options);
        }

        using var seed = Open();
        log.WriteLine($"Provider={seed.Database.ProviderName} DB={name}");
        log.WriteLine($"Forced stale={forceStale}");
        try
        {
            if (sql)
            {
                await seed.Database.MigrateAsync();
                var applied = await seed.Database.GetAppliedMigrationsAsync();
                log.WriteLine("Migrations=" + string.Join(", ", applied));
                Assert.NotEmpty(applied);
                Assert.Empty(await seed.Database.GetPendingMigrationsAsync());
            }
            else await seed.Database.EnsureCreatedAsync();

            var a = new User { Name = "Alice", Role = UserRole.Customer };
            var b = new User { Name = "Bob", Role = UserRole.Customer };
            var product = new Product
            {
                Name = "Mouse",
                Price = 100m,
                StockQuantity = 1,
                Category = new Category { Name = "Accessories" }
            };
            seed.Users.AddRange(a, b);
            seed.Products.Add(product);
            await seed.SaveChangesAsync();

            using var host = new WebApplicationFactory<ProductsController>();
            using var app = host.WithWebHostBuilder(web =>
            {
                web.UseEnvironment("Testing");
                web.ConfigureServices(s =>
                {
                    s.RemoveAll<AppDbContext>();
                    s.AddScoped<AppDbContext>(_ => Open(true));
                });
            });

            async Task<(int Id, int Code, string Body)> Buy(int id)
            {
                using var client = app.CreateClient(new()
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false
                });
                client.DefaultRequestHeaders.Add(
                    AuthConstants.UserIdHeaderName, id.ToString());
                using var r = await client.PostAsJsonAsync("/api/orders", new
                {
                    CustomerId = id,
                    Items = new[] { new { ProductId = product.Id, Quantity = 1 } }
                });
                return (id, (int)r.StatusCode, await r.Content.ReadAsStringAsync());
            }

            var replies = await Task.WhenAll(Buy(a.Id), Buy(b.Id));
            foreach (var r in replies)
                log.WriteLine($"Customer={r.Id} HTTP={r.Code} Body={r.Body}");

            using var check = Open();
            var saved = await check.Products.SingleAsync();
            var orders = await check.Orders.ToListAsync();
            var lines = await check.OrderItems.ToListAsync();
            log.WriteLine($"Stock={saved.StockQuantity} Orders={orders.Count} " +
                $"Lines={lines.Count} Version={saved.Version}");
            log.WriteLine($"Contexts={gate.Ids[0]}, {gate.Ids[1]}");

            Assert.DoesNotContain(Guid.Empty, gate.Ids);
            Assert.NotEqual(gate.Ids[0], gate.Ids[1]);
            Assert.All(gate.Versions, v => Assert.Equal(product.Version, v));

            var winner = Assert.Single(replies.Where(r => r.Code == 201));
            Assert.Single(replies.Where(r => r.Code == 409));

            using var json = JsonDocument.Parse(winner.Body);
            var order = Assert.Single(orders);
            Assert.Equal(order.Id, json.RootElement.GetProperty("orderId").GetInt32());
            Assert.Equal(winner.Id, order.CustomerId);
            Assert.Equal(OrderStatus.Placed, order.Status);
            Assert.Equal(PaymentStatus.Paid, order.PaymentStatus);

            var item = Assert.Single(lines);
            Assert.Equal(order.Id, item.OrderId);
            Assert.Equal(product.Id, item.ProductId);
            Assert.Equal(1, item.Quantity);
            Assert.Equal(100m, item.UnitPrice);
            Assert.Equal(0, saved.StockQuantity);
            Assert.Equal(product.Version + 1, saved.Version);
        }
        finally { await seed.Database.EnsureDeletedAsync(); }
    }
}