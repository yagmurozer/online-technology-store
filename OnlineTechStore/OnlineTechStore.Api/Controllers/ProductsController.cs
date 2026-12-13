using Microsoft.AspNetCore.Mvc;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.DTOs;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Api.Services;

namespace OnlineTechStore.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class ProductsController : ControllerBase
{
    private readonly IProductService _productService;

    public ProductsController(IProductService productService)
    {
        _productService = productService;
    }

    /// <summary>
    /// Lists all available products with price and stock quantity (UR-01 / OTS-8).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<ProductResponseDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ProductResponseDto>>> GetProducts(CancellationToken cancellationToken)
    {
        var products = await _productService.GetAllProductsAsync(cancellationToken);
        return Ok(products);
    }

    /// <summary>
    /// Adds a new product to the catalogue. Restricted to Staff callers via X-User-Id (UR-02 / OTS-9).
    /// </summary>
    [HttpPost]
    [RequireRole(UserRole.Staff)]
    [ProducesResponseType(typeof(ProductResponseDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ProductResponseDto>> CreateProduct(
        [FromBody] CreateProductRequestDto request,
        CancellationToken cancellationToken)
    {
        var result = await _productService.CreateProductAsync(request, cancellationToken);
        if (!result.Success || result.Product is null)
        {
            return BadRequest(new { error = result.ErrorMessage });
        }

        return CreatedAtAction(nameof(GetProducts), new { id = result.Product.Id }, result.Product);
    }
}
