using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using VirtoCommerce.CustomerModule.Core;
using VirtoCommerce.CustomerModule.Core.Extensions;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CustomerModule.Data.Services;

public class OrganizationAccessService(
    IMemberService memberService,
    IOrganizationMembershipSearchService organizationMembershipSearchService,
    Func<RoleManager<Role>> roleManagerFactory,
    IOrganizationRoleAssignmentAuthorizer roleAssignmentAuthorizer)
    : IOrganizationAccessService
{
    public virtual async Task<string> ResolveOrganizationIdAsync(string userId, Member member)
    {
        if (member is not IHasOrganizations contact)
        {
            return null;
        }

        var organizations = contact.Organizations ?? [];
        var accessibleOrganizations = await GetAccessibleOrganizationIdsAsync(userId, member, organizations);

        if (!contact.CurrentOrganizationId.IsNullOrEmpty() &&
            accessibleOrganizations.Contains(contact.CurrentOrganizationId, StringComparer.OrdinalIgnoreCase))
        {
            return contact.CurrentOrganizationId;
        }

        if (!contact.DefaultOrganizationId.IsNullOrEmpty() &&
            accessibleOrganizations.Contains(contact.DefaultOrganizationId, StringComparer.OrdinalIgnoreCase))
        {
            return contact.DefaultOrganizationId;
        }

        return accessibleOrganizations.FirstOrDefault();
    }

    public virtual async Task<bool> IsActiveMemberAsync(string userId, string memberId, string organizationId)
    {
        if (userId.IsNullOrEmpty())
        {
            return false;
        }

        var member = await GetMemberAsync(memberId);

        if (!GetOrganizationIds(member).ContainsIgnoreCase(organizationId))
        {
            return false;
        }

        var accessibleOrganizationIds = await GetAccessibleOrganizationIdsAsync(userId, member, [organizationId]);

        return accessibleOrganizationIds.Count > 0;
    }

    public virtual async Task<IReadOnlyCollection<string>> GetAccessibleOrganizationIdsAsync(string userId, Member member, IList<string> organizationIds)
    {
        if (string.IsNullOrEmpty(userId) || organizationIds.IsNullOrEmpty())
        {
            return organizationIds?.ToList() ?? [];
        }

        var membershipByOrgId = await GetMembershipByOrganizationIdAsync(userId, organizationIds);

        return organizationIds
            .Where(orgId =>
            {
                membershipByOrgId.TryGetValue(orgId, out var membership);

                if (membership?.IsCurrentlyLocked == true)
                {
                    return false;
                }

                var effectiveStatus = OrganizationMembership.ResolveEffectiveStatus(membership?.Status, member?.Status);

                return !ModuleConstants.MembershipStatuses.IsBlocking(effectiveStatus);
            })
            .ToList();
    }

    public virtual async Task<IList<string>> GetPermittedOrganizationIdsAsync(string userId, string memberId, string permissionName)
    {
        var member = await GetMemberAsync(memberId);
        var organizationIds = GetOrganizationIds(member);

        if (userId.IsNullOrEmpty() || organizationIds.Count == 0)
        {
            return [];
        }

        var membershipByOrganizationId = await GetMembershipByOrganizationIdAsync(userId, organizationIds);
        var permittedOrganizationIds = new List<string>();

        foreach (var organizationId in organizationIds)
        {
            var membership = membershipByOrganizationId.GetValueOrDefault(organizationId);
            var roleIds = await GetOrganizationScopedRoleIdsAsync(member, organizationId, membership);

            if (await HasPermissionAsync(roleIds, permissionName))
            {
                permittedOrganizationIds.Add(organizationId);
            }
        }

        return permittedOrganizationIds;
    }

    public virtual async Task<IList<string>> GetOrganizationScopedRoleIdsAsync(string userId, string memberId, string organizationId)
    {
        if (userId.IsNullOrEmpty())
        {
            return [];
        }

        var member = await GetMemberAsync(memberId);
        var membership = await organizationMembershipSearchService.GetMembershipAsync(userId, organizationId);

        return await GetOrganizationScopedRoleIdsAsync(member, organizationId, membership);
    }

    protected virtual async Task<IList<string>> GetOrganizationScopedRoleIdsAsync(Member member, string organizationId, OrganizationMembership membership)
    {
        if (membership?.IsCurrentlyLocked == true)
        {
            return [];
        }

        var effectiveStatus = OrganizationMembership.ResolveEffectiveStatus(membership?.Status, member?.Status);
        if (ModuleConstants.MembershipStatuses.IsBlocking(effectiveStatus))
        {
            return [];
        }

        var isMemberOfOrg = (member as IHasOrganizations)?.Organizations?.ContainsIgnoreCase(organizationId) == true;
        if (membership == null && !isMemberOfOrg)
        {
            return [];
        }

        var orgScopedRoles = await organizationMembershipSearchService.GetRolesByUserAndOrgAsync(organizationId, membership);
        var notAllowedRoleIds = await GetNotAllowedOrganizationRoleIdsAsync(organizationId, membership);

        return orgScopedRoles
            .Select(r => r.RoleId)
            .Where(x => !notAllowedRoleIds.Contains(x))
            .ToList();
    }

    private async Task<Member> GetMemberAsync(string memberId)
    {
        return memberId.IsNullOrEmpty()
            ? null
            : await memberService.GetByIdAsync(memberId);
    }

    private static IList<string> GetOrganizationIds(Member member)
    {
        return (member as IHasOrganizations)?.Organizations ?? [];
    }

    private async Task<Dictionary<string, OrganizationMembership>> GetMembershipByOrganizationIdAsync(string userId, IList<string> organizationIds)
    {
        var criteria = new OrganizationMembershipSearchCriteria
        {
            UserId = userId,
            OrganizationIds = organizationIds,
        };

        var memberships = await organizationMembershipSearchService.SearchAllNoCloneAsync(criteria);

        return memberships
            .Where(x => x.OrganizationId != null)
            .GroupBy(x => x.OrganizationId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
    }

    private async Task<bool> HasPermissionAsync(IList<string> roleIds, string permissionName)
    {
        if (roleIds.Count == 0)
        {
            return false;
        }

        using var roleManager = roleManagerFactory();

        foreach (var roleId in roleIds)
        {
            var role = await roleManager.FindByIdAsync(roleId);

            if (role?.Permissions?.Any(x => HasOrganizationScope(x, permissionName)) == true)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasOrganizationScope(Permission permission, string permissionName)
    {
        return permission.Name.EqualsIgnoreCase(permissionName) &&
               permission.AssignedScopes?.OfType<OrganizationScope>().Any() == true;
    }

    /// <summary>
    /// Roles of the organization that Customer.OrganizationRolesWhitelist (when saved) does not allow. They give no permissions,
    /// unless the membership itself has the role. The list is matched on the role id and on the name of the role in the role
    /// manager, never on the role name stored with the organization, which the client writes.
    /// </summary>
    private async Task<HashSet<string>> GetNotAllowedOrganizationRoleIdsAsync(string organizationId, OrganizationMembership membership)
    {
        var allowedRoleIds = await roleAssignmentAuthorizer.GetAllowedOrganizationRoleIdsAsync();
        if (allowedRoleIds.IsNullOrEmpty())
        {
            return [];
        }

        var organization = await memberService.GetByIdAsync(organizationId, memberType: nameof(Organization)) as Organization;
        var membershipRoleIds = (membership?.Roles ?? []).Select(x => x.RoleId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidateRoleIds = (organization?.Roles ?? [])
            .Select(x => x.RoleId)
            .Where(x => !string.IsNullOrEmpty(x) && !membershipRoleIds.Contains(x) && !allowedRoleIds.Contains(x, StringComparer.OrdinalIgnoreCase))
            .ToList();

        return await GetRolesNotAllowedByNameAsync(candidateRoleIds, allowedRoleIds);
    }

    /// <summary>
    /// The roles among <paramref name="roleIds"/> whose own name (from the role manager) is not on <paramref name="allowedRoleIds"/>.
    /// </summary>
    private async Task<HashSet<string>> GetRolesNotAllowedByNameAsync(List<string> roleIds, IList<string> allowedRoleIds)
    {
        var notAllowedRoleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (roleIds.Count == 0)
        {
            return notAllowedRoleIds;
        }

        using var roleManager = roleManagerFactory();
        foreach (var roleId in roleIds)
        {
            var role = await roleManager.FindByIdAsync(roleId);
            if (role == null || !allowedRoleIds.Contains(role.Name, StringComparer.OrdinalIgnoreCase))
            {
                notAllowedRoleIds.Add(roleId);
            }
        }

        return notAllowedRoleIds;
    }
}
