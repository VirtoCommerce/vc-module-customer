using System.Runtime.ExceptionServices;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using VirtoCommerce.CustomerModule.Data.Repositories;

namespace VirtoCommerce.CustomerModule.Data.SqlServer;

/// <summary>
/// Repeats the removal of members when SQL Server has chosen it as a deadlock victim.
/// </summary>
/// <remarks>
/// A delete from Member checks and cascades foreign keys. SQL Server does it under key-range locks at any isolation level,
/// so the locks also cover neighboring index keys that belong to unrelated members. MemberRelation is locked by the ancestor
/// and other tables by the member itself, so the order of the locks depends on the data, and concurrent removals can deadlock.
/// </remarks>
public class SqlServerMemberRemovalStrategy : IMemberRemovalStrategy
{
    private const int _lowPriorityAttempts = 3;

    public virtual async Task CommitAsync(CustomerDbContext dbContext, Func<Task> commit)
    {
        // A transaction of the caller cannot be repeated here, and the strategy that is configured to retry handles deadlocks itself
        if (HasTransaction(dbContext) || dbContext.Database.CreateExecutionStrategy().RetriesOnFailure)
        {
            await commit();
            return;
        }

        var pendingEntries = dbContext.ChangeTracker.Entries().Where(x => x.State != EntityState.Unchanged).ToArray();
        ExceptionDispatchInfo? notRepeatableException = null;
        var attempt = 0;

        try
        {
            await CreateExecutionStrategy(dbContext).ExecuteAsync(async () =>
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync();

                await SetDeadlockPriorityAsync(dbContext, attempt++);

                try
                {
                    await commit();
                    await transaction.CommitAsync();
                }
                catch (Exception exception) when (pendingEntries.Any(x => x.State is EntityState.Unchanged or EntityState.Detached))
                {
                    // EF Core has already accepted the changes, so a repeat would remove nothing and report success.
                    // The exception must not leave the operation, because the strategy could repeat it.
                    notRepeatableException = ExceptionDispatchInfo.Capture(exception);
                }
            });
        }
        catch (RetryLimitExceededException exception) when (exception.InnerException != null)
        {
            // Callers get the same exception as without the retries
            ExceptionDispatchInfo.Throw(exception.InnerException);
        }

        notRepeatableException?.Throw();
    }

    /// <summary>
    /// Creates the strategy that repeats the removal. Override it to change the number of attempts or the delays.
    /// </summary>
    protected virtual IExecutionStrategy CreateExecutionStrategy(CustomerDbContext dbContext)
    {
        return new SqlServerDeadlockRetryingExecutionStrategy(dbContext);
    }

    /// <summary>
    /// Makes the removal the deadlock victim instead of a concurrent insert or update, because only the removal is repeated.
    /// After several attempts, the priority is normal again, so that the removal is not rolled back forever.
    /// </summary>
    protected virtual Task SetDeadlockPriorityAsync(CustomerDbContext dbContext, int attempt)
    {
        // The priority belongs to the session, not to the transaction. The connection pool resets it when the connection is reused,
        // but if the caller opened the connection, the priority stays until the caller closes it.
        return attempt < _lowPriorityAttempts
            ? dbContext.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY LOW")
            : dbContext.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY NORMAL");
    }

    private static bool HasTransaction(CustomerDbContext dbContext)
    {
        return dbContext.Database.CurrentTransaction != null
            || dbContext.Database.GetEnlistedTransaction() != null
            || Transaction.Current != null;
    }
}
