namespace OnlineTechStore.Api.DTOs;

/// <summary>
/// Read-only product representation returned by catalogue endpoints (UR-01 / OTS-8).
/// </summary>
public sealed class ProductResponseDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int StockQuantity { get; set; }
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
}

/// <summary>
/// Input payload for staff adding a new product to the catalogue (UR-02 / OTS-9).
/// </summary>
public sealed class CreateProductRequestDto
{
    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int StockQuantity { get; set; }
    public int CategoryId { get; set; }
}

/// <summary>
/// Standard outcome wrapper for product creation validation and persistence.
/// </summary>
public sealed class CreateProductResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public ProductResponseDto? Product { get; init; }

    public static CreateProductResult Ok(ProductResponseDto product) =>
        new() { Success = true, Product = product };

    public static CreateProductResult Fail(string errorMessage) =>
        new() { Success = false, ErrorMessage = errorMessage };
}
