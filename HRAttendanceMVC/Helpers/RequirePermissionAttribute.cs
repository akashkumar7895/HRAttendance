using HRAttendanceMVC.Domain.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HRAttendanceMVC.Helpers
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
    public class RequirePermissionAttribute : Attribute, IAuthorizationFilter
    {
        private readonly string _permission;
        private readonly PermissionConstants.PermissionAccess _access;

        public RequirePermissionAttribute(
            string permission,
            PermissionConstants.PermissionAccess access = PermissionConstants.PermissionAccess.Any)
        {
            _permission = permission;
            _access = access;
        }

        public void OnAuthorization(AuthorizationFilterContext context)
        {
            var user = context.HttpContext.User;
            if (user.Identity?.IsAuthenticated != true)
            {
                context.Result = new ChallengeResult();
                return;
            }

            if (!PermissionConstants.HasPermission(user, _permission, _access))
            {
                context.Result = new ForbidResult();
            }
        }
    }
}
