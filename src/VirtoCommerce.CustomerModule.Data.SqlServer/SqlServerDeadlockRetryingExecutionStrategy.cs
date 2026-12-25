using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace VirtoCommerce.CustomerModule.Data.SqlServer
{
    /// <summary>
    /// Repeats an operation that SQL Server has chosen as a deadlock victim. Other errors are not retried.
    /// </summary>
    public class SqlServerDeadlockRetryingExecutionStrategy : ExecutionStrategy
    {
        private const int _deadlockVictimErrorNumber = 1205;
        private const int _maxRetryCount = 6;
        private static readonly TimeSpan _maxRetryDelay = TimeSpan.FromSeconds(5);

        public SqlServerDeadlockRetryingExecutionStrategy(DbContext context)
            : base(context, _maxRetryCount, _maxRetryDelay)
        {
        }

        protected override bool ShouldRetryOn(Exception exception)
        {
            // The default SQL Server strategy wraps the errors that it considers transient
            for (var current = exception; current != null; current = current.InnerException)
            {
                if (current is SqlException { Number: _deadlockVictimErrorNumber })
                {
                    return true;
                }
            }

            return false;
        }
    }
}
