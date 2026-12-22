using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.Controllers;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace OnlineTechStore.Tests;

// OTS-11: HTTP checkout TDD coverage for UR-04 and SR-11.
public sealed class OrderCheckoutTddTests
{
    private static async Task<(int CustomerId, int ProductId)>
        SeedAsync(TestDbContextFactory factory)
    {
        using var db = factory.CreateContext();

        var customer = new User
        {
            Name = "Alice",
            Role = UserRole.Customer
        };

        var category = new Category
        {
            Name = "Accessories"
        };

        var product = new Product
        {
            Name = "Wireless Mouse",
            Category = category,
            Price = 100m,
            StockQuantity = 5
        };

        db.Users.Add(customer);
        db.Products.Add(product);

        await db.SaveChangesAsync();

        return (customer.Id, product.Id);
    }

    private static WebApplicationFactory<ProductsController>
        CreateApplication(TestDbContextFactory factory)
    {
        return new WebApplicationFactory<ProductsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");

                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<AppDbContext>();

                    services.AddScoped<AppDbContext>(
                        _ => factory.CreateContext());
                });
            });
    }

    private static HttpClient CreateClient(
        WebApplicationFactory<ProductsController> application,
        int? userId = null)
    {
        var client = application.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });

        if (userId.HasValue)
        {
            client.DefaultRequestHeaders.Add(
                AuthConstants.UserIdHeaderName,
                userId.Value.ToString());
        }

        return client;
    }

    private static object CreateOrderRequest(
        int customerId,
        int productId,
        int quantity = 2)
    {
        return new
        {
            CustomerId = customerId,
            Items = new[]
            {
                new
                {
                    ProductId = productId,
                    Quantity = quantity
                }
            }
        };
    }

    [Fact]
    public async Task PlaceOrder_WithValidCustomerAndStock_Returns201Created()
    {
        // Arrange
        using var factory = new TestDbContextFactory();

        var (customerId, productId) = await SeedAsync(factory);

        using var application = CreateApplication(factory);
        using var client = CreateClient(application, customerId);

        var request = CreateOrderRequest(customerId, productId);

        using var catalogue = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.OK, catalogue.StatusCode);

        // Act
        using var response = await client.PostAsJsonAsync(
            "/api/orders", request);

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task PlaceOrder_WithValidCustomer_PersistsSimulatedPayment()
    {
        // Arrange
        using var factory = new TestDbContextFactory();

        var (customerId, productId) = await SeedAsync(factory);

        using var application = CreateApplication(factory);
        using var client = CreateClient(application, customerId);

        var request = CreateOrderRequest(customerId, productId);

        // Act
        using var response = await client.PostAsJsonAsync(
            "/api/orders", request);

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var verify = factory.CreateContext();

        var order = await verify.Orders.SingleAsync();

        Assert.Equal(customerId, order.CustomerId);
        Assert.Equal(OrderStatus.Placed, order.Status);

        var paymentProperty = verify.Entry(order)
            .Metadata.FindProperty("PaymentStatus");

        Assert.True(paymentProperty != null,
            "PaymentStatus must be persisted for successful orders.");

        var paymentStatus = verify.Entry(order)
            .Property("PaymentStatus").CurrentValue;

        Assert.Equal("Paid", paymentStatus?.ToString());

        var item = await verify.OrderItems.SingleAsync();

        Assert.Equal(order.Id, item.OrderId);
        Assert.Equal(productId, item.ProductId);
        Assert.Equal(2, item.Quantity);
        Assert.Equal(100m, item.UnitPrice);

        var product = await verify.Products
            .SingleAsync(p => p.Id == productId);

        Assert.Equal(3, product.StockQuantity);
    }
    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;

        public FixedTimeProvider(DateTimeOffset utcNow)
        {
            _utcNow = utcNow;
        }

        public override DateTimeOffset GetUtcNow()
        {
            return _utcNow;
        }
    }

    [Fact]
    public async Task PlaceOrder_UsesTimeProviderForOrderedAt()
    {
        // Arrange
        using var factory = new TestDbContextFactory();

        var (customerId, productId) = await SeedAsync(factory);

        var fixedTime = new DateTimeOffset(
            2035, 1, 15, 10, 30, 0, TimeSpan.Zero);

        using var baseApplication = CreateApplication(factory);

        using var application = baseApplication
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<TimeProvider>();

                    services.AddSingleton<TimeProvider>(
                        new FixedTimeProvider(fixedTime));
                });
            });

        using var client = CreateClient(application, customerId);

        var request = CreateOrderRequest(customerId, productId);

        // Act
        using var response = await client.PostAsJsonAsync(
            "/api/orders", request);

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var verify = factory.CreateContext();

        var order = await verify.Orders.SingleAsync();

        Assert.Equal(fixedTime.UtcDateTime, order.OrderedAt);
    }
    private static async Task AssertNoOrderChangesAsync(
    TestDbContextFactory factory,
    int productId)
    {
        using var verify = factory.CreateContext();

        Assert.Empty(await verify.Orders.ToListAsync());
        Assert.Empty(await verify.OrderItems.ToListAsync());

        var product = await verify.Products
            .SingleAsync(p => p.Id == productId);

        Assert.Equal(5, product.StockQuantity);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(999999)]
    public async Task PlaceOrder_WithMissingOrUnknownUser_Returns401(
        int? userId)
    {
        using var factory = new TestDbContextFactory();

        var (customerId, productId) = await SeedAsync(factory);

        using var application = CreateApplication(factory);
        using var client = CreateClient(application, userId);

        var request = CreateOrderRequest(customerId, productId);

        using var response = await client.PostAsJsonAsync(
            "/api/orders", request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        await AssertNoOrderChangesAsync(factory, productId);
    }

    [Fact]
    public async Task PlaceOrder_WithStaffRole_Returns403()
    {
        using var factory = new TestDbContextFactory();

        var (_, productId) = await SeedAsync(factory);

        int staffId;

        using (var db = factory.CreateContext())
        {
            var staff = new User
            {
                Name = "Sam",
                Role = UserRole.Staff
            };

            db.Users.Add(staff);
            await db.SaveChangesAsync();

            staffId = staff.Id;
        }

        using var application = CreateApplication(factory);
        using var client = CreateClient(application, staffId);

        var request = CreateOrderRequest(staffId, productId);

        using var response = await client.PostAsJsonAsync(
            "/api/orders", request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        await AssertNoOrderChangesAsync(factory, productId);
    }

    [Fact]
    public async Task PlaceOrder_WithMismatchedCustomerId_Returns403()
    {
        using var factory = new TestDbContextFactory();

        var (customerId, productId) = await SeedAsync(factory);

        int otherCustomerId;

        using (var db = factory.CreateContext())
        {
            var otherCustomer = new User
            {
                Name = "Bob",
                Role = UserRole.Customer
            };

            db.Users.Add(otherCustomer);
            await db.SaveChangesAsync();

            otherCustomerId = otherCustomer.Id;
        }

        using var application = CreateApplication(factory);
        using var client = CreateClient(application, customerId);

        var request = CreateOrderRequest(otherCustomerId, productId);

        using var response = await client.PostAsJsonAsync(
            "/api/orders", request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        await AssertNoOrderChangesAsync(factory, productId);
    }

    [Fact]
    public async Task PlaceOrder_WithUnknownProduct_Returns400()
    {
        using var factory = new TestDbContextFactory();

        var (customerId, productId) = await SeedAsync(factory);

        using var application = CreateApplication(factory);
        using var client = CreateClient(application, customerId);

        var request = new
        {
            CustomerId = customerId,
            Items = new[]
            {
            new { ProductId = productId, Quantity = 2 },
            new { ProductId = 999999, Quantity = 1 }
        }
        };

        using var response = await client.PostAsJsonAsync(
            "/api/orders", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        await AssertNoOrderChangesAsync(factory, productId);
    }

    [Fact]
    public async Task PlaceOrder_WithNullOrderLine_Returns400()
    {
        using var factory = new TestDbContextFactory();

        var (customerId, productId) = await SeedAsync(factory);

        using var application = CreateApplication(factory);
        using var client = CreateClient(application, customerId);

        var request = new
        {
            CustomerId = customerId,
            Items = new object?[]
            {
            new { ProductId = productId, Quantity = 2 },
            null
            }
        };

        using var response = await client.PostAsJsonAsync(
            "/api/orders", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        await AssertNoOrderChangesAsync(factory, productId);
    }

    [Fact]
    public async Task PlaceOrder_WithQuantityOverflow_Returns400()
    {
        using var factory = new TestDbContextFactory();

        var (customerId, productId) = await SeedAsync(factory);

        using var application = CreateApplication(factory);
        using var client = CreateClient(application, customerId);

        var request = new
        {
            CustomerId = customerId,
            Items = new[]
            {
            new
            {
                ProductId = productId,
                Quantity = int.MaxValue
            },
            new
            {
                ProductId = productId,
                Quantity = 1
            }
        }
        };

        using var response = await client.PostAsJsonAsync(
            "/api/orders", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        await AssertNoOrderChangesAsync(factory, productId);
    }
}