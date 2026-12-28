using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Data.Model;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Data.Infrastructure;

namespace VirtoCommerce.CustomerModule.Data.Repositories
{
    public abstract class MemberRepositoryBase : DbContextRepositoryBase<CustomerDbContext>, IMemberRepository
    {
        private readonly IMemberRemovalStrategy _removalStrategy;

        protected MemberRepositoryBase(CustomerDbContext dbContext) : base(dbContext)
        {
        }

        protected MemberRepositoryBase(CustomerDbContext dbContext, IMemberRemovalStrategy removalStrategy) : base(dbContext)
        {
            _removalStrategy = removalStrategy;
        }

        #region IMemberRepository Members


        public IQueryable<AddressEntity> Addresses => DbContext.Set<AddressEntity>();
        public IQueryable<FavoriteAddressEntity> FavoriteAddresses => DbContext.Set<FavoriteAddressEntity>();
        public IQueryable<EmailEntity> Emails => DbContext.Set<EmailEntity>();
        public IQueryable<MemberGroupEntity> Groups => DbContext.Set<MemberGroupEntity>();
        public IQueryable<NoteEntity> Notes => DbContext.Set<NoteEntity>();
        public IQueryable<PhoneEntity> Phones => DbContext.Set<PhoneEntity>();
        public IQueryable<MemberEntity> Members => DbContext.Set<MemberEntity>();
        public IQueryable<MemberRelationEntity> MemberRelations => DbContext.Set<MemberRelationEntity>();
        public IQueryable<SeoInfoEntity> SeoInfos => DbContext.Set<SeoInfoEntity>();
        public IQueryable<MemberDynamicPropertyObjectValueEntity> DynamicPropertyObjectValues => DbContext.Set<MemberDynamicPropertyObjectValueEntity>();

        public virtual async Task<MemberEntity[]> GetMembersByIdsAsync(string[] ids, string responseGroup = null, string[] memberTypes = null)
        {
            if (ids.IsNullOrEmpty())
            {
                return new MemberEntity[] { };
            }

            var result = new List<MemberEntity>();
            //TODO It doesn't work. Maybe these performance changes don't needed anymore.
            // Because EF Core uses TPH inheritance mode and now all these queries should be fast.
            //if (!memberTypes.IsNullOrEmpty())
            //{
            //    foreach (var memberType in memberTypes)
            //    {
            //        //Use special dynamically constructed inner generic method for each passed member type
            //        //for better query performance
            //        var gm = _genericGetMembersMethodInfo.MakeGenericMethod(Type.GetType(memberType));
            //        var members = gm.Invoke(this, new object[] { ids, responseGroup }) as MemberEntity[];
            //        result.AddRange(members);
            //        //Stop process other types
            //        if (result.Count() == ids.Count())
            //        {
            //            break;
            //        }
            //    }
            //}
            //else
            {
                var members = await InnerGetMembersByIds<MemberEntity>(ids, responseGroup);
                result.AddRange(members);
            }
            return result.ToArray();
        }

        public virtual async Task RemoveMembersByIdsAsync(string[] ids, string[] memberTypes = null)
        {
            var members = await GetMembersByIdsAsync(ids, null, memberTypes);
            await InnerRemoveMembersAsync(members);
        }

        public virtual Task CommitRemovalAsync()
        {
            var removalStrategy = _removalStrategy ?? GetRegisteredRemovalStrategy();

            return removalStrategy is null
                ? UnitOfWork.CommitAsync()
                : removalStrategy.CommitAsync(DbContext, UnitOfWork.CommitAsync);
        }
        #endregion

        /// <summary>
        /// Derived repositories can use the constructor without the strategy, so it is taken from the services of the application.
        /// They are not available if the context was not registered with AddDbContext.
        /// </summary>
        private IMemberRemovalStrategy GetRegisteredRemovalStrategy()
        {
            return DbContext.GetService<IDbContextOptions>()
                .FindExtension<CoreOptionsExtension>()
                ?.ApplicationServiceProvider
                ?.GetService<IMemberRemovalStrategy>();
        }

        public virtual async Task<T[]> InnerGetMembersByIds<T>(string[] ids, string responseGroup = null) where T : MemberEntity
        {
            var query = GetMembersQuery<T>(ids, responseGroup);

            var result = await query.ToArrayAsync();
            ids = result.Select(x => x.Id).ToArray();
            if (!ids.IsNullOrEmpty())
            {
                var relations = await MemberRelations.Where(x => ids.Contains(x.DescendantId)).ToArrayAsync();
                var ancestorIds = relations.Select(x => x.AncestorId).ToArray();
                if (!ancestorIds.IsNullOrEmpty())
                {
                    await Members.Where(x => ancestorIds.Contains(x.Id)).LoadAsync();
                }

                var memberResponseGroup = EnumUtility.SafeParseFlags(responseGroup, MemberResponseGroup.Full);

                if (memberResponseGroup.HasFlag(MemberResponseGroup.WithNotes))
                {
                    await Notes.Where(x => ids.Contains(x.MemberId)).LoadAsync();
                }

                if (memberResponseGroup.HasFlag(MemberResponseGroup.WithEmails))
                {
                    await Emails.Where(x => ids.Contains(x.MemberId)).LoadAsync();
                }

                if (memberResponseGroup.HasFlag(MemberResponseGroup.WithAddresses))
                {
                    await Addresses.Where(x => ids.Contains(x.MemberId)).LoadAsync();
                }

                if (memberResponseGroup.HasFlag(MemberResponseGroup.WithPhones))
                {
                    await Phones.Where(x => ids.Contains(x.MemberId)).LoadAsync();
                }

                if (memberResponseGroup.HasFlag(MemberResponseGroup.WithGroups))
                {
                    await Groups.Where(x => ids.Contains(x.MemberId)).LoadAsync();
                }

                if (memberResponseGroup.HasFlag(MemberResponseGroup.WithSeo))
                {
                    await SeoInfos.Where(x => ids.Contains(x.MemberId)).LoadAsync();
                }

                if (memberResponseGroup.HasFlag(MemberResponseGroup.WithDynamicProperties))
                {
                    await DynamicPropertyObjectValues.Where(x => ids.Contains(x.ObjectId)).LoadAsync();
                }
            }
            return result;
        }

        public virtual Task InnerRemoveMembersAsync<T>(T[] members)
            where T : MemberEntity
        {
            foreach (var member in members)
            {
                foreach (var relation in member.MemberRelations.ToArray())
                {
                    Remove(relation);
                }

                Remove(member);
            }

            return Task.CompletedTask;
        }

        public virtual async Task<IList<AddressEntity>> GetAddressesByIdsAsync(IList<string> ids, string responseGroup)
        {
            if (ids.IsNullOrEmpty())
            {
                return [];
            }

            return ids.Count == 1
                ? await Addresses.Where(x => x.Id == ids.First()).ToListAsync()
                : await Addresses.Where(x => ids.Contains(x.Id)).ToListAsync();
        }

        protected virtual IQueryable<T> GetMembersQuery<T>(string[] ids, string responseGroup = null)
            where T : MemberEntity
        {
            //Use OfType() clause very much accelerates the query performance when used TPT inheritance
            var query = Members.OfType<T>().Where(x => ids.Contains(x.Id));

            return query;
        }
    }
}
