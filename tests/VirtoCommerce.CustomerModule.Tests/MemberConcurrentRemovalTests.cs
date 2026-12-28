using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Transactions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtoCommerce.CustomerModule.Data.Model;
using VirtoCommerce.CustomerModule.Data.Repositories;
using VirtoCommerce.CustomerModule.Data.SqlServer;
using VirtoCommerce.Platform.Core.Domain;
using VirtoCommerce.Platform.Core.Modularity;
using Xunit;

namespace VirtoCommerce.CustomerModule.Tests;

public class MemberConcurrentRemovalTests
{
    private const int DeadlockVictim = 1205;
    private const int CommandTimeout = -2;
    private const string LowPriority = "SET DEADLOCK_PRIORITY LOW";
    private const string NormalPriority = "SET DEADLOCK_PRIORITY NORMAL";
    private const string UnusedConnectionString = "Server=unused;Database=unused";
    private const string ConnectionStringVariable = "CustomerTests__SqlServer";

    [Fact]
    public async Task CommitRemovalAsync_WithoutStrategy_CommitsOnce()
    {
        await using var dbContext = new CountingDbContext();
        using IMemberRepository repository = new CustomerRepository(dbContext);

        await repository.CommitRemovalAsync();

        Assert.Equal(1, dbContext.SaveCount);
    }

    [Fact]
    public async Task CommitRemovalAsync_WithStrategy_CommitsThroughStrategy()
    {
        await using var dbContext = new CountingDbContext();
        var strategy = new Mock<IMemberRemovalStrategy>();
        using IMemberRepository repository = new CustomerRepository(dbContext, strategy.Object);

        await repository.CommitRemovalAsync();

        strategy.Verify(x => x.CommitAsync(dbContext, It.IsAny<Func<Task>>()), Times.Once);
        Assert.Equal(0, dbContext.SaveCount);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("SqlServer", true)]
    [InlineData("MySql", false)]
    [InlineData("PostgreSql", false)]
    public void Initialize_RegistersRemovalStrategyOnlyForSqlServer(string databaseProvider, bool expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string> { ["DatabaseProvider"] = databaseProvider })
            .Build();
        var services = new ServiceCollection();
        var module = new Web.Module { Configuration = configuration, ModuleInfo = new ManifestModuleInfo() };

        module.Initialize(services);

