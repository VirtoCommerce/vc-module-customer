using System;
using System.Threading.Tasks;

namespace VirtoCommerce.CustomerModule.Data.Repositories
{
    /// <summary>
    /// Saves the removal of members in the way that a specific database needs.
    /// It is registered only for the databases where concurrent removals conflict.
    /// </summary>
    public interface IMemberRemovalStrategy
    {
        /// <summary>
        /// Saves the pending removal.
        /// </summary>
        /// <param name="dbContext"></param>
        /// <param name="commit">Saves the changes of the context. It can be called several times.</param>
        /// <returns></returns>
        Task CommitAsync(CustomerDbContext dbContext, Func<Task> commit);
    }
}
