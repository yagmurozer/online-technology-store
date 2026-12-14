using OnlineTechStore.Api.DTOs;

namespace OnlineTechStore.Api.Services;

/// <summary>
/// Business operations for browsing and managing the product catalogue.
/// </summary>
public interface IProductService
{
    Task<IReadOnlyList<ProductResponseDto>> GetAllProductsAsync(CancellationToken cancellationToken = default);
    Task<CreateProductResult> CreateProductAsync(CreateProductRequestDto request, CancellationToken cancellationToken = default);
}
