using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.CustomerModule.Core;
using VirtoCommerce.CustomerModule.Core.Events;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Notifications;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.CustomerModule.Core.Services.Indexed;
using VirtoCommerce.CustomerModule.Data.Authorization;
using VirtoCommerce.CustomerModule.Data.ExportImport;
using VirtoCommerce.CustomerModule.Data.Handlers;
using VirtoCommerce.CustomerModule.Data.Model;
using VirtoCommerce.CustomerModule.Data.MySql;
using VirtoCommerce.CustomerModule.Data.OpenIddict;
using VirtoCommerce.CustomerModule.Data.PostgreSql;
using VirtoCommerce.CustomerModule.Data.Repositories;
using VirtoCommerce.CustomerModule.Data.Search;
using VirtoCommerce.CustomerModule.Data.Search.Indexing;
using VirtoCommerce.CustomerModule.Data.Services;
using VirtoCommerce.CustomerModule.Data.SqlServer;
using VirtoCommerce.CustomerModule.Data.Validation;
using VirtoCommerce.CustomerModule.Web.Authorization;
using VirtoCommerce.NotificationsModule.Core.Services;
using VirtoCommerce.NotificationsModule.TemplateLoader.FileSystem;
using VirtoCommerce.Platform.Core.Caching;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.DynamicProperties;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.ExportImport;
using VirtoCommerce.Platform.Core.Jobs;
using VirtoCommerce.Platform.Core.JsonConverters;
using VirtoCommerce.Platform.Core.Modularity;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Security.Events;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.Platform.Data.Extensions;
using VirtoCommerce.Platform.Data.MySql.Extensions;
using VirtoCommerce.Platform.Data.PostgreSql.Extensions;
using VirtoCommerce.Platform.Data.SqlServer.Extensions;
using VirtoCommerce.Platform.Security.OpenIddict;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;
using VirtoCommerce.StoreModule.Core.Model;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.Permissions;

namespace VirtoCommerce.CustomerModule.Web
{
    public class Module : IModule, IExportSupport, IImportSupport, IHasConfiguration
    {
        private IApplicationBuilder _appBuilder;

        public ManifestModuleInfo ModuleInfo { get; set; }
        public IConfiguration Configuration { get; set; }


