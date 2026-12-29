using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models.Enums;

namespace OnlineTechStore.Api.Controllers;

[ApiController]
[Route("api/demo")]
public sealed class DemoLoginController(AppDbContext db, IWebHostEnvironment environment) : ControllerBase
{
    public sealed record DemoLoginInput(string? Username, string? Password);

    // Public demo account selection only. Does not issue a session or token.
    [HttpPost("login")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Login([FromBody] DemoLoginInput input, CancellationToken ct)
    {
        if (!environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
            return NotFound();

        if (string.IsNullOrWhiteSpace(input.Username) || string.IsNullOrWhiteSpace(input.Password))
            return BadRequest(new { error = "Enter a demo username and password." });

        string name;
        UserRole expectedRole;
        switch (input.Username.Trim().ToLowerInvariant(), input.Password)
        {
            case ("alice", "demo-alice"):
                name = DbSeeder.DefaultCustomerName;
                expectedRole = UserRole.Customer;
                break;
            case ("sam", "demo-sam"):
                name = DbSeeder.DefaultStaffName;
                expectedRole = UserRole.Staff;
                break;
            default:
                return Unauthorized(new { error = "Invalid demo credentials." });
        }

        var matches = await db.Users.AsNoTracking()
            .Where(u => u.Name == name)
            .Select(u => new { u.Id, u.Name, u.Role })
            .Take(2)
            .ToListAsync(ct);

        if (matches.Count != 1 || matches[0].Role != expectedRole)
            return Unauthorized(new { error = "Invalid demo credentials." });

        var user = matches[0];
        return Ok(new { userId = user.Id, name = user.Name, role = user.Role.ToString() });
    }
}
