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

public sealed class CustomerStorefrontTests(ITestOutputHelper output)
{
    private const string Purchases = "/api/orders/mine/items";

    private sealed class Store : IDisposable
    {
        private readonly TestDbContextFactory factory = new();
        private readonly WebApplicationFactory<ProductsController> host = new();
        private readonly WebApplicationFactory<ProductsController> app;
        public HttpClient Client { get; }
        public User Buyer { get; } = new() { Name = "Alice", Role = UserRole.Customer };
        public User Other { get; } = new() { Name = "Bob", Role = UserRole.Customer };
        public User Staff { get; } = new() { Name = "Sam", Role = UserRole.Staff };
        public User NewBuyer { get; } = new() { Name = "Kim", Role = UserRole.Customer };
        public Product Product { get; }
        public OrderItem Owned { get; }
        public OrderItem Foreign { get; }
        public ReturnRequest Return { get; }
        public AppDbContext Open() => factory.CreateContext();

        public Store()
        {
            using var db = Open();
            var category = new Category { Name = "Accessories" };
            Product = new Product { Name = "Cable", Category = category, Price = 30m, StockQuantity = 6 };
            var now = new DateTime(2035, 1, 10, 12, 0, 0, DateTimeKind.Utc);
            OrderItem Line(User customer) => new()
            {
                Order = new Order
                {
                    Customer = customer, OrderedAt = now.AddDays(-2), DeliveredAt = now.AddDays(-1),
                    Status = OrderStatus.Delivered, PaymentStatus = PaymentStatus.Paid
                },
                Product = Product, Quantity = 2, UnitPrice = 12m
            };
            Owned = Line(Buyer);
            Foreign = Line(Other);
            Return = new ReturnRequest
            {
                OrderItem = Owned, RequestedByUser = Buyer, Status = ReturnStatus.Requested,
                RequestedAt = now, UpdatedAt = now, Reason = "Private return note"
            };
            db.Users.AddRange(Buyer, Other, Staff, NewBuyer);
            db.Products.Add(new Product { Name = "Empty", Category = category, Price = 10m, StockQuantity = 0 });
            db.OrderItems.AddRange(Owned, Foreign);
            db.ReturnRequests.Add(Return);
            db.SaveChanges();

            app = host.WithWebHostBuilder(web =>
            {
                web.UseEnvironment("Testing");
                web.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();
                    services.AddScoped<AppDbContext>(_ => factory.CreateContext());
                });
            });
            Client = app.CreateClient(new WebApplicationFactoryClientOptions
                { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        }

        public void As(string? id)
        {
            Client.DefaultRequestHeaders.Remove(AuthConstants.UserIdHeaderName);
            if (id != null) Client.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, id);
        }

        public void CheckActiveField(bool deactivate)
        {
            using var db = Open();
            var product = db.Products.Single(p => p.Id == Product.Id);
            var mapped = db.Entry(product).Metadata.FindProperty("IsActive");
            Assert.True(mapped != null, "The catalogue requires a mapped Product.IsActive property.");
            var active = db.Entry(product).Property<bool>("IsActive");
            Assert.True(active.CurrentValue, "New products must be active by default.");
            if (deactivate)
            {
                active.CurrentValue = false;
                db.SaveChanges();
            }
        }

