using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Security.Authorization;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.Claims;

namespace VirtoCommerce.CustomerModule.Data.Authorization;

public sealed class OrganizationLoginOnBehalfAuthorizationHandler(IOrganizationAccessService organizationAccessService)
    : AuthorizationHandler<LoginOnBehalfRequirement, ApplicationUser>
{
    // The principal has no organization claim here, so OrganizationIdRequestValidator checks the operator's current organization.
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, LoginOnBehalfRequirement requirement, ApplicationUser resource)
    {
        var operatorUserId = context.User.GetUserId();

        if (operatorUserId.IsNullOrEmpty() || !IsCustomer(resource))
        {
            return;
        }

        var operatorMemberId = context.User.FindFirstValue(MemberIdClaimType);
        var organizationIds = await organizationAccessService.GetPermittedOrganizationIdsAsync(operatorUserId, operatorMemberId, requirement.Permission);

        foreach (var organizationId in organizationIds)
        {
            if (await organizationAccessService.IsActiveMemberAsync(resource.Id, resource.MemberId, organizationId))
            {
                context.Succeed(requirement);
                return;
            }
        }
    }

    private static bool IsCustomer(ApplicationUser user)
    {
        return !user.IsAdministrator &&
               (user.UserType.IsNullOrEmpty() ||
                user.UserType.EqualsIgnoreCase(nameof(UserType.Customer)));
    }
}
