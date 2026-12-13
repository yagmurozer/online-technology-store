using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using OnlineTechStore.Api.Auth;
using OnlineTechStore.Api.Models;
using OnlineTechStore.Api.Models.Enums;
using OnlineTechStore.Tests.Infrastructure;

namespace OnlineTechStore.Tests;

/// <summary>
/// Automated tests verifying simulated X-User-Id caller authentication and role enforcement (DEV-05).
/// </summary>
public class RequireRoleFilterTests
{
    private static AuthorizationFilterContext CreateFilterContext(string? userIdHeader = null)
    {
        var httpContext = new DefaultHttpContext();
        if (userIdHeader is not null)
        {
            httpContext.Request.Headers[AuthConstants.UserIdHeaderName] = userIdHeader;
        }

        var actionContext = new ActionContext(
            httpContext,
            new RouteData(),
            new ActionDescriptor());

        return new AuthorizationFilterContext(actionContext, new List<IFilterMetadata>());
    }

    [Fact]
    public async Task MissingHeader_Returns401Unauthorized()
    {
        using var factory = new TestDbContextFactory();
        using var dbContext = factory.CreateContext();
        var filter = new RequireRoleFilter(dbContext, new[] { UserRole.Staff });
        var filterContext = CreateFilterContext();

        await filter.OnAuthorizationAsync(filterContext);

        var result = Assert.IsType<UnauthorizedObjectResult>(filterContext.Result);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
    }

    [Fact]
    public async Task UnknownUserId_Returns401Unauthorized()
    {
        using var factory = new TestDbContextFactory();
        using var dbContext = factory.CreateContext();
        var filter = new RequireRoleFilter(dbContext, new[] { UserRole.Staff });
        var filterContext = CreateFilterContext("999");

        await filter.OnAuthorizationAsync(filterContext);

        var result = Assert.IsType<UnauthorizedObjectResult>(filterContext.Result);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
    }

    [Fact]
    public async Task CustomerCallingStaffOnlyAction_Returns403Forbidden()
    {
        using var factory = new TestDbContextFactory();
        int customerId;

        using (var setupContext = factory.CreateContext())
        {
            var customer = new User { Name = "Alice", Role = UserRole.Customer };
            setupContext.Users.Add(customer);
            await setupContext.SaveChangesAsync();
            customerId = customer.Id;
        }

        using var dbContext = factory.CreateContext();
        var filter = new RequireRoleFilter(dbContext, new[] { UserRole.Staff });
        var filterContext = CreateFilterContext(customerId.ToString());

        await filter.OnAuthorizationAsync(filterContext);

        var result = Assert.IsType<ObjectResult>(filterContext.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
    }

    [Fact]
    public async Task StaffCallingStaffOnlyAction_AllowsRequestAndSetsCurrentUser()
    {
        using var factory = new TestDbContextFactory();
        int staffId;

        using (var setupContext = factory.CreateContext())
        {
            var staff = new User { Name = "Bob", Role = UserRole.Staff };
            setupContext.Users.Add(staff);
            await setupContext.SaveChangesAsync();
            staffId = staff.Id;
        }

        using var dbContext = factory.CreateContext();
        var filter = new RequireRoleFilter(dbContext, new[] { UserRole.Staff });
        var filterContext = CreateFilterContext(staffId.ToString());

        await filter.OnAuthorizationAsync(filterContext);

        // Null result means the filter allowed the request to proceed to the action
        Assert.Null(filterContext.Result);
        var currentUser = filterContext.HttpContext.GetCurrentUser();
        Assert.NotNull(currentUser);
        Assert.Equal(staffId, currentUser.Id);
        Assert.Equal(UserRole.Staff, currentUser.Role);
    }
}
