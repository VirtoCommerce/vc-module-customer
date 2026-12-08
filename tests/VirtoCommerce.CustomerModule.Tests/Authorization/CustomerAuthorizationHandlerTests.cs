using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Moq;
using VirtoCommerce.CustomerModule.Core;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Model.Search;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.CustomerModule.Web.Authorization;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.JsonConverters;
using VirtoCommerce.Platform.Core.Security;
using Xunit;
using Permissions = VirtoCommerce.CustomerModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CustomerModule.Tests.Authorization;

public class CustomerAuthorizationHandlerTests
{
    private const string CurrentUserId = "current-user";
    private const string CurrentContactId = "current-contact";
    private const string OwnOrgId = "own-org";
    private const string ForeignOrgId = "foreign-org";
    private const string TargetContactId = "target-contact";
    private const string TargetUserId = "target-user";

    private readonly Mock<IMemberService> _memberServiceMock = new();
    private readonly Mock<IOrganizationMembershipSearchService> _membershipSearchServiceMock = new();
    private readonly Mock<UserManager<ApplicationUser>> _userManagerMock = new(new Mock<IUserStore<ApplicationUser>>().Object, null, null, null, null, null, null, null, null);
    private readonly MvcNewtonsoftJsonOptions _jsonOptions = new();

    public CustomerAuthorizationHandlerTests()
    {
        AbstractTypeFactory<PermissionScope>.RegisterType<AssociatedOrganizationsOnlyScope>();
        PolymorphJsonConverter.RegisterTypeForDiscriminator(typeof(PermissionScope), nameof(PermissionScope.Type));
        _jsonOptions.SerializerSettings.Converters.Add(new PolymorphJsonConverter());

        _userManagerMock
            .Setup(x => x.GetUserAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(new ApplicationUser { Id = CurrentUserId, MemberId = CurrentContactId });

        SetupCurrentContact([OwnOrgId]);

        _membershipSearchServiceMock
            .Setup(x => x.SearchAsync(It.IsAny<OrganizationMembershipSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync(new OrganizationMembershipSearchResult { Results = [] });
    }

    [Fact]
    public async Task Update_BodyListsOwnOrganization_StoredContactOutOfScope_Fails()
    {
        // Arrange
        SetupStoredContact(TargetContactId, organizations: [ForeignOrgId]);
        var body = new Contact { Id = TargetContactId, Organizations = [OwnOrgId] };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Update, body);

        // Assert
        Assert.False(succeeded);
    }

    [Fact]
    public async Task Update_OwnContact_AddsAssociatedOrganization_Fails()
    {
        // Arrange
        var body = new Contact { Id = CurrentContactId, Organizations = [OwnOrgId], AssociatedOrganizations = [OwnOrgId, ForeignOrgId] };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Update, body);

        // Assert
        Assert.False(succeeded);
    }

    [Fact]
    public async Task Update_OwnContact_KeepsAssociatedOrganizations_Succeeds()
    {
        // Arrange
        var body = new Contact { Id = CurrentContactId, FirstName = "New name", Organizations = [OwnOrgId], AssociatedOrganizations = [OwnOrgId] };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Update, body);

        // Assert
        Assert.True(succeeded);
    }

    [Fact]
    public async Task Update_AddsOrganizationOutsideScope_Fails()
    {
        // Arrange
        SetupStoredContact(TargetContactId, organizations: [OwnOrgId]);
        var body = new Contact { Id = TargetContactId, Organizations = [OwnOrgId, ForeignOrgId] };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Update, body);

