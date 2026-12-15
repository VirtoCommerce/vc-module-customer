using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using VirtoCommerce.CustomerModule.Core.Model;

namespace VirtoCommerce.CustomerModule.Core.Services;

/// <summary>
/// Checks changes of the roles stored on organizations and organization memberships. Those roles add their permissions
/// to the access token of the organization's members, so assigning or removing one is a change of access.
/// </summary>
public interface IOrganizationRoleAssignmentAuthorizer
{
    /// <summary>
    /// Checks a change of <see cref="Organization.Roles"/> from <paramref name="storedRoleIds"/> to <paramref name="newRoleIds"/>.
    /// Every added role must exist and be allowed by Customer.OrganizationRolesWhitelist (when set), and the principal must
    /// be allowed to assign or remove every added or removed role (platform:security:update:role).
    /// </summary>
    Task<RoleAssignmentCheckResult> CheckOrganizationRolesAsync(ClaimsPrincipal principal, IEnumerable<string> storedRoleIds, IEnumerable<string> newRoleIds);

    /// <summary>
    /// Checks a change of <see cref="OrganizationMembership.Roles"/>, with Customer.MembershipRolesWhitelist (when set).
    /// </summary>
    Task<RoleAssignmentCheckResult> CheckMembershipRolesAsync(ClaimsPrincipal principal, IEnumerable<string> storedRoleIds, IEnumerable<string> newRoleIds);

    /// <summary>
    /// Role ids or names of Customer.OrganizationRolesWhitelist; empty when every role is allowed.
    /// </summary>
    Task<IList<string>> GetAllowedOrganizationRoleIdsAsync();
}
