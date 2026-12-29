using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Moq;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.CustomerModule.Data.Authorization;
using VirtoCommerce.CustomerModule.Data.Services;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Security.Authorization;
using Xunit;
using static VirtoCommerce.CustomerModule.Core.ModuleConstants.MembershipStatuses;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.Claims;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.Permissions;

namespace VirtoCommerce.CustomerModule.Tests.Authorization;

public class OrganizationLoginOnBehalfAuthorizationHandlerTests
{
    private const string _organizationA = "organization-a";
    private const string _organizationB = "organization-b";
    private const string _operatorUserId = "operator-user";
    private const string _operatorMemberId = "operator-member";
    private const string _targetUserId = "target-user";
    private const string _targetMemberId = "target-member";
    private const string _roleId = "role";
    private const string _anotherPermission = "another:permission";

    private readonly Mock<IMemberService> _memberServiceMock = new();
    private readonly Mock<IOrganizationMembershipSearchService> _membershipSearchServiceMock = new();
    private readonly Mock<RoleManager<Role>> _roleManagerMock = new(Mock.Of<IRoleStore<Role>>(), null, null, null, null);
    private readonly Mock<IOrganizationRoleAssignmentAuthorizer> _roleAssignmentAuthorizerMock = new();
    private readonly List<OrganizationMembership> _memberships = [];
    private readonly Organization _organization = new() { Id = _organizationA, Roles = [] };

