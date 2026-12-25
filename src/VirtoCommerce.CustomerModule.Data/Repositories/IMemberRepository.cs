using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.CustomerModule.Data.Model;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CustomerModule.Data.Repositories
{
    public interface IMemberRepository : IRepository
    {
        IQueryable<MemberEntity> Members { get; }
        IQueryable<AddressEntity> Addresses { get; }
        IQueryable<FavoriteAddressEntity> FavoriteAddresses { get; }
        IQueryable<EmailEntity> Emails { get; }
        IQueryable<NoteEntity> Notes { get; }
        IQueryable<PhoneEntity> Phones { get; }
        IQueryable<MemberRelationEntity> MemberRelations { get; }

        Task<MemberEntity[]> GetMembersByIdsAsync(string[] ids, string responseGroup = null, string[] memberTypes = null);
        Task RemoveMembersByIdsAsync(string[] ids, string[] memberTypes = null);

        /// <summary>
        /// Saves the changes made by <see cref="RemoveMembersByIdsAsync"/>.
        /// By default, commits the unit of work.
        /// </summary>
        /// <returns></returns>
        Task CommitRemovalAsync()
        {
            return UnitOfWork.CommitAsync();
        }

        Task<IList<AddressEntity>> GetAddressesByIdsAsync(IList<string> ids, string responseGroup);
    }
}