        public void Initialize(IServiceCollection serviceCollection)
        {
            var databaseProvider = Configuration.GetValue("DatabaseProvider", "SqlServer");

            serviceCollection.AddDbContext<CustomerDbContext>(options =>
            {
                var connectionString = Configuration.GetConnectionString(ModuleInfo.Id) ?? Configuration.GetConnectionString("VirtoCommerce");

                switch (databaseProvider)
                {
                    case "MySql":
                        options.UseMySqlDatabase(connectionString, typeof(MySqlDataAssemblyMarker), Configuration);
                        break;
                    case "PostgreSql":
                        options.UsePostgreSqlDatabase(connectionString, typeof(PostgreSqlDataAssemblyMarker), Configuration);
                        break;
                    default:
                        options.UseSqlServerDatabase(connectionString, typeof(SqlServerDataAssemblyMarker), Configuration);
                        break;
                }
            });

            if (databaseProvider == "SqlServer")
            {
                serviceCollection.AddTransient<IMemberRemovalStrategy, SqlServerMemberRemovalStrategy>();
            }

            AbstractTypeFactory<Member>.RegisterType<Organization>().MapToType<OrganizationEntity>();
            AbstractTypeFactory<Member>.RegisterType<Contact>().MapToType<ContactEntity>();
            AbstractTypeFactory<Member>.RegisterType<Vendor>().MapToType<VendorEntity>();
            AbstractTypeFactory<Member>.RegisterType<Employee>().MapToType<EmployeeEntity>();

            AbstractTypeFactory<MemberEntity>.RegisterType<ContactEntity>();
            AbstractTypeFactory<MemberEntity>.RegisterType<OrganizationEntity>();
            AbstractTypeFactory<MemberEntity>.RegisterType<VendorEntity>();
            AbstractTypeFactory<MemberEntity>.RegisterType<EmployeeEntity>();

            AbstractTypeFactory<PermissionScope>.RegisterType<AssociatedOrganizationsOnlyScope>();
            AbstractTypeFactory<PermissionScope>.RegisterType<OrganizationScope>();

            PolymorphJsonConverter.RegisterTypeForDiscriminator(typeof(Member), nameof(Member.MemberType));

            serviceCollection.AddTransient<ICustomerRepository, CustomerRepository>();
            serviceCollection.AddSingleton<Func<ICustomerRepository>>(provider => () => provider.CreateScope().ServiceProvider.GetRequiredService<ICustomerRepository>());
            serviceCollection.AddSingleton<Func<IMemberRepository>>(provider => () => provider.CreateScope().ServiceProvider.GetRequiredService<ICustomerRepository>());

            serviceCollection.AddTransient<IIndexedMemberSearchService, MemberIndexedSearchService>();
            serviceCollection.AddTransient<IMemberSearchService, MemberSearchService>();
            serviceCollection.AddTransient<IMemberService, MemberService>();
            // Explicit factory pins the ctor and keeps the Transient lifetime.
            serviceCollection.AddTransient<IMemberResolver>(provider => new MemberResolver(
                provider.GetRequiredService<IMemberService>(),
                provider.GetRequiredService<Func<UserManager<ApplicationUser>>>(),
                provider.GetRequiredService<IRequestScopedCacheAccessor>()));
            serviceCollection.AddSingleton<CustomerExportImport>();
            serviceCollection.AddTransient<MemberSearchRequestBuilder>();
            serviceCollection.AddSingleton<IFavoriteAddressService, FavoriteAddressService>();

            serviceCollection.AddSingleton<MemberDocumentChangesProvider>();
            serviceCollection.AddSingleton<MemberDocumentBuilder>();

            serviceCollection.AddSingleton(provider => new IndexDocumentConfiguration
            {
                DocumentType = KnownDocumentTypes.Member,
                DocumentSource = new IndexDocumentSource
                {
                    ChangesProvider = provider.GetService<MemberDocumentChangesProvider>(),
                    DocumentBuilder = provider.GetService<MemberDocumentBuilder>(),
                },
            });

            serviceCollection.AddTransient<LogChangesEventHandler>();
            // Not triggerable by name: this job writes audit-log rows, so a caller-supplied payload must never reach it.
            serviceCollection.AddBackgroundJob<LogEntityChangesJobHandler, LogEntityChangesJobPayload>(triggerable: false);
            serviceCollection.AddTransient<SecurtityAccountChangesEventHandler>();
            serviceCollection.AddTransient<IndexMemberChangedEventHandler>();
            serviceCollection.AddTransient<IndexOrganizationMembersChangedEventHandler>();
            serviceCollection.AddTransient<RevokeTokenOrganizationMembershipChangedEventHandler>();
            serviceCollection.AddTransient<IndexOrganizationMembershipChangedEventHandler>();
            serviceCollection.AddTransient<DeleteOrganizationMembershipUserChangedEventHandler>();

            serviceCollection.AddTransient<IAuthorizationHandler, CustomerAuthorizationHandler>();
            serviceCollection.AddTransient<IAuthorizationHandler, OrganizationLoginOnBehalfAuthorizationHandler>();

            serviceCollection.AddSingleton<AbstractValidator<Member>, MemberValidator>();

            serviceCollection.AddSingleton<IOrganizationMembershipService, OrganizationMembershipService>();
            serviceCollection.AddSingleton<IOrganizationMembershipSearchService, OrganizationMembershipSearchService>();
            // Lazy factory so the (obsolete) search shims on the CRUD service can delegate to the search service without a DI cycle.
            serviceCollection.AddSingleton<Func<IOrganizationMembershipSearchService>>(provider => () => provider.GetRequiredService<IOrganizationMembershipSearchService>());

            serviceCollection.AddSingleton<ITokenRequestValidator, OrganizationIdRequestValidator>();
            serviceCollection.AddSingleton<ITokenClaimProvider, OrganizationIdClaimProvider>();
            serviceCollection.AddSingleton<ITokenRequestHandler, CurrentOrganizationIdTokenRequestHandler>();

            serviceCollection.AddTransient<ICustomerPreferenceCrudService, CustomerPreferenceCrudService>();
            serviceCollection.AddTransient<ICustomerPreferenceSearchService, CustomerPreferenceSearchService>();
            serviceCollection.AddTransient<ICustomerPreferenceService, CustomerPreferenceService>();

            serviceCollection.AddTransient<IInviteCustomerService, InviteCustomerService>();
            serviceCollection.AddTransient<ICompanyMemberRoleService, CompanyMemberRoleService>();
            serviceCollection.AddTransient<IOrganizationRoleAssignmentAuthorizer, OrganizationRoleAssignmentAuthorizer>();
            serviceCollection.AddTransient<IOrganizationAccessService, OrganizationAccessService>();
            serviceCollection.AddTransient<IAddressService, AddressService>();
            serviceCollection.AddTransient<IAddressSearchService, AddressSearchService>();
        }

