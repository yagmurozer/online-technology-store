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
using OnlineTechStore.Tests.Infrastructure;
using Xunit.Abstractions;

namespace OnlineTechStore.Tests;

public sealed class ReturnStatusTests(ITestOutputHelper log)
{
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(2035, 1, 12, 10, 30, 0, TimeSpan.Zero);
    }

    [Theory]
    [InlineData("owner", ReturnStatus.Requested, 200)]
    [InlineData("owner", ReturnStatus.Approved, 200)]
    [InlineData("owner", ReturnStatus.Rejected, 200)]
    [InlineData("owner", ReturnStatus.Completed, 200)]
    [InlineData("missing", ReturnStatus.Rejected, 401)]
    [InlineData("invalid", ReturnStatus.Rejected, 401)]
    [InlineData("unknown", ReturnStatus.Rejected, 401)]
    [InlineData("staff", ReturnStatus.Rejected, 403)]
    [InlineData("other", ReturnStatus.Rejected, 403)]
    [InlineData("zero", ReturnStatus.Requested, 400)]
    [InlineData("negative", ReturnStatus.Requested, 400)]
    [InlineData("absent", ReturnStatus.Requested, 404)]
    public async Task ReadStatus(string scenario, ReturnStatus state, int expected)
    {
        using var factory = new TestDbContextFactory();
        var clock = new Clock();
        var now = clock.GetUtcNow().UtcDateTime;
        var owner = new User { Name = "Alice", Role = UserRole.Customer };
        var other = new User { Name = "Bob", Role = UserRole.Customer };
        var staff = new User { Name = "Sam", Role = UserRole.Staff };
        var order = new Order
        {
            Customer = owner, Status = OrderStatus.Delivered, PaymentStatus = PaymentStatus.Paid,
            OrderedAt = now.AddDays(-2), DeliveredAt = now.AddDays(-1)
        };
        var item = new OrderItem
        {
            Order = order, UnitPrice = 10m, Quantity = 1,
            Product = new Product { Name = "Mouse", Price = 10m, StockQuantity = 4,
                Category = new Category { Name = "Accessories" } }
        };
        using (var seed = factory.CreateContext())
        {
            seed.Users.AddRange(other, staff);
            seed.OrderItems.Add(item);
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
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        const string customerReason = "Private customer note";
        const string staffReason = "Seal broken";
        client.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, owner.Id.ToString());
        using var post = await client.PostAsJsonAsync("/api/returns",
            new { orderItemId = item.Id, reason = customerReason });
        Assert.Equal(201, (int)post.StatusCode);
        using var created = JsonDocument.Parse(await post.Content.ReadAsStringAsync());
        int id = created.RootElement.GetProperty("returnId").GetInt32();
        var updated = state == ReturnStatus.Requested ? now :
            now.AddHours(state == ReturnStatus.Completed ? 2 : 1);
        Dictionary<string, object?> before;
        using (var db = factory.CreateContext())
        {
            var row = await db.ReturnRequests.SingleAsync();
            Assert.Equal(now, row.RequestedAt);
            // Seed only the later states. Requested must use the real POST timestamp.
            if (state != ReturnStatus.Requested)
            {
                row.Status = state;
                row.DecidedByStaffId = staff.Id;
                row.DecidedAt = now.AddHours(1);
                // SetValues ignores unmapped fields on the pre-migration RED baseline.
                db.Entry(row).CurrentValues.SetValues(new
                {
                    UpdatedAt = updated,
                    RejectionReason = state == ReturnStatus.Rejected ? staffReason : null,
                    CompletedAt = state == ReturnStatus.Completed ? updated : (DateTime?)null
                });
                await db.SaveChangesAsync();
            }
            before = db.Entry(row).Properties.ToDictionary(p => p.Metadata.Name, p => p.CurrentValue);
        }
        client.DefaultRequestHeaders.Remove(AuthConstants.UserIdHeaderName);
        var caller = scenario switch
        {
            "missing" => null, "invalid" => "abc", "unknown" => "999999",
            "staff" => staff.Id.ToString(), "other" => other.Id.ToString(), _ => owner.Id.ToString()
        };
        if (caller != null) client.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, caller);
        int target = scenario switch { "zero" => 0, "negative" => -1, "absent" => id + 100, _ => id };
        using var response = await client.GetAsync($"/api/returns/{target}");
        var body = await response.Content.ReadAsStringAsync();
        log.WriteLine($"{scenario} {state} GET /api/returns/{target} HTTP={(int)response.StatusCode} {body}");
        Assert.Equal(expected, (int)response.StatusCode);
        Assert.DoesNotContain(customerReason, body);
        if (expected == 200)
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            Assert.Equal(4, root.EnumerateObject().Count());
            Assert.Equal(id, root.GetProperty("returnId").GetInt32());
            Assert.Equal(state.ToString(), root.GetProperty("status").GetString());
            var stamp = root.GetProperty("updatedAt").GetDateTime();
            Assert.Equal(DateTimeKind.Utc, stamp.Kind);
            Assert.Equal(updated, stamp);
            Assert.Equal(state == ReturnStatus.Rejected ? staffReason : null,
                root.GetProperty("rejectionReason").GetString());
        }
        else
        {
            Assert.DoesNotContain(staffReason, body);
            Assert.DoesNotContain("\"returnId\"", body);
            Assert.DoesNotContain("\"updatedAt\"", body);
            Assert.DoesNotContain("\"rejectionReason\"", body);
        }
        using var check = factory.CreateContext();
        var saved = await check.ReturnRequests.SingleAsync();
        foreach (var prop in check.Entry(saved).Properties)
            Assert.Equal(before[prop.Metadata.Name], prop.CurrentValue);
        Assert.Equal(4, (await check.Products.SingleAsync()).StockQuantity);
        Assert.Equal(customerReason, saved.Reason);
        if (expected == 200)
            Assert.Equal(updated, check.Entry(saved).Property<DateTime>("UpdatedAt").CurrentValue);
    }
}
