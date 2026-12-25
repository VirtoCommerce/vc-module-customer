using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;
using VirtoCommerce.CustomerModule.Core;
using VirtoCommerce.CustomerModule.Core.Extensions;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Security.SignInLog;
using VirtoCommerce.Platform.Security.OpenIddict;
using static OpenIddict.Abstractions.OpenIddictConstants.GrantTypes;
using static VirtoCommerce.CustomerModule.Core.ModuleConstants.Security;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.Claims;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.GrantTypes;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.Permissions;

namespace VirtoCommerce.CustomerModule.Data.OpenIddict;

public class OrganizationIdRequestValidator(
    IMemberService memberService,
    IOrganizationMembershipSearchService organizationMembershipSearchService,
    IOrganizationAccessService organizationAccessService,
    IHttpContextAccessor httpContextAccessor,
    Func<UserManager<ApplicationUser>> userManagerFactory) : ITokenRequestValidator
{
    public virtual int Priority { get; set; } = 50;

    public virtual async Task<IList<TokenResponse>> ValidateAsync(TokenRequestContext context)
    {
        if (context.User is null)
        {
            return [];
        }

        return IsLoginOnBehalf(context, out var operatorPrincipal)
            ? await ValidateLoginOnBehalfAsync(context, operatorPrincipal)
            : await ValidateOrganizationAsync(context);
    }

    private bool IsLoginOnBehalf(TokenRequestContext context, out ClaimsPrincipal operatorPrincipal)
    {
        if (context.Request.GrantType == Impersonate)
        {
            var isRevert = string.IsNullOrEmpty(context.Request.GetParameter("user_id")?.ToString());
            operatorPrincipal = isRevert ? null : httpContextAccessor.HttpContext?.User;
        }
        else
        {
            var hasOperator = !string.IsNullOrEmpty(context.Principal?.FindFirstValue(OperatorUserId));
            operatorPrincipal = hasOperator ? context.Principal : null;
        }

        return operatorPrincipal is not null;
    }

    private async Task<IList<TokenResponse>> ValidateLoginOnBehalfAsync(TokenRequestContext context, ClaimsPrincipal operatorPrincipal)
    {
        var permittedOrganizationIds = await GetPermittedOrganizationIdsAsync(operatorPrincipal);

        // An operator with the permission for a store may belong to no organization.
        if (permittedOrganizationIds.Count == 0)
        {
            return await ValidateOrganizationAsync(context);
        }

        var organizationId = operatorPrincipal.FindFirstValue(Claims.OrganizationId);
        var requestedOrganizationId = GetRequestedOrganizationId(context).EmptyToNull() ?? organizationId;

        var isOperatorAllowed = requestedOrganizationId.EqualsIgnoreCase(organizationId) &&
                                permittedOrganizationIds.ContainsIgnoreCase(organizationId);

        if (!isOperatorAllowed)
        {
            context.FailureReason = SignInFailureReason.NotAllowed;

            return [ErrorDescriber.InvalidOrganizationId(requestedOrganizationId)];
        }

        var member = await GetMemberAsync(context);
        var errors = await ValidateOrganizationAsync(context, member, organizationId, allowFallback: false);

        if (errors.Count == 0)
        {
            SetRequestedOrganizationId(context, organizationId);
        }

        return errors;
    }

    private async Task<IList<string>> GetPermittedOrganizationIdsAsync(ClaimsPrincipal operatorPrincipal)
    {
        var operatorUserId = operatorPrincipal.FindFirstValue(OperatorUserId).EmptyToNull() ?? operatorPrincipal.GetUserId();
        if (string.IsNullOrEmpty(operatorUserId))
        {
            return [];
        }

        using var userManager = userManagerFactory();
        var operatorUser = await userManager.FindByIdAsync(operatorUserId);

        return operatorUser is null
            ? []
            : await organizationAccessService.GetPermittedOrganizationIdsAsync(operatorUser.Id, operatorUser.MemberId, SecurityLoginOnBehalf);
    }

    private async Task<IList<TokenResponse>> ValidateOrganizationAsync(TokenRequestContext context)
    {
        var member = await GetMemberAsync(context);
        var organizationId = await GetOrganizationId(context, member);

        return string.IsNullOrEmpty(organizationId)
            ? []
            : await ValidateOrganizationAsync(context, member, organizationId, IsOrganizationFallbackAllowed(context));
    }

    private async Task<IList<TokenResponse>> ValidateOrganizationAsync(
        TokenRequestContext context, Member member, string organizationId, bool allowFallback)
    {
        var availableOrganizationIds = GetAvailableOrganizationIds(member);

        var error = availableOrganizationIds.Contains(organizationId)
            ? await ValidateOrganizationAccessAsync(context, member, allowFallback, organizationId, availableOrganizationIds)
            : await HandleUnavailableOrganizationAsync(context, member, allowFallback, organizationId, availableOrganizationIds);

        if (error is null)
        {
            return [];
        }

        context.FailureReason = SignInFailureReason.NotAllowed;

        return [error];
    }

    protected virtual bool IsOrganizationFallbackAllowed(TokenRequestContext context)
    {
        return context.Request.GrantType != RefreshToken ||
               string.IsNullOrEmpty(GetRequestedOrganizationId(context));
    }

    private async Task<TokenResponse> HandleUnavailableOrganizationAsync(
        TokenRequestContext context, Member member, bool allowFallback, string organizationId, IList<string> availableOrganizationIds)
    {
        if (!allowFallback)
        {
            return ErrorDescriber.InvalidOrganizationId(organizationId);
        }

        var accessibleOrganizationIds = await organizationAccessService.GetAccessibleOrganizationIdsAsync(context.User.Id, member, availableOrganizationIds);
        SetRequestedOrganizationId(context, accessibleOrganizationIds.FirstOrDefault());

        return null;
    }

    private async Task<TokenResponse> ValidateOrganizationAccessAsync(
        TokenRequestContext context,
        Member member,
        bool allowFallback,
        string organizationId,
        IList<string> availableOrganizationIds)
    {
        var membership = await organizationMembershipSearchService.GetMembershipAsync(context.User.Id, organizationId);

        var isLocked = membership != null && membership.IsCurrentlyLocked;
        var effectiveStatus = OrganizationMembership.ResolveEffectiveStatus(membership?.Status, member?.Status);
        var statusError = GetStatusError(effectiveStatus, organizationId);

        if (!isLocked && statusError is null)
        {
            return null;
        }

        // Locked/blocked in this one organization must not lock the user out of the others they belong to.
        if (allowFallback)
        {
            var accessibleOrganizationIds = await organizationAccessService.GetAccessibleOrganizationIdsAsync(context.User.Id, member, availableOrganizationIds);
            var fallbackOrganizationId = accessibleOrganizationIds.FirstOrDefault();

            if (!string.IsNullOrEmpty(fallbackOrganizationId))
            {
                SetRequestedOrganizationId(context, fallbackOrganizationId);
                return null;
            }

            if (isLocked)
            {
                SetRequestedOrganizationId(context, organizationId: null);
                return null;
            }
        }

        return isLocked ? ErrorDescriber.UserIsLockedInOrganization(organizationId) : statusError;
    }

    private static TokenResponse GetStatusError(string effectiveStatus, string organizationId)
    {
        return effectiveStatus switch
        {
            ModuleConstants.MembershipStatuses.Invited => ErrorDescriber.UserInvitationPendingInOrganization(organizationId),
            ModuleConstants.MembershipStatuses.Rejected => ErrorDescriber.UserIsRejectedInOrganization(organizationId),
            ModuleConstants.MembershipStatuses.Deleted => ErrorDescriber.UserIsRemovedFromOrganization(organizationId),
            _ => null,
        };
    }

    private async Task<string> GetOrganizationId(TokenRequestContext context, Member member)
    {
        var organizationId = GetRequestedOrganizationId(context);
        if (!string.IsNullOrEmpty(organizationId))
        {
            return organizationId;
        }

        organizationId = context.Principal?.FindFirstValue(Claims.OrganizationId);
        if (!string.IsNullOrEmpty(organizationId))
        {
            return organizationId;
        }

        return await organizationAccessService.ResolveOrganizationIdAsync(context.User.Id, member);
    }

    private static string GetRequestedOrganizationId(TokenRequestContext context)
    {
        return context.Request.GetParameter(Parameters.OrganizationId)?.ToString();
    }

    private static void SetRequestedOrganizationId(TokenRequestContext context, string organizationId)
    {
        context.Request.SetParameter(Parameters.OrganizationId, organizationId);
        context.Principal?.SetClaim(Claims.OrganizationId, organizationId);
    }

    private async Task<Member> GetMemberAsync(TokenRequestContext context)
    {
        var memberId = context.User.MemberId;

        return string.IsNullOrEmpty(memberId)
            ? null
            : await memberService.GetByIdAsync(memberId);
    }

    private static IList<string> GetAvailableOrganizationIds(Member member)
    {
        return member switch
        {
            Contact contact => contact.Organizations ?? [],
            Employee employee => employee.Organizations ?? [],
            _ => [],
        };
    }
}
