using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.Platform.Core.Caching;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CustomerModule.Data.Services
{
    public class MemberResolver(IMemberService memberService, Func<UserManager<ApplicationUser>> userManagerFactory, IRequestScopedCacheAccessor requestScopedCacheAccessor) : IMemberResolver
    {
        public virtual Task<Member> ResolveMemberByIdAsync(string userId)
        {
            if (string.IsNullOrEmpty(userId))
            {
                throw new ArgumentNullException(nameof(userId));
            }

            // Per-request cache: getFullCart resolves the same shopper's userId many times per request,
            // and each uncached call constructs a fresh CustomUserManager, which takes a process-global
            // Meter lock unconditionally (.NET 9 UserManagerMetrics) -> lock convoy under load.
            // Depend on the accessor, never on IRequestScopedCache itself: this service is Transient but its
            // consumers are not, and the DI scope validator cannot see a Scoped dependency captured that way.
            var requestCache = requestScopedCacheAccessor?.Cache;
            if (requestCache is null)
            {
                // No ambient request scope (e.g. background job) - nothing to scope the cache to.
                return ResolveMemberByIdInternalAsync(userId);
            }

            return requestCache.GetOrAddAsync($"{nameof(MemberResolver)}:{userId}", () => ResolveMemberByIdInternalAsync(userId));
        }

        private async Task<Member> ResolveMemberByIdInternalAsync(string userId)
        {
            using var userManager = userManagerFactory();
            var user = await userManager.FindByIdAsync(userId);

            if (user != null)
            {
                return string.IsNullOrEmpty(user.MemberId)
                    ? null
                    : await memberService.GetByIdAsync(user.MemberId);
            }

            // Legacy data can keep a contact id where a user id is expected.
            var member = await memberService.GetByIdAsync(userId);

            return CanResolveByMemberId(member) ? member : null;
        }

        /// <summary>
        /// A contact that has user accounts is resolved only through its own user id, never by its member id.
        /// Other members (organizations, employees, contacts without accounts) can be resolved by member id.
        /// </summary>
        protected virtual bool CanResolveByMemberId(Member member)
        {
            return member != null && (member is not Contact contact || contact.SecurityAccounts.IsNullOrEmpty());
        }
    }
}
