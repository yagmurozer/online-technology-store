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
    /// Places an order for the verified customer.
    /// UR-04 / OTS-11
    /// </summary>
    [HttpPost]
    [RequireRole(UserRole.Customer)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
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

        var result = await _orderService.PlaceOrderAsync(
            request, cancellationToken);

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
}