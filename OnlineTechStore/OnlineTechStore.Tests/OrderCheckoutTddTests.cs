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
}