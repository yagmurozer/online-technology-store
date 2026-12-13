using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.Controllers;
using OnlineTechStore.Api.DTOs;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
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

    [Fact]
    public async Task CreateProductAsync_WithValidInput_PersistsAndAppearsInCatalogue()
    {
        using var factory = new TestDbContextFactory();
        int categoryId;

        using (var setupContext = factory.CreateContext())
        {
            var category = new Category { Name = "Smartphones" };
            setupContext.Categories.Add(category);
            await setupContext.SaveChangesAsync();
            categoryId = category.Id;
        }

        using var dbContext = factory.CreateContext();
        var service = new ProductService(dbContext);

        var result = await service.CreateProductAsync(new CreateProductRequestDto
        {
            Name = "Pixel Pro",
            Price = 899.99m,
            StockQuantity = 12,
            CategoryId = categoryId
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Product);
        Assert.Equal("Pixel Pro", result.Product.Name);
        Assert.Equal("Smartphones", result.Product.CategoryName);

        var catalogue = await service.GetAllProductsAsync();
        Assert.Single(catalogue);
        Assert.Equal("Pixel Pro", catalogue[0].Name);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10.50)]
    public async Task CreateProductAsync_WithNonPositivePrice_IsRejectedAndNothingSaved(decimal invalidPrice)
    {
        using var factory = new TestDbContextFactory();
        int categoryId;

        using (var setupContext = factory.CreateContext())
        {
            var category = new Category { Name = "Accessories" };
            setupContext.Categories.Add(category);
            await setupContext.SaveChangesAsync();
            categoryId = category.Id;
        }

        using var dbContext = factory.CreateContext();
        var service = new ProductService(dbContext);

        var result = await service.CreateProductAsync(new CreateProductRequestDto
        {
            Name = "USB-C Hub",
            Price = invalidPrice,
            StockQuantity = 5,
            CategoryId = categoryId
        });

        Assert.False(result.Success);
        Assert.Equal(0, await dbContext.Products.CountAsync());
    }

    [Fact]
    public async Task CreateProductAsync_WithNegativeStock_IsRejectedAndNothingSaved()
    {
        using var factory = new TestDbContextFactory();
        int categoryId;

        using (var setupContext = factory.CreateContext())
        {
            var category = new Category { Name = "Monitors" };
            setupContext.Categories.Add(category);
            await setupContext.SaveChangesAsync();
            categoryId = category.Id;
        }

        using var dbContext = factory.CreateContext();
        var service = new ProductService(dbContext);

        var result = await service.CreateProductAsync(new CreateProductRequestDto
        {
            Name = "4K Monitor",
            Price = 499.00m,
            StockQuantity = -1,
            CategoryId = categoryId
        });

        Assert.False(result.Success);
        Assert.Equal(0, await dbContext.Products.CountAsync());
    }

    [Fact]
    public async Task CreateProductAsync_WithUnknownCategory_IsRejectedAndNothingSaved()
    {
        using var factory = new TestDbContextFactory();
        using var dbContext = factory.CreateContext();
        var service = new ProductService(dbContext);

        var result = await service.CreateProductAsync(new CreateProductRequestDto
        {
            Name = "Orphan Device",
            Price = 99.00m,
            StockQuantity = 3,
            CategoryId = 999
        });

        Assert.False(result.Success);
        Assert.Equal(0, await dbContext.Products.CountAsync());
    }

    [Fact]
    public void CreateProductEndpoint_IsProtectedByRequireRoleStaffAttribute()
    {
        var method = typeof(ProductsController).GetMethod(nameof(ProductsController.CreateProduct));
        Assert.NotNull(method);

        var attr = method!.GetCustomAttributes(typeof(RequireRoleAttribute), inherit: false)
            .Cast<RequireRoleAttribute>()
            .SingleOrDefault();

        Assert.NotNull(attr);
        var roles = Assert.IsType<UserRole[]>(attr!.Arguments![0]);
        Assert.Contains(UserRole.Staff, roles);
        Assert.DoesNotContain(UserRole.Customer, roles);
    }
}