        // Assert
        Assert.False(succeeded);
    }

    [Fact]
    public async Task Update_RemovesOrganizationOutsideScope_Fails()
    {
        // Arrange
        SetupStoredContact(TargetContactId, organizations: [OwnOrgId, ForeignOrgId]);
        var body = new Contact { Id = TargetContactId, Organizations = [OwnOrgId] };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Update, body);

        // Assert
        Assert.False(succeeded);
    }

    [Fact]
    public async Task Update_StoredContactInScope_RelationsNotSent_Succeeds()
    {
        // Arrange
        SetupStoredContact(TargetContactId, organizations: [OwnOrgId, ForeignOrgId]);
        var body = new Contact { Id = TargetContactId, FirstName = "Changed", Organizations = null, AssociatedOrganizations = null };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Update, body);

        // Assert
        Assert.True(succeeded);
    }

    [Fact]
    public async Task Update_StoredContactInScope_SameOrganizations_Succeeds()
    {
        // Arrange
        SetupStoredContact(TargetContactId, organizations: [OwnOrgId, ForeignOrgId]);
        var body = new Contact { Id = TargetContactId, Organizations = [ForeignOrgId, OwnOrgId] };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Update, body);

        // Assert
        Assert.True(succeeded);
    }

    [Fact]
    public async Task Update_BulkWithOneContactOutOfScope_Fails()
    {
        // Arrange
        SetupStoredContact(TargetContactId, organizations: [ForeignOrgId]);
        SetupStoredContact("in-scope-contact", organizations: [OwnOrgId]);
        Member[] body =
        [
            new Contact { Id = "in-scope-contact", Organizations = [OwnOrgId] },
            new Contact { Id = TargetContactId, Organizations = [OwnOrgId] },
        ];

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Update, body);

        // Assert
        Assert.False(succeeded);
    }

    [Fact]
    public async Task Create_NewContactInScope_Succeeds()
    {
        // Arrange
        var body = new Contact { Organizations = [OwnOrgId] };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Create, body);

        // Assert
        Assert.True(succeeded);
    }

    [Fact]
    public async Task Create_NewContactWithAssociatedOrganizations_Fails()
    {
        // Arrange
        var body = new Contact { Organizations = [OwnOrgId], AssociatedOrganizations = [OwnOrgId] };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Create, body);

        // Assert
        Assert.False(succeeded);
    }

    [Fact]
    public async Task Search_CallerWithoutAssociatedOrganizations_Fails()
    {
        // Arrange
        SetupCurrentContact([]);
        var criteria = new MembersSearchCriteria { DeepSearch = true };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Read, criteria);

        // Assert
        Assert.False(succeeded);
        Assert.Null(criteria.ObjectIds);
    }

    [Fact]
    public async Task Search_CallerWithAssociatedOrganizations_RestrictsToScope()
    {
        // Arrange
        var criteria = new MembersSearchCriteria { DeepSearch = true };

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Read, criteria);

        // Assert
        Assert.True(succeeded);
        Assert.Equal([OwnOrgId], criteria.ObjectIds);
    }

    [Theory]
    [InlineData(ModuleConstants.MembershipStatuses.Invited, false)]
    [InlineData(ModuleConstants.MembershipStatuses.Rejected, false)]
    [InlineData(ModuleConstants.MembershipStatuses.Deleted, false)]
    [InlineData(ModuleConstants.MembershipStatuses.Approved, true)]
    public async Task Read_ContactOfOwnOrganization_DependsOnMembershipStatus(string membershipStatus, bool expected)
    {
        // Arrange
        var stored = SetupStoredContact(TargetContactId, organizations: [OwnOrgId], userId: TargetUserId);
        SetupTargetMembership(membershipStatus);

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Read, stored);

        // Assert
        Assert.Equal(expected, succeeded);
    }

    [Fact]
    public async Task Read_MembershipWithoutStatus_UsesContactStatus()
    {
        // Arrange
        var stored = SetupStoredContact(TargetContactId, organizations: [OwnOrgId], userId: TargetUserId);
        stored.Status = ModuleConstants.MembershipStatuses.Invited;
        SetupTargetMembership(membershipStatus: null);

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Read, stored);

        // Assert
        Assert.False(succeeded);
    }

    private void SetupTargetMembership(string membershipStatus)
    {
        _membershipSearchServiceMock
            .Setup(x => x.SearchAsync(It.Is<OrganizationMembershipSearchCriteria>(c => c.UserIds.Contains(TargetUserId)), It.IsAny<bool>()))
            .ReturnsAsync(new OrganizationMembershipSearchResult
            {
                TotalCount = 1,
                Results = [new OrganizationMembership { UserId = TargetUserId, OrganizationId = OwnOrgId, Status = membershipStatus }],
            });
    }

    [Fact]
    public async Task Read_ContactWithoutMembershipRows_UsesOrganizations()
    {
        // Arrange
        var stored = SetupStoredContact(TargetContactId, organizations: [OwnOrgId], userId: TargetUserId);

        // Act
        var succeeded = await AuthorizeScopedAsync(Permissions.Read, stored);

        // Assert
        Assert.True(succeeded);
    }

    [Fact]
    public async Task Update_OrganizationInScope_Succeeds_OtherOrganizationFails()
    {
        // Act
        var ownSucceeded = await AuthorizeScopedAsync(Permissions.Update, new Organization { Id = OwnOrgId });
        var foreignSucceeded = await AuthorizeScopedAsync(Permissions.Update, new Organization { Id = ForeignOrgId });

        // Assert
        Assert.True(ownSucceeded);
        Assert.False(foreignSucceeded);
    }

    [Fact]
    public async Task GlobalPermission_Succeeds_WithoutScopeChecks()
    {
        // Arrange
        SetupStoredContact(TargetContactId, organizations: [ForeignOrgId]);
        var body = new Contact { Id = TargetContactId, Organizations = [ForeignOrgId], AssociatedOrganizations = [ForeignOrgId] };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(PlatformConstants.Security.Claims.PermissionClaimType, Permissions.Update)], "test"));

        // Act
        var succeeded = await AuthorizeAsync(principal, Permissions.Update, body);

        // Assert
        Assert.True(succeeded);
    }

    private void SetupCurrentContact(List<string> associatedOrganizations)
    {
        var currentContact = new Contact
        {
            Id = CurrentContactId,
            Organizations = [OwnOrgId],
            AssociatedOrganizations = associatedOrganizations,
            SecurityAccounts = [new ApplicationUser { Id = CurrentUserId }],
        };

        _memberServiceMock
            .Setup(x => x.GetByIdAsync(CurrentContactId, It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(currentContact);
    }

    private Contact SetupStoredContact(string id, List<string> organizations, string userId = null)
    {
        var contact = new Contact
        {
            Id = id,
            Organizations = organizations,
            AssociatedOrganizations = [],
            SecurityAccounts = userId == null ? [] : [new ApplicationUser { Id = userId }],
        };

        _memberServiceMock
            .Setup(x => x.GetByIdAsync(id, It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(contact);

        return contact;
    }

    private Task<bool> AuthorizeScopedAsync(string permissionName, object resource)
    {
        var permission = new Permission { Name = permissionName, AssignedScopes = [new AssociatedOrganizationsOnlyScope()] };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([permission.ToClaim(_jsonOptions.SerializerSettings)], "test"));

        return AuthorizeAsync(principal, permissionName, resource);
    }

    private async Task<bool> AuthorizeAsync(ClaimsPrincipal principal, string permissionName, object resource)
    {
        var requirement = new CustomerAuthorizationRequirement(permissionName);
        var context = new AuthorizationHandlerContext([requirement], principal, resource);
        var handler = new CustomerAuthorizationHandler(
            Options.Create(_jsonOptions),
            () => _userManagerMock.Object,
            _memberServiceMock.Object,
            _membershipSearchServiceMock.Object);

        await handler.HandleAsync(context);

        return context.HasSucceeded;
    }
}
