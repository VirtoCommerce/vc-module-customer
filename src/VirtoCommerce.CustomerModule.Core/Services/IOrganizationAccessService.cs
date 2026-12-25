using System.Collections.Generic;
using System.Threading.Tasks;
using VirtoCommerce.CustomerModule.Core.Model;

namespace VirtoCommerce.CustomerModule.Core.Services;

public interface IOrganizationAccessService
{
    /// <summary>
    /// Returns the member's current organization, or the default one, or the first one: the first of them that is accessible to the user.
    /// </summary>
    Task<string> ResolveOrganizationIdAsync(string userId, Member member);

    /// <summary>
    /// Returns true if the user belongs to the organization and is not locked, invited, rejected or deleted there.
    /// </summary>
    Task<bool> IsActiveMemberAsync(string userId, string memberId, string organizationId);

    /// <summary>
    /// Returns those of the given organizations where the user is not locked, invited, rejected or deleted.
    /// </summary>
    Task<IReadOnlyCollection<string>> GetAccessibleOrganizationIdsAsync(string userId, Member member, IList<string> organizationIds);

    /// <summary>
    /// Returns the ids of the user's organizations whose roles give the user the permission with <see cref="OrganizationScope"/>.
    /// An organization where the user is locked, invited, rejected or deleted is not returned.
    /// </summary>
    Task<IList<string>> GetPermittedOrganizationIdsAsync(string userId, string memberId, string permissionName);

    /// <summary>
    /// Returns the ids of the roles that the user has only inside the organization: the roles of the organization and of the user's membership.
    /// </summary>
    Task<IList<string>> GetOrganizationScopedRoleIdsAsync(string userId, string memberId, string organizationId);
}
