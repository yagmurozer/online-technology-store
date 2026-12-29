using System.Net;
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
using Xunit;
using Xunit.Abstractions;

namespace OnlineTechStore.Tests;

// OTS-53: Staff web interface assets, end-to-end Staff API workflows, and authorization enforcement.
public sealed class StaffWebInterfaceTests(ITestOutputHelper output)
{
    private sealed class MutableClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = initial;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Store : IDisposable
    {
        private readonly TestDbContextFactory factory = new();
        private readonly WebApplicationFactory<ProductsController> host = new();
        private readonly WebApplicationFactory<ProductsController> app;
        public MutableClock Clock { get; } = new(new DateTimeOffset(2035, 5, 1, 10, 0, 0, TimeSpan.Zero));
        public User Customer { get; } = new() { Name = DbSeeder.DefaultCustomerName, Role = UserRole.Customer };
        public User Staff { get; } = new() { Name = DbSeeder.DefaultStaffName, Role = UserRole.Staff };
        public Category Category { get; } = new() { Name = "Laptops" };
        public Product Product { get; }
        public Order PlacedOrder { get; }
        public ReturnRequest RequestedReturn { get; }
        public ReturnRequest ApprovedReturn { get; }

        public AppDbContext Open() => factory.CreateContext();

        public Store()
        {
            using var db = Open();
            var now = Clock.Now.UtcDateTime;
            Product = new Product
            {
                Name = "ProBook 15",
                Category = Category,
                Price = 1500m,
                StockQuantity = 6,
                IsActive = true
            };

            PlacedOrder = new Order
            {
                Customer = Customer,
                Status = OrderStatus.Placed,
                PaymentStatus = PaymentStatus.Paid,
                OrderedAt = now.AddDays(-1)
            };
            PlacedOrder.Items.Add(new OrderItem
            {
                Product = Product,
                Quantity = 1,
                UnitPrice = 1500m
            });

            var deliveredOrder = new Order
            {
                Customer = Customer,
                Status = OrderStatus.Delivered,
                PaymentStatus = PaymentStatus.Paid,
                OrderedAt = now.AddDays(-3),
                DeliveredAt = now.AddDays(-2)
            };
            var itemForRequested = new OrderItem { Product = Product, Quantity = 1, UnitPrice = 1500m };
            var itemForApproved = new OrderItem { Product = Product, Quantity = 2, UnitPrice = 1500m };
            deliveredOrder.Items.Add(itemForRequested);
            deliveredOrder.Items.Add(itemForApproved);

            RequestedReturn = new ReturnRequest
            {
                OrderItem = itemForRequested,
                RequestedByUser = Customer,
                Reason = "Dead pixel on display",
                Status = ReturnStatus.Requested,
                RequestedAt = now.AddDays(-1),
                UpdatedAt = now.AddDays(-1)
            };

            ApprovedReturn = new ReturnRequest
            {
                OrderItem = itemForApproved,
                RequestedByUser = Customer,
                Reason = "Keyboard backlight fault",
                Status = ReturnStatus.Approved,
                RequestedAt = now.AddDays(-1),
                UpdatedAt = now.AddDays(-1),
                DecidedByStaff = Staff,
                DecidedAt = now.AddHours(-12)
            };

            db.Users.AddRange(Customer, Staff);
            db.Orders.AddRange(PlacedOrder, deliveredOrder);
            db.ReturnRequests.AddRange(RequestedReturn, ApprovedReturn);
            db.SaveChanges();

            app = host.WithWebHostBuilder(web =>
            {
                web.UseEnvironment("Testing");
                web.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();
                    services.AddScoped<AppDbContext>(_ => factory.CreateContext());
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(Clock);
                });
            });
        }

        public HttpClient CreateClient(string? userIdHeader = null)
        {
            var client = app.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
            if (userIdHeader is not null)
            {
                client.DefaultRequestHeaders.Add(AuthConstants.UserIdHeaderName, userIdHeader);
            }
            return client;
        }

        public void Dispose()
        {
            app.Dispose();
            host.Dispose();
            factory.Dispose();
        }
    }

    [Fact]
    public async Task StaticAssets_ServeSharedFrontendAndStaffWorkspace()
    {
        using var store = new Store();
        using var client = store.CreateClient();

        using var index = await client.GetAsync("/");
        var html = await index.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, index.StatusCode);
        Assert.Contains("styles.css", html);
        Assert.Contains("customer.js", html);
        Assert.Contains("staff.js", html);
        Assert.Contains("id=\"staff\"", html);
        Assert.Contains("id=\"create-product-form\"", html);
        Assert.Contains("id=\"deliver-form\"", html);
        Assert.Contains("id=\"completion-receipt\"", html);

        using var css = await client.GetAsync("/styles.css");
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Contains("#staff", await css.Content.ReadAsStringAsync());

        using var customerJs = await client.GetAsync("/customer.js");
        var cjs = await customerJs.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, customerJs.StatusCode);
        Assert.Contains("window.otsApp", cjs);
        Assert.Contains("staffPreview", cjs);

        using var staffJs = await client.GetAsync("/staff.js");
        var js = await staffJs.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, staffJs.StatusCode);
        Assert.Contains("returns/actionable", js);
        Assert.Contains("/decision", js);
        Assert.Contains("/complete", js);
        Assert.Contains("/deliver", js);
        Assert.Contains("\"products\"", js);
        Assert.Contains("Select Yes or No...", js);
        Assert.Contains("handleConflictRefresh", js);

        output.WriteLine("Verified static delivery of /, /styles.css, /customer.js, and /staff.js.");
    }

    [Theory]
    [InlineData("missing", 401)]
    [InlineData("invalid", 401)]
    [InlineData("unknown", 401)]
    [InlineData("customer", 403)]
    public async Task UnauthorizedAndCustomerCallers_CannotPerformAnyStaffOperation(string scenario, int expectedStatus)
    {
        using var store = new Store();
        string? header = scenario switch
        {
            "missing" => null,
            "invalid" => "not-an-id",
            "unknown" => "999999",
            _ => store.Customer.Id.ToString()
        };
        using var client = store.CreateClient(header);

        using var createProduct = await client.PostAsJsonAsync("/api/products", new
        {
            name = "Unauthorized Device",
            price = 199.90m,
            stockQuantity = 3,
            categoryId = store.Category.Id
        });
        Assert.Equal(expectedStatus, (int)createProduct.StatusCode);

        using var deliverOrder = await client.PostAsync($"/api/orders/{store.PlacedOrder.Id}/deliver", content: null);
        Assert.Equal(expectedStatus, (int)deliverOrder.StatusCode);

        using var actionable = await client.GetAsync("/api/returns/actionable");
        Assert.Equal(expectedStatus, (int)actionable.StatusCode);

        using var decide = await client.PostAsJsonAsync($"/api/returns/{store.RequestedReturn.Id}/decision", new
        {
            decision = "approve",
            rejectionReason = (string?)null
        });
        Assert.Equal(expectedStatus, (int)decide.StatusCode);

        using var complete = await client.PostAsJsonAsync($"/api/returns/{store.ApprovedReturn.Id}/complete", new
        {
            restockEligible = true
        });
        Assert.Equal(expectedStatus, (int)complete.StatusCode);

        // Verify zero mutations occurred across all rejected staff operations
        using var verify = store.Open();
        Assert.Equal(1, await verify.Products.CountAsync());
        Assert.Equal(6, (await verify.Products.SingleAsync()).StockQuantity);

        var placed = await verify.Orders.SingleAsync(o => o.Id == store.PlacedOrder.Id);
        Assert.Equal(OrderStatus.Placed, placed.Status);
        Assert.Null(placed.DeliveredAt);

        var req = await verify.ReturnRequests.SingleAsync(r => r.Id == store.RequestedReturn.Id);
        Assert.Equal(ReturnStatus.Requested, req.Status);

        var app = await verify.ReturnRequests.SingleAsync(r => r.Id == store.ApprovedReturn.Id);
        Assert.Equal(ReturnStatus.Approved, app.Status);

        output.WriteLine(
            $"Auth check ({scenario}): all 5 staff endpoints returned HTTP {expectedStatus} with 0 DB mutations.");
    }

    [Fact]
    public async Task StaffWorkflow_CreateProductDeliverOrderDecideAndCompleteWithRestock_SucceedsEndToEnd()
    {
        using var store = new Store();
        using var anon = store.CreateClient();

        // 1. Simulated Staff sign-in
        using var staffLogin = await anon.PostAsJsonAsync("/api/demo/login", new { username = "sam", password = "demo-sam" });
        Assert.Equal(HttpStatusCode.OK, staffLogin.StatusCode);
        using var staffJson = JsonDocument.Parse(await staffLogin.Content.ReadAsStringAsync());
        var staffId = staffJson.RootElement.GetProperty("userId").GetInt32();
        Assert.Equal("Staff", staffJson.RootElement.GetProperty("role").GetString());

        using var customerLogin = await anon.PostAsJsonAsync("/api/demo/login", new { username = "alice", password = "demo-alice" });
        Assert.Equal(HttpStatusCode.OK, customerLogin.StatusCode);
        using var customerJson = JsonDocument.Parse(await customerLogin.Content.ReadAsStringAsync());
        var customerId = customerJson.RootElement.GetProperty("userId").GetInt32();

        using var staffClient = store.CreateClient(staffId.ToString());
        using var customerClient = store.CreateClient(customerId.ToString());

        // 2. Staff creates a new product (UR-02 / OTS-9)
        using var createdProductResp = await staffClient.PostAsJsonAsync("/api/products", new
        {
            name = "Ultrabook Air 14",
            price = 1299.90m,
            stockQuantity = 5,
            categoryId = store.Category.Id
        });
        Assert.Equal(HttpStatusCode.Created, createdProductResp.StatusCode);
        using var productJson = JsonDocument.Parse(await createdProductResp.Content.ReadAsStringAsync());
        var productId = productJson.RootElement.GetProperty("id").GetInt32();
        Assert.Equal("Laptops", productJson.RootElement.GetProperty("categoryName").GetString());

        // 3. Customer places an order for 2 units (stock 5 -> 3)
        using var orderResp = await customerClient.PostAsJsonAsync("/api/orders", new
        {
            customerId,
            items = new[] { new { productId, quantity = 2 } }
        });
        Assert.Equal(HttpStatusCode.Created, orderResp.StatusCode);
        using var orderJson = JsonDocument.Parse(await orderResp.Content.ReadAsStringAsync());
        var orderId = orderJson.RootElement.GetProperty("orderId").GetInt32();

        // 4. Staff marks order as delivered (UR-08 / SR-06 / OTS-25) and repeat returns 409
        var deliveryTime = store.Clock.Now.AddHours(6);
        store.Clock.Now = deliveryTime;
        using var deliverResp = await staffClient.PostAsync($"/api/orders/{orderId}/deliver", content: null);
        Assert.Equal(HttpStatusCode.OK, deliverResp.StatusCode);
        using var deliverJson = JsonDocument.Parse(await deliverResp.Content.ReadAsStringAsync());
        Assert.Equal("Delivered", deliverJson.RootElement.GetProperty("status").GetString());
        Assert.False(deliverJson.RootElement.GetProperty("alreadyDelivered").GetBoolean());

        store.Clock.Now = deliveryTime.AddHours(2);
        using var repeatDeliverResp = await staffClient.PostAsync($"/api/orders/{orderId}/deliver", content: null);
        Assert.Equal(HttpStatusCode.Conflict, repeatDeliverResp.StatusCode);
        using var repeatDeliverJson = JsonDocument.Parse(await repeatDeliverResp.Content.ReadAsStringAsync());
        Assert.True(repeatDeliverJson.RootElement.GetProperty("alreadyDelivered").GetBoolean());
        Assert.Equal(deliveryTime.UtcDateTime,
            repeatDeliverJson.RootElement.GetProperty("deliveredAt").GetDateTime().ToUniversalTime());

        // 5. Customer requests return on the delivered item
        int orderItemId;
        using (var db = store.Open())
        {
            orderItemId = await db.OrderItems.Where(i => i.OrderId == orderId).Select(i => i.Id).SingleAsync();
        }
        using var returnResp = await customerClient.PostAsJsonAsync("/api/returns", new
        {
            orderItemId,
            reason = "Screen hinge misaligned"
        });
        Assert.Equal(HttpStatusCode.Created, returnResp.StatusCode);
        using var returnJson = JsonDocument.Parse(await returnResp.Content.ReadAsStringAsync());
        var returnId = returnJson.RootElement.GetProperty("returnId").GetInt32();

        // 6. Staff lists actionable returns (OTS-16)
        using var queueResp = await staffClient.GetAsync("/api/returns/actionable");
        Assert.Equal(HttpStatusCode.OK, queueResp.StatusCode);
        using var queueJson = JsonDocument.Parse(await queueResp.Content.ReadAsStringAsync());
        Assert.Contains(queueJson.RootElement.EnumerateArray(),
            r => r.GetProperty("returnId").GetInt32() == returnId &&
                 r.GetProperty("status").GetString() == "Requested");

        // 7. Reject without reason must fail with 400 Bad Request
        using var badReject = await staffClient.PostAsJsonAsync($"/api/returns/{returnId}/decision", new
        {
            decision = "reject",
            rejectionReason = "   "
        });
        Assert.Equal(HttpStatusCode.BadRequest, badReject.StatusCode);

        // 8. Staff approves return (omitting rejectionReason) and repeat decision returns 409 Conflict
        using var approveResp = await staffClient.PostAsJsonAsync($"/api/returns/{returnId}/decision", new
        {
            decision = "approve"
        });
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);

        using var duplicateApprove = await staffClient.PostAsJsonAsync($"/api/returns/{returnId}/decision", new
        {
            decision = "approve"
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicateApprove.StatusCode);

        // 9. Staff completes approved return with restockEligible=true (OTS-17 / SR-04) and repeat returns 409
        using var completeResp = await staffClient.PostAsJsonAsync($"/api/returns/{returnId}/complete", new
        {
            restockEligible = true
        });
        Assert.Equal(HttpStatusCode.OK, completeResp.StatusCode);
        using var receipt = JsonDocument.Parse(await completeResp.Content.ReadAsStringAsync());
        Assert.Equal("Completed", receipt.RootElement.GetProperty("status").GetString());
        Assert.True(receipt.RootElement.GetProperty("restockEligible").GetBoolean());
        Assert.Equal(2, receipt.RootElement.GetProperty("restoredQuantity").GetInt32());
        Assert.Equal(5, receipt.RootElement.GetProperty("stockQuantity").GetInt32());

        using var duplicateComplete = await staffClient.PostAsJsonAsync($"/api/returns/{returnId}/complete", new
        {
            restockEligible = true
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicateComplete.StatusCode);

        // 10. Catalogue reflects restored stock = 5
        using var catalogueResp = await anon.GetAsync("/api/products");
        Assert.Equal(HttpStatusCode.OK, catalogueResp.StatusCode);
        using var catalogueJson = JsonDocument.Parse(await catalogueResp.Content.ReadAsStringAsync());
        var updatedProduct = catalogueJson.RootElement.EnumerateArray()
            .Single(p => p.GetProperty("id").GetInt32() == productId);
        Assert.Equal(5, updatedProduct.GetProperty("stockQuantity").GetInt32());

        output.WriteLine(
            $"End-to-end Staff flow passed: Product #{productId}, Order #{orderId}, Return #{returnId}, restored +2 -> stock 5.");
    }

    [Fact]
    public async Task StaffWorkflow_RejectWithReasonAndCompleteWithoutRestock_PreserveStockAndLeaveQueue()
    {
        using var store = new Store();
        using var staffClient = store.CreateClient(store.Staff.Id.ToString());

        // Reject RequestedReturn with explicit reason
        using var rejectResp = await staffClient.PostAsJsonAsync(
            $"/api/returns/{store.RequestedReturn.Id}/decision",
            new { decision = "reject", rejectionReason = "Physical water damage" });
        Assert.Equal(HttpStatusCode.OK, rejectResp.StatusCode);

        // Complete ApprovedReturn with restockEligible = false
        using var completeResp = await staffClient.PostAsJsonAsync(
            $"/api/returns/{store.ApprovedReturn.Id}/complete",
            new { restockEligible = false });
        Assert.Equal(HttpStatusCode.OK, completeResp.StatusCode);
        using var receipt = JsonDocument.Parse(await completeResp.Content.ReadAsStringAsync());
        Assert.Equal("Completed", receipt.RootElement.GetProperty("status").GetString());
        Assert.False(receipt.RootElement.GetProperty("restockEligible").GetBoolean());
        Assert.Equal(0, receipt.RootElement.GetProperty("restoredQuantity").GetInt32());
        Assert.Equal(6, receipt.RootElement.GetProperty("stockQuantity").GetInt32());

        // Both returns leave the actionable queue and stock stays at 6
        using var queueResp = await staffClient.GetAsync("/api/returns/actionable");
        Assert.Equal(HttpStatusCode.OK, queueResp.StatusCode);
        using var queueJson = JsonDocument.Parse(await queueResp.Content.ReadAsStringAsync());
        Assert.Equal(0, queueJson.RootElement.GetArrayLength());

        output.WriteLine("Verified reject-with-reason and complete-without-restock keep stock at 6 and clear queue.");
    }
}
