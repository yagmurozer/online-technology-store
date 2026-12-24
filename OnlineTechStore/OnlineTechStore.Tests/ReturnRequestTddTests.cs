using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.Controllers;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Tests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace OnlineTechStore.Tests;

public sealed class ReturnRequestTddTests
{
    private readonly ITestOutputHelper log;
    public ReturnRequestTddTests(ITestOutputHelper output) => log = output;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData("tooEarly", 400)]
    [InlineData("atDelivery", 201)]
    [InlineData("zeroId", 400)]
    [InlineData("negativeId", 400)]
    [InlineData("missingReason", 400)]
    [InlineData("reason500", 201)]
    [InlineData("reason501", 400)]
    [InlineData("unknownUser", 401)]
    [InlineData("before", 201)]
    [InlineData("exact", 201)]
    [InlineData("after", 400)]
    [InlineData("day15", 400)]
    [InlineData("placed", 400)]
    [InlineData("noTimestamp", 400)]
    [InlineData("otherCustomer", 403)]
    [InlineData("staff", 403)]
    [InlineData("noHeader", 401)]
    [InlineData("badHeader", 401)]
    [InlineData("emptyReason", 400)]
    [InlineData("unknownItem", 404)]
    public async Task RequestReturn(string scenario, int expected)
    {
        using var factory = new TestDbContextFactory();
        var delivery = new DateTimeOffset(2035, 1, 10, 10, 30, 0, TimeSpan.Zero);
        var clock = new Clock { Now = delivery.AddDays(-2) };

        var alice = new User { Name = "Alice", Role = UserRole.Customer };
        var bob = new User { Name = "Bob", Role = UserRole.Customer };
        var sam = new User { Name = "Sam", Role = UserRole.Staff };
        var mouse = new Product
        {
            Name = "Mouse",
            Price = 100m,
            StockQuantity = 5,
            Category = new Category { Name = "Accessories" }
        };
        using (var seed = factory.CreateContext())
        {
            seed.Users.AddRange(alice, bob, sam);
            seed.Products.Add(mouse);
            await seed.SaveChangesAsync();
        }

        using var host = new WebApplicationFactory<ProductsController>();
        using var app = host.WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Testing");
            web.ConfigureServices(s =>
            {
                s.RemoveAll<AppDbContext>();
                s.AddScoped<AppDbContext>(_ => factory.CreateContext());
                s.RemoveAll<TimeProvider>();
                s.AddSingleton<TimeProvider>(clock);
            });
        });

        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        void As(string? id)
        {
            client.DefaultRequestHeaders.Remove(AuthConstants.UserIdHeaderName);
            if (id != null)
                client.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, id);
        }

        As(alice.Id.ToString());
        using var buy = await client.PostAsJsonAsync("/api/orders", new
        {
            CustomerId = alice.Id,
            Items = new[] { new { ProductId = mouse.Id, Quantity = 1 } }
        });
        Assert.Equal(201, (int)buy.StatusCode);
        using var doc = JsonDocument.Parse(await buy.Content.ReadAsStringAsync());
        var id = doc.RootElement.GetProperty("orderId").GetInt32();

        clock.Now = delivery;
        if (scenario != "placed")
        {
            As(sam.Id.ToString());
            using var r = await client.PostAsync($"/api/orders/{id}/deliver", null);
            Assert.Equal(200, (int)r.StatusCode);
        }

        int itemId;
        using (var db = factory.CreateContext())
        {
            itemId = (await db.OrderItems.SingleAsync()).Id;
            var order = await db.Orders.SingleAsync();
            if (scenario != "placed")
                Assert.Equal(delivery.UtcDateTime, order.DeliveredAt!.Value);
            if (scenario == "noTimestamp")
            {
                order.DeliveredAt = null;
                await db.SaveChangesAsync();
            }
        }

        var cutoff = delivery.AddDays(14);
        clock.Now = scenario switch
        {
            "tooEarly" => delivery.AddTicks(-1),
            "atDelivery" => delivery,
            "before" => cutoff.AddTicks(-1),
            "exact" => cutoff,
            "after" => cutoff.AddTicks(1),
            "day15" => delivery.AddDays(15),
            _ => delivery.AddDays(1)
        };

        As(scenario switch
        {
            "staff" => sam.Id.ToString(),
            "otherCustomer" => bob.Id.ToString(),
            "unknownUser" => "999999",
            "noHeader" => null,
            "badHeader" => "invalid",
            _ => alice.Id.ToString()
        });

        var requestedId = scenario switch
        {
            "zeroId" => 0,
            "negativeId" => -1,
            "unknownItem" => itemId + 1000,
            _ => itemId
        };

        var reason = scenario switch
        {
            "emptyReason" => "   ",
            "reason500" => new string('x', 500),
            "reason501" => new string('x', 501),
            _ => "Wrong size"
        };

        var payload = new Dictionary<string, object>
        {
            ["orderItemId"] = requestedId
        };
        if (scenario != "missingReason") payload["reason"] = reason;

        using var reply = await client.PostAsJsonAsync("/api/returns", payload);
        var body = await reply.Content.ReadAsStringAsync();
        using var check = factory.CreateContext();
        var rows = await check.ReturnRequests.ToListAsync();
        var stock = (await check.Products.SingleAsync()).StockQuantity;

        log.WriteLine($"{scenario} DeliveryReference={delivery:O} Now={clock.Now:O}");
        log.WriteLine($"HTTP={(int)reply.StatusCode} Rows={rows.Count} Stock={stock}");
        log.WriteLine(body);

        Assert.Equal(expected, (int)reply.StatusCode);
        Assert.Equal(4, stock);
        if (expected != 201) { Assert.Empty(rows); return; }

        var row = Assert.Single(rows);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(row.Id, json.RootElement.GetProperty("returnId").GetInt32());
        Assert.Equal("Requested", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(alice.Id, row.RequestedByUserId);
        Assert.Equal(itemId, row.OrderItemId);
        Assert.Equal(reason, row.Reason);
        Assert.Equal(ReturnStatus.Requested, row.Status);
        Assert.Equal(clock.Now.UtcDateTime, row.RequestedAt);
    }
}