    public OrganizationLoginOnBehalfAuthorizationHandlerTests()
    {
        ClaimsPrincipalExtensions.UserIdClaimTypes = [ClaimTypes.NameIdentifier];

        _membershipSearchServiceMock
            .Setup(x => x.SearchAsync(It.IsAny<OrganizationMembershipSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((OrganizationMembershipSearchCriteria criteria, bool _) => new OrganizationMembershipSearchResult
            {
                Results = _memberships
                    .Where(x => x.UserId == criteria.UserId &&
                                (x.OrganizationId == criteria.OrganizationId || criteria.OrganizationIds?.Contains(x.OrganizationId) == true))
                    .ToList(),
            });

        _membershipSearchServiceMock
            .Setup(x => x.GetRolesByUserAndOrgAsync(It.IsAny<string>(), It.IsAny<OrganizationMembership>()))
            .ReturnsAsync((string organizationId, OrganizationMembership membership) => (membership?.Roles ?? [])
                .Select(x => new OrganizationRole { RoleId = x.RoleId })
                .Concat(organizationId == _organizationA ? _organization.Roles : [])
                .ToList());

        _memberServiceMock
            .Setup(x => x.GetByIdAsync(_organizationA, responseGroup: null, memberType: nameof(Organization)))
            .ReturnsAsync(_organization);
    }

    [Theory]
    [InlineData(_organizationA, true)]
    [InlineData(_organizationB, false)]
    [InlineData(null, false)]
    public async Task HandleAsync_OperatorHasPermissionInOrganizationA_SucceedsOnlyForItsMember(string targetOrganizationId, bool expectedHasSucceeded)
    {
        // Arrange
        SetupRole(SecurityLoginOnBehalf, new OrganizationScope());
        SetupMember(_operatorMemberId, _organizationA, _organizationB);
        AddMembership(_operatorUserId, _organizationA, Approved, isLocked: false, _roleId);
        AddMembership(_operatorUserId, _organizationB, Approved, isLocked: false);

        string[] targetOrganizationIds = targetOrganizationId is null ? [] : [targetOrganizationId];
        SetupMember(_targetMemberId, targetOrganizationIds);

        var context = CreateContext(nameof(UserType.Customer));
        var handler = CreateHandler();

        // Act
        await handler.HandleAsync(context);

        // Assert
        Assert.Equal(expectedHasSucceeded, context.HasSucceeded);
    }

    [Theory]
    [InlineData(Approved, false, true)]
    [InlineData(Approved, true, false)]
    [InlineData(Invited, false, false)]
    [InlineData(Rejected, false, false)]
    [InlineData(Deleted, false, false)]
    public async Task HandleAsync_TargetMembership_SucceedsOnlyForActiveMember(string status, bool isLocked, bool expectedHasSucceeded)
    {
        // Arrange
        SetupRole(SecurityLoginOnBehalf, new OrganizationScope());
        SetupMember(_operatorMemberId, _organizationA);
        AddMembership(_operatorUserId, _organizationA, Approved, isLocked: false, _roleId);
        SetupMember(_targetMemberId, _organizationA);
        AddMembership(_targetUserId, _organizationA, status, isLocked);

        var context = CreateContext(nameof(UserType.Customer));
        var handler = CreateHandler();

        // Act
        await handler.HandleAsync(context);

        // Assert
        Assert.Equal(expectedHasSucceeded, context.HasSucceeded);
    }

    [Theory]
    [InlineData(Approved, false, true)]
    [InlineData(Approved, true, false)]
    [InlineData(Rejected, false, false)]
    public async Task HandleAsync_OperatorMembership_SucceedsOnlyForActiveOperator(string status, bool isLocked, bool expectedHasSucceeded)
    {
        // Arrange
        SetupRole(SecurityLoginOnBehalf, new OrganizationScope());
        SetupMember(_operatorMemberId, _organizationA);
        AddMembership(_operatorUserId, _organizationA, status, isLocked, _roleId);
        SetupMember(_targetMemberId, _organizationA);

        var context = CreateContext(nameof(UserType.Customer));
        var handler = CreateHandler();

        // Act
        await handler.HandleAsync(context);

        // Assert
        Assert.Equal(expectedHasSucceeded, context.HasSucceeded);
    }

    [Theory]
    [InlineData(nameof(UserType.Customer), false, true)]
    [InlineData(null, false, true)]
    [InlineData("", false, true)]
    [InlineData(nameof(UserType.Manager), false, false)]
    [InlineData(nameof(UserType.Administrator), false, false)]
    [InlineData(nameof(UserType.Customer), true, false)]
    [InlineData(null, true, false)]
    [InlineData("", true, false)]
    public async Task HandleAsync_TargetAccountType_SucceedsOnlyForCustomer(string userType, bool isAdministrator, bool expectedHasSucceeded)
    {
        // Arrange
        SetupRole(SecurityLoginOnBehalf, new OrganizationScope());
        SetupMember(_operatorMemberId, _organizationA);
        AddMembership(_operatorUserId, _organizationA, Approved, isLocked: false, _roleId);
        SetupMember(_targetMemberId, _organizationA);

        var context = CreateContext(userType, isAdministrator);
        var handler = CreateHandler();

        // Act
        await handler.HandleAsync(context);

        // Assert
        Assert.Equal(expectedHasSucceeded, context.HasSucceeded);
    }

    [Theory]
    [InlineData(SecurityLoginOnBehalf, true, true)]
    [InlineData(SecurityLoginOnBehalf, false, false)]
    [InlineData(_anotherPermission, true, false)]
    public async Task HandleAsync_OrganizationRole_SucceedsOnlyForPermissionWithOrganizationScope(string permission, bool hasScope, bool expectedHasSucceeded)
    {
        // Arrange
        PermissionScope[] scopes = hasScope ? [new OrganizationScope()] : [];
        SetupRole(permission, scopes);
        SetupMember(_operatorMemberId, _organizationA);
        AddMembership(_operatorUserId, _organizationA, Approved, isLocked: false, _roleId);
        SetupMember(_targetMemberId, _organizationA);

        var context = CreateContext(nameof(UserType.Customer));
        var handler = CreateHandler();

        // Act
        await handler.HandleAsync(context);

        // Assert
        Assert.Equal(expectedHasSucceeded, context.HasSucceeded);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(_roleId, true)]
    [InlineData("another-role", false)]
    public async Task HandleAsync_RoleAssignedToOrganization_SucceedsUnlessWhitelistExcludesRole(string whitelistedRoleId, bool expectedHasSucceeded)
    {
        // Arrange
        SetupRole(SecurityLoginOnBehalf, new OrganizationScope());
        _organization.Roles = [new OrganizationRole { RoleId = _roleId }];
        SetupMember(_operatorMemberId, _organizationA);
        SetupMember(_targetMemberId, _organizationA);

        string[] whitelist = whitelistedRoleId is null ? [] : [whitelistedRoleId];

        _roleAssignmentAuthorizerMock
            .Setup(x => x.GetAllowedOrganizationRoleIdsAsync())
            .ReturnsAsync(whitelist);

        var context = CreateContext(nameof(UserType.Customer));
        var handler = CreateHandler();

        // Act
        await handler.HandleAsync(context);

        // Assert
        Assert.Equal(expectedHasSucceeded, context.HasSucceeded);
    }

    private void SetupRole(string permission, params PermissionScope[] scopes)
    {
        var role = new Role
        {
            Id = _roleId,
            Permissions = [new Permission { Name = permission, AssignedScopes = scopes }],
        };

        _roleManagerMock
            .Setup(x => x.FindByIdAsync(_roleId))
            .ReturnsAsync(role);
    }

    private void SetupMember(string memberId, params string[] organizationIds)
    {
        _memberServiceMock
            .Setup(x => x.GetByIdAsync(memberId, responseGroup: null, memberType: null))
            .ReturnsAsync(new Contact { Id = memberId, Organizations = organizationIds });
    }

    private void AddMembership(string userId, string organizationId, string status, bool isLocked, params string[] roleIds)
    {
        var membership = new OrganizationMembership
        {
            UserId = userId,
            OrganizationId = organizationId,
            Status = status,
            IsLocked = isLocked,
            Roles = roleIds.Select(x => new OrganizationMembershipRole { RoleId = x }).ToList(),
        };

        _memberships.Add(membership);
    }

    private static AuthorizationHandlerContext CreateContext(string targetUserType, bool isAdministrator = false)
    {
        Claim[] operatorClaims =
        [
            new(ClaimTypes.NameIdentifier, _operatorUserId),
            new(MemberIdClaimType, _operatorMemberId),
        ];

        var operatorPrincipal = new ClaimsPrincipal(new ClaimsIdentity(operatorClaims, "test"));

        var target = new ApplicationUser
        {
            Id = _targetUserId,
            MemberId = _targetMemberId,
            UserType = targetUserType,
            IsAdministrator = isAdministrator,
        };

        return new AuthorizationHandlerContext([new LoginOnBehalfRequirement()], operatorPrincipal, target);
    }

    private OrganizationLoginOnBehalfAuthorizationHandler CreateHandler()
    {
        var organizationAccessService = new OrganizationAccessService(
            _memberServiceMock.Object,
            _membershipSearchServiceMock.Object,
            () => _roleManagerMock.Object,
            _roleAssignmentAuthorizerMock.Object);

        return new OrganizationLoginOnBehalfAuthorizationHandler(organizationAccessService);
    }
}
