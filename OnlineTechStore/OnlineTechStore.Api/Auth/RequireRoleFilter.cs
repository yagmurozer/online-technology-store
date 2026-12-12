using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Data;
using OnlineTechStore.Api.Models.Enums;

namespace OnlineTechStore.Api.Auth
{
    public sealed class RequireRoleFilter : IAsyncAuthorizationFilter
    {
        private readonly AppDbContext _dbContext;
        private readonly UserRole[] _allowedRoles;

        public RequireRoleFilter(AppDbContext dbContext, UserRole[] allowedRoles)
        {
            _dbContext = dbContext;
            _allowedRoles = allowedRoles;
        }

        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            // Validate that X-User-Id header exists and contains a positive integer
            if (!context.HttpContext.Request.Headers.TryGetValue(AuthConstants.UserIdHeaderName, out var headerValues) ||
                !int.TryParse(headerValues.ToString(), out var userId) ||
                userId <= 0)
            {
                context.Result = new UnauthorizedObjectResult(new
                {
                    error = $"Missing or invalid {AuthConstants.UserIdHeaderName} header."
                });
                return;
            }

            // Look up the caller in the Users table
            var user = await _dbContext.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == userId);

            if (user is null)
            {
                context.Result = new UnauthorizedObjectResult(new
                {
                    error = $"User with ID {userId} was not found."
                });
                return;
            }

            // Enforce role restrictions when specific roles are required
            if (_allowedRoles.Length > 0 && !_allowedRoles.Contains(user.Role))
            {
                context.Result = new ObjectResult(new
                {
                    error = "You do not have permission to perform this action."
                })
                {
                    StatusCode = StatusCodes.Status403Forbidden
                };
                return;
            }

            // Attach the resolved user so downstream controllers can identify the caller
            context.HttpContext.Items[AuthConstants.CurrentUserItemKey] = user;
        }
    }
}
