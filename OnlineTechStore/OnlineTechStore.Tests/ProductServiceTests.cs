using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Services;
using OnlineTechStore.Tests.Infrastructure;

namespace OnlineTechStore.Tests;

/// <summary>
/// Automated tests for product catalogue browsing (UR-01 / OTS-8).
/// </summary>
public class ProductServiceTests
{
    [Fact]
    public async Task GetAllProductsAsync_WhenNoProductsExist_ReturnsEmptyListWithoutError()
    {
        using var factory = new TestDbContextFactory();
        using var dbContext = factory.CreateContext();
        var service = new ProductService(dbContext);

        var result = await service.GetAllProductsAsync();

        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetAllProductsAsync_WhenProductsExist_ReturnsNamePriceStockAndCategory()
    {
        using var factory = new TestDbContextFactory();

        using (var setupContext = factory.CreateContext())
        {
            var laptops = new Category { Name = "Laptops" };
            var audio = new Category { Name = "Audio" };

            setupContext.Products.AddRange(
                new Product { Name = "UltraBook 14", Price = 1299.99m, StockQuantity = 7, Category = laptops },
                new Product { Name = "Noise-Cancel Headset", Price = 249.50m, StockQuantity = 0, Category = audio }
            );
            await setupContext.SaveChangesAsync();
        }

        using var readContext = factory.CreateContext();
        var service = new ProductService(readContext);

        var result = await service.GetAllProductsAsync();

        Assert.Equal(2, result.Count);
        Assert.Contains(result, p => p.Name == "UltraBook 14" && p.Price == 1299.99m && p.StockQuantity == 7 && p.CategoryName == "Laptops");
        Assert.Contains(result, p => p.Name == "Noise-Cancel Headset" && p.Price == 249.50m && p.StockQuantity == 0 && p.CategoryName == "Audio");
    }
}
