using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CustomerModule.Web.Controllers.Api;

internal static class RoleAssignmentResults
{
    /// <summary>
    /// The error response for a refused change of organization or membership roles, or null when the change is allowed:
    /// 400 with the roles that cannot be assigned, 403 with the reasons the caller may not make the change.
    /// </summary>
    public static ActionResult GetErrorResult(this ControllerBase controller, RoleAssignmentCheckResult result)
    {
        if (!result.IsValid)
        {
            return controller.BadRequest(new SecurityResult { Succeeded = false, Errors = result.Errors });
        }

        return result.IsAllowed
            ? null
            : controller.StatusCode(StatusCodes.Status403Forbidden, new SecurityResult { Succeeded = false, Errors = result.DenialReasons });
    }
}
