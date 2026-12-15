using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.CustomerModule.Core;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using OrgMembershipPermissions = VirtoCommerce.CustomerModule.Core.ModuleConstants.Security.OrganizationMembershipPermissions;

namespace VirtoCommerce.CustomerModule.Web.Controllers.Api;

[Authorize]
[Route("api/customer/organization-memberships")]
public class OrganizationMembershipController(
    IOrganizationMembershipService membershipService,
    IOrganizationMembershipSearchService membershipSearchService) : Controller
{
    /// <summary>Returns the count of organization memberships for a user (lightweight — for widget counters).</summary>
    [HttpGet("user/{userId}/count")]
    [Authorize(OrgMembershipPermissions.Read)]
    public async Task<ActionResult> CountByUserId([FromRoute] string userId)
    {
        // Take = 0 returns only the TotalCount (no entities are loaded).
        var result = await membershipSearchService.SearchAsync(
            new OrganizationMembershipSearchCriteria { UserId = userId, Take = 0 });

        return Ok(new { count = result.TotalCount });
    }

    /// <summary>Returns paginated organization memberships.</summary>
    [HttpPost("search")]
    [Authorize(OrgMembershipPermissions.Read)]
    public async Task<ActionResult<OrganizationMembershipSearchResult>> Search([FromBody] OrganizationMembershipSearchCriteria criteria)
    {
        if (criteria.UserId.IsNullOrEmpty() &&
            criteria.UserIds.IsNullOrEmpty() &&
            criteria.OrganizationId.IsNullOrEmpty() &&
            criteria.OrganizationIds.IsNullOrEmpty() &&
            criteria.ObjectIds.IsNullOrEmpty())
        {
            return BadRequest("At least one scoping filter (UserId, UserIds, OrganizationId, or OrganizationIds) is required.");
        }

        var result = await membershipSearchService.SearchAsync(criteria);

        return Ok(result);
    }

    /// <summary>Returns the membership record for a specific user/organization pair.</summary>
    [HttpGet("user/{userId}/org/{organizationId}")]
    [Authorize(OrgMembershipPermissions.Read)]
    public async Task<ActionResult<OrganizationMembership>> GetByUserAndOrg(
        [FromRoute] string userId,
        [FromRoute] string organizationId)
    {
        var result = (await membershipSearchService.SearchAsync(new OrganizationMembershipSearchCriteria
        {
            UserId = userId,
            OrganizationId = organizationId,
            Take = 1,
        })).Results.FirstOrDefault();

        return result != null ? Ok(result) : NotFound();
    }

    /// <summary>Returns a single membership record by ID.</summary>
    [HttpGet("{id}")]
    [Authorize(OrgMembershipPermissions.Read)]
    public async Task<ActionResult<OrganizationMembership>> GetById([FromRoute] string id)
    {
        var result = (await membershipService.GetAsync([id])).FirstOrDefault();

        return result != null ? Ok(result) : NotFound();
    }

    /// <summary>Creates a new organization membership.</summary>
    [HttpPost]
    [Authorize(OrgMembershipPermissions.Create)]
    public async Task<ActionResult<OrganizationMembership>> Create([FromBody] OrganizationMembership membership)
    {
        membership.Id = null;

        var roleCheckResult = await CheckRoleChangesAsync([], membership);
        if (roleCheckResult != null)
        {
            return roleCheckResult;
        }

        await membershipService.SaveChangesAsync([membership]);
        var createdMembership = (await membershipService.GetAsync([membership.Id])).FirstOrDefault();

        return Ok(createdMembership);
    }

    /// <summary>Updates an existing organization membership.</summary>
    [HttpPut("{id}")]
    [Authorize(OrgMembershipPermissions.Update)]
    public async Task<ActionResult<OrganizationMembership>> Update(
        [FromRoute] string id,
        [FromBody] OrganizationMembership membership)
    {
        var existing = (await membershipService.GetAsync([id])).FirstOrDefault();
        if (existing == null)
        {
            return NotFound();
        }

        if (!membership.Status.IsNullOrEmpty() &&
            membership.Status != existing.Status &&
            !ModuleConstants.MembershipStatuses.ManuallySelectableStatuses.Contains(membership.Status))
        {
            return BadRequest($"Status must be one of: {string.Join(", ", ModuleConstants.MembershipStatuses.ManuallySelectableStatuses)}.");
        }

        // A membership always stays with its user and organization.
        membership.Id = id;
        membership.UserId = existing.UserId;
        membership.OrganizationId = existing.OrganizationId;

        var roleCheckResult = await CheckRoleChangesAsync(existing.Roles, membership);
        if (roleCheckResult != null)
        {
            return roleCheckResult;
        }

        await membershipService.SaveChangesAsync([membership]);

        return Ok(membership);
    }

    /// <summary>
    /// Membership roles add permissions to the member's token in the organization, so changing them needs the right to assign
    /// those roles. Returns null when the change is allowed.
    /// </summary>
    private async Task<ActionResult> CheckRoleChangesAsync(IEnumerable<OrganizationMembershipRole> storedRoles, OrganizationMembership membership)
    {
        if (membership.Roles == null)
        {
            return null;
        }

        var storedRoleIds = (storedRoles ?? []).Select(x => x.RoleId).ToList();
        var newRoleIds = membership.Roles.Select(x => x.RoleId).ToList();
        if (storedRoleIds.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(newRoleIds))
        {
            return null;
        }

        var roleAuthorizer = HttpContext.RequestServices.GetRequiredService<IOrganizationRoleAssignmentAuthorizer>();
        var result = await roleAuthorizer.CheckMembershipRolesAsync(User, storedRoleIds, newRoleIds);

        if (!result.IsValid)
        {
            return BadRequest(string.Join(" ", result.Errors));
        }

        return result.IsAllowed ? null : Forbid();
    }

    /// <summary>Locks a membership — user cannot sign in to this organization.</summary>
    [HttpPost("{id}/lock")]
    [Authorize(OrgMembershipPermissions.Update)]
    public async Task<ActionResult<OrganizationMembership>> Lock(
        [FromRoute] string id,
        [FromBody] LockMembershipRequest request = null)
    {
        return Ok(await membershipService.LockAsync(id, request?.LockoutEnd));
    }

    /// <summary>Unlocks a membership.</summary>
    [HttpPost("{id}/unlock")]
    [Authorize(OrgMembershipPermissions.Update)]
    public async Task<ActionResult<OrganizationMembership>> Unlock([FromRoute] string id)
    {
        return Ok(await membershipService.UnlockAsync(id));
    }

    /// <summary>Deletes organization memberships by IDs.</summary>
    [HttpDelete]
    [Authorize(OrgMembershipPermissions.Delete)]
    [ProducesResponseType(typeof(void), StatusCodes.Status204NoContent)]
    public async Task<ActionResult> Delete([FromQuery] string[] ids)
    {
        await membershipService.DeleteAsync(ids);

        return NoContent();
    }
}