        public void Dispose()
        {
            Client.Dispose();
            app.Dispose();
            host.Dispose();
            factory.Dispose();
        }
    }

    private async Task<JsonDocument> Get(Store s, string path)
    {
        using var r = await s.Client.GetAsync(path);
        var text = await r.Content.ReadAsStringAsync();
        output.WriteLine($"GET {path} HTTP={(int)r.StatusCode} {text}");
        Assert.Equal(200, (int)r.StatusCode);
        return JsonDocument.Parse(text);
    }

    [Theory]
    [InlineData("missing", 401)]
    [InlineData("invalid", 401)]
    [InlineData("unknown", 401)]
    [InlineData("staff", 403)]
    public async Task PurchaseListRequiresCustomer(string scenario, int expected)
    {
        using var s = new Store();
        s.As(scenario switch
        {
            "missing" => null, "invalid" => "abc", "unknown" => "999999", _ => s.Staff.Id.ToString()
        });
        using var r = await s.Client.GetAsync(Purchases);
        var text = await r.Content.ReadAsStringAsync();
        output.WriteLine($"{scenario} HTTP={(int)r.StatusCode} {text}");
        Assert.Equal(expected, (int)r.StatusCode);
        Assert.DoesNotContain("orderItemId", text);
        Assert.DoesNotContain("Private return note", text);
    }

    [Fact]
    public async Task OnlyOwnedLinesExposeTheirHistoricalPriceAndReturnId()
    {
        using var s = new Store();
        s.As(s.Buyer.Id.ToString());
        using var doc = await Get(s, Purchases + "?customerId=" + s.Other.Id);
        var line = Assert.Single(doc.RootElement.EnumerateArray());
        Assert.Equal(s.Owned.Id, line.GetProperty("orderItemId").GetInt32());
        Assert.Equal(s.Owned.OrderId, line.GetProperty("orderId").GetInt32());
        Assert.Equal("Cable", line.GetProperty("productName").GetString());
        Assert.Equal(2, line.GetProperty("quantity").GetInt32());
        Assert.Equal(12m, line.GetProperty("unitPrice").GetDecimal());
        Assert.Equal("Delivered", line.GetProperty("orderStatus").GetString());
        Assert.Equal(s.Return.Id, line.GetProperty("returnId").GetInt32());
        Assert.DoesNotContain("Private return note", line.GetRawText());
        s.As(s.Other.Id.ToString());
        using var other = await Get(s, Purchases);
        var foreign = Assert.Single(other.RootElement.EnumerateArray());
        Assert.Equal(s.Foreign.Id, foreign.GetProperty("orderItemId").GetInt32());
        Assert.Equal(JsonValueKind.Null, foreign.GetProperty("returnId").ValueKind);
    }

    [Fact]
    public async Task CustomerWithoutOrdersGetsEmptyList()
    {
        using var s = new Store();
        s.As(s.NewBuyer.Id.ToString());
        using var doc = await Get(s, Purchases);
        Assert.Equal(0, doc.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task RealCheckoutAppearsWithOrderItemId()
    {
        using var s = new Store();
        s.As(s.NewBuyer.Id.ToString());
        using var created = await s.Client.PostAsJsonAsync("/api/Orders",
            new { customerId = s.NewBuyer.Id, items = new[] { new { productId = s.Product.Id, quantity = 1 } } });
        Assert.Equal(201, (int)created.StatusCode);
        using var receipt = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = receipt.RootElement.GetProperty("orderId").GetInt32();
        using var doc = await Get(s, Purchases);
        var line = Assert.Single(doc.RootElement.EnumerateArray());
        using var db = s.Open();
        Assert.Equal(id, line.GetProperty("orderId").GetInt32());
        Assert.Equal(db.OrderItems.Single(i => i.OrderId == id).Id, line.GetProperty("orderItemId").GetInt32());
        Assert.Equal("Placed", line.GetProperty("orderStatus").GetString());
        Assert.Equal(JsonValueKind.Null, line.GetProperty("returnId").ValueKind);
    }

    [Fact]
    public async Task CatalogueHidesInactiveButKeepsActiveOutOfStockAndHistory()
    {
        using var s = new Store();
        s.CheckActiveField(true);
        using var catalogue = await Get(s, "/api/products");
        var p = Assert.Single(catalogue.RootElement.EnumerateArray());
        Assert.Equal("Empty", p.GetProperty("name").GetString());
        Assert.Equal(0, p.GetProperty("stockQuantity").GetInt32());
        s.As(s.Buyer.Id.ToString());
        using var purchases = await Get(s, Purchases);
        var old = Assert.Single(purchases.RootElement.EnumerateArray());
        Assert.Equal(s.Owned.Id, old.GetProperty("orderItemId").GetInt32());
        Assert.Equal(s.Return.Id, old.GetProperty("returnId").GetInt32());
        using var status = await Get(s, "/api/returns/" + s.Return.Id);
        Assert.Equal("Requested", status.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task DirectCheckoutRejectsInactiveProductWithoutWriting()
    {
        using var s = new Store();
        s.CheckActiveField(true);
        s.As(s.Buyer.Id.ToString());
        using var r = await s.Client.PostAsJsonAsync("/api/Orders",
            new { customerId = s.Buyer.Id, items = new[] { new { productId = s.Product.Id, quantity = 1 } } });
        output.WriteLine($"Inactive checkout HTTP={(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        Assert.Equal(400, (int)r.StatusCode);
        using var db = s.Open();
        Assert.Equal(2, db.Orders.Count());
        Assert.Equal(2, db.OrderItems.Count());
        Assert.Equal(6, db.Products.Single(p => p.Id == s.Product.Id).StockQuantity);
    }
}
