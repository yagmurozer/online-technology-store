using Microsoft.AspNetCore.Mvc;
using OnlineTechStore.Api.Models.Enums;

namespace OnlineTechStore.Api.Auth
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
    public sealed class RequireRoleAttribute : TypeFilterAttribute
    {
        public RequireRoleAttribute(params UserRole[] allowedRoles)
            : base(typeof(RequireRoleFilter))
        {
            Arguments = new object[] { allowedRoles };
        }
    }
}