        Assert.Equal(expected, services.Any(x => x.ServiceType == typeof(IMemberRemovalStrategy)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeadlockStrategy_DeadlockVictim_RepeatsOperation(bool wrapped)
    {
        await using var dbContext = CreateSqlServerContext(UnusedConnectionString);
        var strategy = new SqlServerDeadlockRetryingExecutionStrategy(dbContext);
        var calls = 0;

        await strategy.ExecuteAsync(() =>
        {
            calls++;

            if (calls == 1)
            {
                var exception = CreateSqlException(DeadlockVictim);
                throw wrapped ? new InvalidOperationException("Likely due to a transient failure.", exception) : exception;
            }

            return Task.CompletedTask;
        });

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task DeadlockStrategy_OtherError_DoesNotRepeatOperation()
    {
        await using var dbContext = CreateSqlServerContext(UnusedConnectionString);
        var strategy = new SqlServerDeadlockRetryingExecutionStrategy(dbContext);
        var calls = 0;

        await Assert.ThrowsAsync<SqlException>(() => strategy.ExecuteAsync(() =>
        {
            calls++;
            return Task.FromException(CreateSqlException(CommandTimeout));
        }));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SqlServerStrategy_ConfiguredRetries_KeepsConfiguredStrategy()
    {
        var options = new DbContextOptionsBuilder<CustomerDbContext>()
            .UseSqlServer(UnusedConnectionString, x => x.EnableRetryOnFailure())
            .Options;
        await using var dbContext = new CustomerDbContext(options);
        var calls = 0;

        // The database does not exist, so an attempt to begin a transaction fails the test
        await new SqlServerMemberRemovalStrategy().CommitAsync(dbContext, () =>
        {
            calls++;
            return Task.CompletedTask;
        });

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CommitRemovalAsync_DefaultImplementation_CommitsUnitOfWork()
    {
        var unitOfWork = new Mock<IUnitOfWork>();
        var repository = new Mock<IMemberRepository>();
        repository.Setup(x => x.UnitOfWork).Returns(unitOfWork.Object);
        repository.Setup(x => x.CommitRemovalAsync()).CallBase();

        await repository.Object.CommitRemovalAsync();

        unitOfWork.Verify(x => x.CommitAsync(), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task CustomerRepository_ResolvedFromContainer_UsesRegisteredStrategy(bool registered)
    {
        return VerifyResolvedRepositoryAsync<CustomerRepository>(registered);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task DerivedRepositoryWithOldConstructor_ResolvedFromContainer_UsesRegisteredStrategy(bool registered)
    {
        return VerifyResolvedRepositoryAsync<DerivedRepository>(registered);
    }

    private static async Task VerifyResolvedRepositoryAsync<TRepository>(bool registered)
        where TRepository : class, ICustomerRepository
    {
        var strategy = new Mock<IMemberRemovalStrategy>();
        var services = new ServiceCollection();
        services.AddDbContext<CustomerDbContext, CountingDbContext>(options => options.UseSqlServer(UnusedConnectionString));
        services.AddTransient<ICustomerRepository, TRepository>();

        if (registered)
        {
            services.AddTransient(_ => strategy.Object);
        }

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().CommitRemovalAsync();

        strategy.Verify(x => x.CommitAsync(It.IsAny<CustomerDbContext>(), It.IsAny<Func<Task>>()), registered ? Times.Once : Times.Never);

        var dbContext = (CountingDbContext)scope.ServiceProvider.GetRequiredService<CustomerDbContext>();
        Assert.Equal(registered ? 0 : 1, dbContext.SaveCount);
    }

    [Fact]
    public async Task SqlServerStrategy_NoDeadlock_CommitsOnceWithLowPriority()
    {
        var connection = new RecordingDbConnection();
        await using var dbContext = CreateRecordingContext(connection);

        await new TestRemovalStrategy().CommitAsync(dbContext, () => SaveAsync(connection));

        Assert.Equal(["BEGIN", LowPriority, "SAVE", "COMMIT"], connection.Log);
    }

    [Fact]
    public async Task SqlServerStrategy_RepeatedDeadlocks_RollsBackAndRaisesPriority()
    {
        var connection = new RecordingDbConnection();
        await using var dbContext = CreateRecordingContext(connection);
        var calls = 0;

        await new TestRemovalStrategy().CommitAsync(dbContext, () => ++calls <= 3 ? throw CreateSqlException(DeadlockVictim) : SaveAsync(connection));

        Assert.Equal(
            [
                "BEGIN", LowPriority, "ROLLBACK",
                "BEGIN", LowPriority, "ROLLBACK",
                "BEGIN", LowPriority, "ROLLBACK",
                "BEGIN", NormalPriority, "SAVE", "COMMIT",
            ],
            connection.Log);
    }

    [Fact]
    public async Task SqlServerStrategy_EndlessDeadlocks_ThrowsOriginalExceptionAfterRetryLimit()
    {
        var connection = new RecordingDbConnection();
        await using var dbContext = CreateRecordingContext(connection);
        var deadlock = new DbUpdateException("Deadlock", CreateSqlException(DeadlockVictim));
        var calls = 0;

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => new TestRemovalStrategy().CommitAsync(dbContext, () =>
        {
            calls++;
            return Task.FromException(deadlock);
        }));

        Assert.Same(deadlock, exception);
        Assert.Equal(7, calls);
        Assert.DoesNotContain("COMMIT", connection.Log);
    }

    [Fact]
    public async Task SqlServerStrategy_DeadlockInSaveChanges_RepeatsPendingRemoval()
    {
        var connection = new RecordingDbConnection { SaveException = CreateSqlException(DeadlockVictim) };
        await using var dbContext = CreateRecordingContext(connection);
        var member = AttachRemovedMember(dbContext);

        await new TestRemovalStrategy().CommitAsync(dbContext, () => dbContext.SaveChangesAsync());

        Assert.Equal(["BEGIN", LowPriority, "SAVE", "ROLLBACK", "BEGIN", LowPriority, "SAVE", "COMMIT"], connection.Log);
        Assert.Equal(EntityState.Detached, dbContext.Entry(member).State);
    }

    /// <summary>
    /// The changes are already accepted, so a repeat would remove nothing and report success.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SqlServerStrategy_DeadlockAfterSaveChanges_ThrowsWithoutRepeat(bool inInterceptor)
    {
        var connection = new RecordingDbConnection();
        var deadlock = CreateSqlException(DeadlockVictim);
        await using var dbContext = CreateRecordingContext(connection, inInterceptor ? new ThrowingInterceptor(deadlock) : null);
        AttachRemovedMember(dbContext);

        var exception = await Assert.ThrowsAsync<SqlException>(() => new TestRemovalStrategy().CommitAsync(dbContext, async () =>
        {
            await dbContext.SaveChangesAsync();
            throw deadlock;
        }));

        Assert.Same(deadlock, exception);
        Assert.Equal(["BEGIN", LowPriority, "SAVE", "ROLLBACK"], connection.Log);
    }

    [Fact]
    public async Task SqlServerStrategy_OpenTransaction_CommitsWithoutOwnTransaction()
    {
        var connection = new RecordingDbConnection();
        await using var dbContext = CreateRecordingContext(connection);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);

        await new TestRemovalStrategy().CommitAsync(dbContext, () => SaveAsync(connection));

        Assert.Equal(["BEGIN", "SAVE"], connection.Log);
    }

    [Fact]
    public async Task SqlServerStrategy_AmbientTransaction_CommitsWithoutOwnTransaction()
    {
        var connection = new RecordingDbConnection();
        await using var dbContext = CreateRecordingContext(connection);
        using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);

        await new TestRemovalStrategy().CommitAsync(dbContext, () => SaveAsync(connection));

        Assert.Equal(["SAVE"], connection.Log);
    }

    /// <summary>
    /// Requires SQL Server: set the connection string in the <c>CustomerTests__SqlServer</c> environment variable.
    /// The test creates a temporary database and deletes it.
    /// </summary>
    [Fact]
    [Trait("Category", "IntegrationTest")]
    public async Task CommitRemovalAsync_NeighboringMembersInParallel_DoesNotFail()
    {
        const int workersCount = 8;
        const int roundsCount = 12;

        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        Assert.SkipWhen(string.IsNullOrEmpty(connectionString), $"The {ConnectionStringVariable} environment variable is not set.");

        connectionString = new SqlConnectionStringBuilder(connectionString)
        {
            InitialCatalog = $"CustomerTests_{Guid.NewGuid():N}",
        }.ConnectionString;

        await using var setupContext = CreateSqlServerContext(connectionString);

        try
        {
            await setupContext.Database.MigrateAsync(TestContext.Current.CancellationToken);

            // Act
            await Task.WhenAll(Enumerable.Range(0, workersCount).Select(async _ =>
            {
                for (var i = 0; i < roundsCount; i++)
                {
                    await RemoveNeighboringMembersAsync(connectionString);
                }
            }));

            // Assert
            Assert.Equal(0, await setupContext.Set<MemberEntity>().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await setupContext.Set<AddressEntity>().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await setupContext.Set<MemberRelationEntity>().CountAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            await setupContext.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// The contact belongs to the third member. Its removal locks the relation and waits for the address of the second member,
    /// while the removal of the second member locks the address and waits for the relation, because these keys are neighbors.
    /// </summary>
    private static async Task RemoveNeighboringMembersAsync(string connectionString)
    {
        var prefix = Guid.NewGuid().ToString("N");
        var contact = new ContactEntity { Id = $"{prefix}-1", FullName = "Contact" };
        var unrelatedOrganization = new OrganizationEntity { Id = $"{prefix}-2" };
        var organization = new OrganizationEntity { Id = $"{prefix}-3" };

        contact.MemberRelations = [new MemberRelationEntity { Id = NewId(), AncestorId = organization.Id, DescendantId = contact.Id, RelationType = "Membership" }];

        await using (var dbContext = CreateSqlServerContext(connectionString))
        {
            foreach (var member in new MemberEntity[] { organization, unrelatedOrganization, contact })
            {
                member.Name = member.Id;
                member.MemberType = member is ContactEntity ? "Contact" : "Organization";
                member.Addresses = [new AddressEntity { Id = NewId(), City = "City", CountryCode = "USA", CountryName = "USA", PostalCode = "1", Line1 = "Line", FirstName = "First", LastName = "Last" }];
                dbContext.Add(member);
            }

            await dbContext.SaveChangesAsync();
        }

        await Task.WhenAll(RemoveMemberAsync(connectionString, contact.Id), RemoveMemberAsync(connectionString, unrelatedOrganization.Id));
        await RemoveMemberAsync(connectionString, organization.Id);
    }

    private static async Task RemoveMemberAsync(string connectionString, string id)
    {
        await using var dbContext = CreateSqlServerContext(connectionString);
        using IMemberRepository repository = new CustomerRepository(dbContext, new SqlServerMemberRemovalStrategy());

        await repository.RemoveMembersByIdsAsync([id]);
        await repository.CommitRemovalAsync();
    }

    private static CustomerDbContext CreateSqlServerContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<CustomerDbContext>()
            .UseSqlServer(connectionString, x => x.MigrationsAssembly(typeof(SqlServerDataAssemblyMarker).Assembly.GetName().Name))
            .Options;

        return new CustomerDbContext(options);
    }

    private static CustomerDbContext CreateRecordingContext(RecordingDbConnection connection, IInterceptor interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<CustomerDbContext>().UseSqlServer(connection);

        if (interceptor != null)
        {
            builder.AddInterceptors(interceptor);
        }

        var dbContext = new CustomerDbContext(builder.Options);
        dbContext.Database.AutoSavepointsEnabled = false;

        return dbContext;
    }

    private static OrganizationEntity AttachRemovedMember(CustomerDbContext dbContext)
    {
        var member = new OrganizationEntity { Id = NewId() };
        dbContext.Attach(member);
        dbContext.Remove(member);

        return member;
    }

    private static Task SaveAsync(RecordingDbConnection connection)
    {
        connection.Log.Add("SAVE");
        return Task.CompletedTask;
    }

    private static string NewId()
    {
        return Guid.NewGuid().ToString();
    }

    /// <summary>
    /// SqlException has no public constructor.
    /// </summary>
    private static SqlException CreateSqlException(int number)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

        var errorConstructor = typeof(SqlError).GetConstructors(flags).OrderBy(x => x.GetParameters().Length).First();
        var errorArguments = errorConstructor.GetParameters().Select(x => x.Name == "infoNumber" ? number : GetDefaultValue(x.ParameterType)).ToArray();
        var error = errorConstructor.Invoke(errorArguments);

        var errors = Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true);
        typeof(SqlErrorCollection).GetMethod("Add", flags)!.Invoke(errors, [error]);

        var factory = typeof(SqlException).GetMethod("CreateException", flags, [typeof(SqlErrorCollection), typeof(string)])!;

        return (SqlException)factory.Invoke(null, [errors, string.Empty]);
    }

    private static object GetDefaultValue(Type type)
    {
        return type.IsValueType ? Activator.CreateInstance(type) : type == typeof(string) ? string.Empty : null;
    }

    /// <summary>
    /// Repeats without delays.
    /// </summary>
    private sealed class TestRemovalStrategy : SqlServerMemberRemovalStrategy
    {
        protected override IExecutionStrategy CreateExecutionStrategy(CustomerDbContext dbContext)
        {
            return new ImmediateExecutionStrategy(dbContext);
        }
    }

    private sealed class ImmediateExecutionStrategy(DbContext dbContext) : SqlServerDeadlockRetryingExecutionStrategy(dbContext)
    {
        protected override TimeSpan? GetNextDelay(Exception lastException)
        {
            return base.GetNextDelay(lastException) is null ? null : TimeSpan.Zero;
        }
    }

    private sealed class DerivedRepository(CustomerDbContext dbContext) : CustomerRepository(dbContext);

    private sealed class ThrowingInterceptor(Exception exception) : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            throw exception;
        }
    }

    private sealed class CountingDbContext(DbContextOptions<CountingDbContext> options)
        : CustomerDbContext(options)
    {
        public CountingDbContext()
            : this(new DbContextOptionsBuilder<CountingDbContext>().UseSqlServer(UnusedConnectionString).Options)
        {
        }

        public int SaveCount { get; private set; }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return Task.FromResult(0);
        }
    }
}