        public void PostInitialize(IApplicationBuilder appBuilder)
        {
            _appBuilder = appBuilder;

            var settingsRegistrar = appBuilder.ApplicationServices.GetRequiredService<ISettingsRegistrar>();
            settingsRegistrar.RegisterSettings(ModuleConstants.Settings.AllModuleSettings, ModuleInfo.Id);
            settingsRegistrar.RegisterSettingsForType(ModuleConstants.Settings.StoreLevelSettings, nameof(Store));

            var dynamicPropertyRegistrar = appBuilder.ApplicationServices.GetRequiredService<IDynamicPropertyRegistrar>();
            dynamicPropertyRegistrar.RegisterType<Organization>();
            dynamicPropertyRegistrar.RegisterType<Contact>();
            dynamicPropertyRegistrar.RegisterType<Vendor>();
            dynamicPropertyRegistrar.RegisterType<Employee>();

            var permissionsRegistrar = appBuilder.ApplicationServices.GetRequiredService<IPermissionsRegistrar>();
            permissionsRegistrar.RegisterPermissions(ModuleInfo.Id, "Customer", ModuleConstants.Security.Permissions.AllPermissions);
            permissionsRegistrar.RegisterPermissions(ModuleInfo.Id, "OrganizationMembership", ModuleConstants.Security.OrganizationMembershipPermissions.AllPermissions);

            permissionsRegistrar.WithAvailabeScopesForPermissions(new[] {
                ModuleConstants.Security.Permissions.Create,
                ModuleConstants.Security.Permissions.Access,
                ModuleConstants.Security.Permissions.Read,
                ModuleConstants.Security.Permissions.Update
            }, new AssociatedOrganizationsOnlyScope());

            permissionsRegistrar.WithAvailabeScopesForPermissions([SecurityLoginOnBehalf], new OrganizationScope());

            appBuilder.RegisterEventHandler<MemberChangedEvent, LogChangesEventHandler>();
            appBuilder.RegisterEventHandler<UserChangedEvent, LogChangesEventHandler>();
            appBuilder.RegisterEventHandler<UserRoleAddedEvent, LogChangesEventHandler>();
            appBuilder.RegisterEventHandler<UserRoleRemovedEvent, LogChangesEventHandler>();
            appBuilder.RegisterEventHandler<UserChangedEvent, SecurtityAccountChangesEventHandler>();
            appBuilder.RegisterEventHandler<UserChangedEvent, DeleteOrganizationMembershipUserChangedEventHandler>();
            appBuilder.RegisterEventHandler<MemberChangedEvent, DeleteOrganizationMembershipUserChangedEventHandler>();
            appBuilder.RegisterEventHandler<OrganizationMembershipChangedEvent, RevokeTokenOrganizationMembershipChangedEventHandler>();

            var settingsManager = appBuilder.ApplicationServices.GetService<ISettingsManager>();
            if (settingsManager.GetValue<bool>(ModuleConstants.Settings.General.EventBasedIndexation))
            {
                appBuilder.RegisterEventHandler<MemberChangedEvent, IndexMemberChangedEventHandler>();
                appBuilder.RegisterEventHandler<MemberChangedEvent, IndexOrganizationMembersChangedEventHandler>();
                appBuilder.RegisterEventHandler<UserChangedEvent, IndexMemberChangedEventHandler>();
                appBuilder.RegisterEventHandler<UserRoleAddedEvent, IndexMemberChangedEventHandler>();
                appBuilder.RegisterEventHandler<UserRoleRemovedEvent, IndexMemberChangedEventHandler>();
                appBuilder.RegisterEventHandler<OrganizationMembershipChangedEvent, IndexOrganizationMembershipChangedEventHandler>();
            }

            var searchRequestBuilderRegistrar = appBuilder.ApplicationServices.GetService<ISearchRequestBuilderRegistrar>();

            searchRequestBuilderRegistrar.Register(KnownDocumentTypes.Member, appBuilder.ApplicationServices.GetService<MemberSearchRequestBuilder>);

            using (var serviceScope = appBuilder.ApplicationServices.CreateScope())
            {
                var databaseProvider = Configuration.GetValue("DatabaseProvider", "SqlServer");

                var dbContext = serviceScope.ServiceProvider.GetRequiredService<CustomerDbContext>();
                if (databaseProvider == "SqlServer")
                {
                    dbContext.Database.MigrateIfNotApplied(MigrationName.GetUpdateV2MigrationName(ModuleInfo.Id));
                }
                dbContext.Database.Migrate();
            }

            var notificationRegistrar = appBuilder.ApplicationServices.GetService<INotificationRegistrar>();
            notificationRegistrar.RegisterNotification<RegisterCompanyEmailNotification>();

            var defaultNotificationTemplatesDirectory = Path.Combine(ModuleInfo.FullPhysicalPath, "NotificationTemplates");
            notificationRegistrar.RegisterNotification<OrganizationInviteExistingUserEmailNotification>()
                .WithTemplatesFromPath(defaultNotificationTemplatesDirectory);
            notificationRegistrar.RegisterNotification<OrganizationInviteNewUserEmailNotification>()
                .WithTemplatesFromPath(defaultNotificationTemplatesDirectory);
            notificationRegistrar.RegisterNotification<CustomerInviteNewUserEmailNotification>()
                .WithTemplatesFromPath(defaultNotificationTemplatesDirectory);
        }

        public void Uninstall()
        {
            // Nothing to do here
        }

        public Task ExportAsync(Stream outStream, ExportImportOptions options, Action<ExportImportProgressInfo> progressCallback,
            CancellationToken cancellationToken)
        {
            return _appBuilder.ApplicationServices.GetRequiredService<CustomerExportImport>().ExportAsync(outStream, options, progressCallback, cancellationToken);
        }

        public Task ImportAsync(Stream inputStream, ExportImportOptions options, Action<ExportImportProgressInfo> progressCallback,
            CancellationToken cancellationToken)
        {
            return _appBuilder.ApplicationServices.GetRequiredService<CustomerExportImport>().ImportAsync(inputStream, options, progressCallback, cancellationToken);
        }
    }
}
