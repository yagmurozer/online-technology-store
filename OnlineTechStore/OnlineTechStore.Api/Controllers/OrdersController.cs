using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.DTOs;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Api.Services;

namespace OnlineTechStore.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class OrdersController : ControllerBase
{
    private readonly IOrderService _orderService;

    public OrdersController(IOrderService orderService)
    {
        _orderService = orderService;
    }

    /// <summary>
    /// Returns purchase history for the authenticated customer.
    /// </summary>
    [HttpGet("mine/items")]
    [RequireRole(UserRole.Customer)]
    [ProducesResponseType(typeof(IReadOnlyList<CustomerPurchaseDto>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    public async Task<ActionResult<IReadOnlyList<CustomerPurchaseDto>>>
        GetMyPurchases(CancellationToken cancellationToken)
    {
        var customer = HttpContext.GetCurrentUser();

        if (customer is null)
        {
            return Unauthorized(new
            {
                error = "A valid customer identity is required."
            });
        }

        var purchases = await _orderService
            .GetCustomerPurchasesAsync(
                customer.Id,
                cancellationToken);

        return Ok(purchases);
    }

    /// <summary>
    /// Places an order for the verified customer.
    /// UR-04 / OTS-11
    /// </summary>
    [HttpPost]
    [RequireRole(UserRole.Customer)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PlaceOrder(
        [FromBody] PlaceOrderRequestDto request,
        CancellationToken cancellationToken)
    {
        var customer = HttpContext.GetCurrentUser();

        if (customer is null)
        {
            return Unauthorized(new
            {
                error = "A valid customer identity is required."
            });
        }

        if (request.CustomerId != 0 &&
            request.CustomerId != customer.Id)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                error = "Customers cannot place orders for another user."
            });
        }

        // Always use the verified caller's identity.
        request.CustomerId = customer.Id;

        PlaceOrderResult result;
        try
        {
            result = await _orderService.PlaceOrderAsync(
                request, cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex) when
            (ex.Entries.Any(e => e.Entity is OnlineTechStore.Api.Models.Product))
        {
            return Conflict(new
            {
                error = "Stock changed during checkout. Refresh and try again."
            });
        }

        if (!result.Success)
        {
            return BadRequest(new
            {
                error = result.ErrorMessage
            });
        }

        return StatusCode(StatusCodes.Status201Created, new
        {
            orderId = result.OrderId
        });
    }

    /// <summary>
    /// Marks a placed order as delivered using deterministic UTC time.
    /// Repeat or simultaneous calls preserve the original delivery timestamp.
    /// UR-08, SR-06 / OTS-25
    /// </summary>
    [HttpPost("{id:int}/deliver")]
    [RequireRole(UserRole.Staff)]
    [ProducesResponseType(typeof(DeliverOrderResponseDto), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(DeliverOrderResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeliverOrderResponseDto>> DeliverOrder(
        int id,
        CancellationToken cancellationToken)
    {
        var result = await _orderService.DeliverOrderAsync(id, cancellationToken);

        if (result.NotFound)
        {
            return NotFound(new
            {
                error = result.ErrorMessage
            });
        }

        if (!result.Success || result.Delivery is null)
        {
            return BadRequest(new
            {
                error = result.ErrorMessage
            });
        }

        if (result.Delivery.AlreadyDelivered)
        {
            return Conflict(result.Delivery);
        }

        return Ok(result.Delivery);
    }
}
