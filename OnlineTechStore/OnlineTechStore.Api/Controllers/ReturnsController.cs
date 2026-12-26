using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Api.Services;

namespace OnlineTechStore.Api.Controllers;

public sealed class CreateReturnDto
{
    [Range(1, int.MaxValue)]
    public int OrderItemId { get; set; }

    [Required, MaxLength(500)]
    public string Reason { get; set; } = string.Empty;
}

[ApiController]
[Route("api/returns")]
public sealed class ReturnsController : ControllerBase
{
    private readonly ReturnService service;
    public ReturnsController(ReturnService service) => this.service = service;

    [HttpPost]
    [RequireRole(UserRole.Customer)]
    [ProducesResponseType(201)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    public async Task<IActionResult> RequestReturn(
        [FromBody] CreateReturnDto input, CancellationToken ct)
    {
        if (HttpContext.Items[AuthConstants.CurrentUserItemKey] is not User user)
            return Unauthorized();
        var r = await service.RequestAsync(user.Id, input.OrderItemId,
            input.Reason, ct);
        return r.Outcome switch
        {
            ReturnOutcome.Created => StatusCode(201,
                new { returnId = r.Id, status = "Requested" }),
            ReturnOutcome.Missing => NotFound(),
            ReturnOutcome.Duplicate => Conflict(new
            {
                message = "A return already exists for this order item."
            }),
            ReturnOutcome.Forbidden => StatusCode(403),
            ReturnOutcome.NotDelivered => BadRequest("Delivery required."),
            ReturnOutcome.OutsideWindow => BadRequest("Outside return window."),
            _ => throw new InvalidOperationException()
        };
    }
}