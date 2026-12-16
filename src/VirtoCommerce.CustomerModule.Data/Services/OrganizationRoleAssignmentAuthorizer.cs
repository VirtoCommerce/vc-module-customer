using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using VirtoCommerce.CustomerModule.Core;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Settings;

namespace VirtoCommerce.CustomerModule.Data.Services;

public class OrganizationRoleAssignmentAuthorizer(
    Func<RoleManager<Role>> roleManagerFactory,
    ISettingsManager settingsManager,
    IUserSecurityChangeAuthorizer userSecurityChangeAuthorizer) : IOrganizationRoleAssignmentAuthorizer
{
    /// <summary>
    /// Organization and membership roles apply to the members of an organization: customer accounts.
    /// </summary>
    protected virtual string MemberAccountType => nameof(UserType.Customer);

    public virtual Task<RoleAssignmentCheckResult> CheckOrganizationRolesAsync(ClaimsPrincipal principal, IEnumerable<string> storedRoleIds, IEnumerable<string> newRoleIds)
    {
        return CheckAsync(principal, storedRoleIds, newRoleIds, ModuleConstants.Settings.General.OrganizationRolesWhitelist, "organizations");
    }

    public virtual Task<RoleAssignmentCheckResult> CheckMembershipRolesAsync(ClaimsPrincipal principal, IEnumerable<string> storedRoleIds, IEnumerable<string> newRoleIds)
    {
        return CheckAsync(principal, storedRoleIds, newRoleIds, ModuleConstants.Settings.General.MembershipRolesWhitelist, "organization memberships");
    }

    public virtual Task<IList<string>> GetAllowedOrganizationRoleIdsAsync()
    {
        return GetWhitelistAsync(ModuleConstants.Settings.General.OrganizationRolesWhitelist);
    }

    protected virtual async Task<RoleAssignmentCheckResult> CheckAsync(
        ClaimsPrincipal principal,
        IEnumerable<string> storedRoleIds,
        IEnumerable<string> newRoleIds,
        SettingDescriptor whitelist,
        string target)
    {
        var stored = ToSet(storedRoleIds);
        var requested = ToSet(newRoleIds);
        var added = requested.Except(stored, StringComparer.OrdinalIgnoreCase).ToList();
        var removed = stored.Except(requested, StringComparer.OrdinalIgnoreCase).ToList();

        var result = new RoleAssignmentCheckResult();
        if (added.Count == 0 && removed.Count == 0)
        {
            return result;
        }

        var allowedRoleIds = await GetWhitelistAsync(whitelist);
        using var roleManager = roleManagerFactory();

        foreach (var roleId in added)
        {
            var role = await roleManager.FindByIdAsync(roleId);
            if (role == null)
            {
                result.Errors.Add($"Role '{roleId}' is not found.");
            }
            else if (allowedRoleIds.Count > 0 && !allowedRoleIds.IsRoleAllowed(role))
            {
                result.Errors.Add($"Role '{role.Name}' is not allowed for {target}.");
            }
            else
            {
                AddDenialReasons(result, principal, role);
            }
        }

        foreach (var roleId in removed)
        {
            // A role that no longer exists grants nothing, so removing it changes no access
            var role = await roleManager.FindByIdAsync(roleId);
            if (role != null)
            {
                AddDenialReasons(result, principal, role);
            }
        }

        return result;
    }

    protected virtual void AddDenialReasons(RoleAssignmentCheckResult result, ClaimsPrincipal principal, Role role)
    {
        foreach (var reason in userSecurityChangeAuthorizer.GetRoleDenialReasons(principal, role, MemberAccountType, MemberAccountType))
        {
            result.DenialReasons.Add(reason);
        }
    }

    /// <summary>
    /// The whitelist saved in the platform settings. The descriptor's default values (for example the default membership roles
    /// offered in invitations) do not limit roles saved through the API: only a list an administrator saved does.
    /// </summary>
    protected virtual async Task<IList<string>> GetWhitelistAsync(SettingDescriptor descriptor)
    {
        var setting = await settingsManager.GetObjectSettingAsync(descriptor.Name);
        if (setting?.Id == null)
        {
            return [];
        }

        return (setting.AllowedValues ?? [])
            .Select(x => x?.ToString())
            .Where(x => !x.IsNullOrEmpty())
            .ToList();
    }

    private static HashSet<string> ToSet(IEnumerable<string> roleIds)
    {
        return (roleIds ?? []).Where(x => !x.IsNullOrEmpty()).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
