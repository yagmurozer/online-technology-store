using OnlineTechStore.Api.Models;

namespace OnlineTechStore.Api.Auth
{
    /// <summary>
    /// Constants and helper extensions for simulated caller identification via X-User-Id header.
    /// </summary>
    public static class AuthConstants
    {
        public const string UserIdHeaderName = "X-User-Id";
        public const string CurrentUserItemKey = "CurrentUser";

        /// <summary>
        /// Returns the authenticated User resolved by RequireRoleFilter for the current HTTP request.
        /// </summary>
        public static User? GetCurrentUser(this HttpContext httpContext)
        {
            return httpContext.Items.TryGetValue(CurrentUserItemKey, out var value)
                ? value as User
                : null;
        }
    }
}
