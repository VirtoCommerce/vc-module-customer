using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using VirtoCommerce.CustomerModule.Core;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Model.Search;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Security.Authorization;

namespace VirtoCommerce.CustomerModule.Web.Authorization
{
    /// <summary>
    /// Authorizes callers whose customer permission is limited by <see cref="AssociatedOrganizationsOnlyScope"/>.
    /// A member is checked against its stored state (loaded by Id), not only against the state sent by the caller.
    /// </summary>
    public sealed class
        CustomerAuthorizationHandler : PermissionAuthorizationHandlerBase<CustomerAuthorizationRequirement>
    {
        private readonly MvcNewtonsoftJsonOptions _jsonOptions;
        private readonly Func<UserManager<ApplicationUser>> _userManagerFactory;
        private readonly IMemberService _memberService;
        private readonly IOrganizationMembershipSearchService _organizationMembershipSearchService;

        public CustomerAuthorizationHandler(IOptions<MvcNewtonsoftJsonOptions> jsonOptions,
            Func<UserManager<ApplicationUser>> userManagerFactory, IMemberService memberService,
            IOrganizationMembershipSearchService organizationMembershipSearchService)
        {
            _jsonOptions = jsonOptions.Value;
            _userManagerFactory = userManagerFactory;
            _memberService = memberService;
            _organizationMembershipSearchService = organizationMembershipSearchService;
        }

        protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context,
            CustomerAuthorizationRequirement requirement)
        {
            await base.HandleRequirementAsync(context, requirement);

            if (context.HasSucceeded)
            {
                return;
            }

            var userPermission = context.User.FindPermission(requirement.Permission, _jsonOptions.SerializerSettings);
            if (userPermission?.AssignedScopes.OfType<AssociatedOrganizationsOnlyScope>().Any() != true)
            {
                return;
            }

            var associatedOrganizationIds = await GetAssociatedOrganizationIdsAsync(context.User);

            // An empty scope grants nothing: it must never turn into "no filter".
            if (associatedOrganizationIds.Count == 0)
            {
                return;
            }

            if (await IsResourceInScopeAsync(context.Resource, associatedOrganizationIds))
            {
                context.Succeed(requirement);
            }
        }

        private async Task<IList<string>> GetAssociatedOrganizationIdsAsync(ClaimsPrincipal principal)
        {
            using var userManager = _userManagerFactory();
            var currentUser = await userManager.GetUserAsync(principal);
            if (string.IsNullOrEmpty(currentUser?.MemberId))
            {
                return [];
            }

            var currentContact = await _memberService.GetByIdAsync(currentUser.MemberId) as Contact;

            return currentContact?.AssociatedOrganizations ?? [];
        }

        private async Task<bool> IsResourceInScopeAsync(object resource, IList<string> scope)
        {
            switch (resource)
            {
                case MembersSearchCriteria criteria when criteria.MemberIds?.Length > 0:
                    return criteria.MemberIds.All(scope.ContainsIgnoreCase);
                case MembersSearchCriteria criteria:
                    criteria.ObjectIds = scope;
                    return true;
                case Member[] members:
                    foreach (var member in members)
                    {
                        if (!await IsMemberInScopeAsync(member, scope))
                        {
                            return false;
                        }
                    }

                    return true;
                case Member member:
                    return await IsMemberInScopeAsync(member, scope);
                default:
                    return false;
            }
        }

        private Task<bool> IsMemberInScopeAsync(Member member, IList<string> scope)
        {
            return member switch
            {
                Organization organization => Task.FromResult(scope.ContainsIgnoreCase(organization.Id)),
                Contact contact => IsContactInScopeAsync(contact, scope),
                _ => Task.FromResult(false),
            };
        }

        /// <summary>
        /// The stored contact must be reachable through the scope, the new state must stay reachable,
        /// every organization added or removed must be inside the scope,
        /// and the associated organizations (which define a scope) cannot be changed by a scoped caller.
        /// </summary>
        private async Task<bool> IsContactInScopeAsync(Contact contact, IList<string> scope)
        {
            var storedContact = await GetStoredContactAsync(contact);
            if (storedContact != null && !await IsStoredContactReachableAsync(storedContact, scope))
            {
                return false;
            }

            var storedRelations = GetRelations(storedContact);
            var newRelations = GetNewRelations(contact, storedRelations);

            return newRelations.OrganizationIds.Any(scope.ContainsIgnoreCase) &&
                   GetChangedIds(storedRelations.OrganizationIds, newRelations.OrganizationIds).All(scope.ContainsIgnoreCase) &&
                   GetChangedIds(storedRelations.AssociatedOrganizationIds, newRelations.AssociatedOrganizationIds).Count == 0;
        }

        private async Task<Contact> GetStoredContactAsync(Contact contact)
        {
            if (contact.IsTransient())
            {
                return null;
            }

            return await _memberService.GetByIdAsync(contact.Id, responseGroup: null, memberType: nameof(Contact)) as Contact;
        }

        private static (IList<string> OrganizationIds, IList<string> AssociatedOrganizationIds) GetRelations(Contact contact)
        {
            return (contact?.Organizations ?? [], contact?.AssociatedOrganizations ?? []);
        }

        /// <summary>
        /// Relations are saved only when at least one of the lists is sent; then a missing list means "empty".
        /// </summary>
        private static (IList<string> OrganizationIds, IList<string> AssociatedOrganizationIds) GetNewRelations(
            Contact contact, (IList<string> OrganizationIds, IList<string> AssociatedOrganizationIds) storedRelations)
        {
            if (contact.Organizations == null && contact.AssociatedOrganizations == null)
            {
                return storedRelations;
            }

            return (contact.Organizations ?? [], contact.AssociatedOrganizations ?? []);
        }

        /// <summary>
        /// An organization gives access to a stored contact only when the contact's membership in it
        /// is not pending or ended (Invited, Rejected, Deleted). Contacts without memberships are checked by their organizations only.
        /// </summary>
        private async Task<bool> IsStoredContactReachableAsync(Contact contact, IList<string> scope)
        {
            var organizationIds = (contact.Organizations ?? []).Where(scope.ContainsIgnoreCase).ToList();
            if (organizationIds.Count == 0)
            {
                return false;
            }

            var userIds = (contact.SecurityAccounts ?? []).Select(x => x.Id).Where(x => !string.IsNullOrEmpty(x)).ToList();
            if (userIds.Count == 0)
            {
                return true;
            }

            var memberships = await _organizationMembershipSearchService.SearchAllNoCloneAsync(new OrganizationMembershipSearchCriteria
            {
                UserIds = userIds,
                OrganizationIds = organizationIds,
            });

            return organizationIds.Any(organizationId =>
            {
                var organizationMemberships = memberships.Where(x => x.OrganizationId.EqualsIgnoreCase(organizationId)).ToList();

                return organizationMemberships.Count == 0 ||
                       organizationMemberships.Any(x => !ModuleConstants.MembershipStatuses.IsBlocking(
                           OrganizationMembership.ResolveEffectiveStatus(x.Status, contact.Status)));
            });
        }

        private static HashSet<string> GetChangedIds(IEnumerable<string> oldIds, IEnumerable<string> newIds)
        {
            var oldSet = new HashSet<string>(oldIds.Where(x => !string.IsNullOrEmpty(x)), StringComparer.OrdinalIgnoreCase);
            var newSet = new HashSet<string>(newIds.Where(x => !string.IsNullOrEmpty(x)), StringComparer.OrdinalIgnoreCase);
            newSet.SymmetricExceptWith(oldSet);

            return newSet;
        }
    }
}
