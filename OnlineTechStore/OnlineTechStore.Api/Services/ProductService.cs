using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.DTOs;
using OnlineTechStore.Api.Models;

namespace OnlineTechStore.Api.Services;

public sealed class ProductService : IProductService
{
    private readonly AppDbContext _dbContext;

    public ProductService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <summary>
    /// Returns all catalogue products with name, price, stock quantity, and category (UR-01 / OTS-8).
    /// Returns an empty list if no products exist.
    /// </summary>
    public async Task<IReadOnlyList<ProductResponseDto>> GetAllProductsAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.Products
            .AsNoTracking()
            .Where(p => p.IsActive)
            .Include(p => p.Category)
                    .OrderBy(p => p.Id)
            .Select(p => new ProductResponseDto
            {
                Id = p.Id,
                Name = p.Name,
                Price = p.Price,
                StockQuantity = p.StockQuantity,
                CategoryId = p.CategoryId,
                CategoryName = p.Category != null ? p.Category.Name : string.Empty
            })
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Validates and persists a new product in the catalogue (UR-02 / OTS-9).
    /// Rejects blank names, non-positive prices, negative stock, or unknown categories.
    /// </summary>
    public async Task<CreateProductResult> CreateProductAsync(
        CreateProductRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
        {
            return CreateProductResult.Fail("Product payload is required.");
        }

        var trimmedName = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            return CreateProductResult.Fail("Product name is required.");
        }

        if (request.Price <= 0)
        {
            return CreateProductResult.Fail("Product price must be greater than zero.");
        }

        if (request.Price != decimal.Round(request.Price, 2))
        {
            return CreateProductResult.Fail(
                "Product price must have at most two decimal places.");
        }

        if (request.StockQuantity < 0)
        {
            return CreateProductResult.Fail("Stock quantity cannot be negative.");
        }

        var category = await _dbContext.Categories
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.CategoryId, cancellationToken);

        if (category is null)
        {
            return CreateProductResult.Fail($"Category with ID {request.CategoryId} was not found.");
        }

        var product = new Product
        {
            Name = trimmedName,
            Price = request.Price,
            StockQuantity = request.StockQuantity,
            CategoryId = category.Id
        };

        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return CreateProductResult.Ok(new ProductResponseDto
        {
            Id = product.Id,
            Name = product.Name,
            Price = product.Price,
            StockQuantity = product.StockQuantity,
            CategoryId = category.Id,
            CategoryName = category.Name
        });
    }
}
