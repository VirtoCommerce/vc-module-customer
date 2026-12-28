using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Moq;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.CustomerModule.Data.Services;
using VirtoCommerce.Platform.Core.Security;
using Xunit;
using static VirtoCommerce.CustomerModule.Core.ModuleConstants.MembershipStatuses;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.Permissions;

namespace VirtoCommerce.CustomerModule.Tests;

public class OrganizationAccessServiceTests
{
    private const string _organizationA = "organization-a";
    private const string _organizationB = "organization-b";
    private const string _organizationC = "organization-c";
    private const string _userId = "user";
    private const string _memberId = "member";
    private const string _roleId = "role";

    private readonly Mock<IMemberService> _memberServiceMock = new();
    private readonly Mock<IOrganizationMembershipSearchService> _membershipSearchServiceMock = new();
    private readonly Mock<RoleManager<Role>> _roleManagerMock = new(Mock.Of<IRoleStore<Role>>(), null, null, null, null);
    private readonly List<OrganizationMembership> _memberships = [];

    public OrganizationAccessServiceTests()
    {
        _membershipSearchServiceMock
            .Setup(x => x.SearchAsync(It.IsAny<OrganizationMembershipSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync(() => new OrganizationMembershipSearchResult { Results = _memberships, TotalCount = _memberships.Count });

        _membershipSearchServiceMock
            .Setup(x => x.GetRolesByUserAndOrgAsync(It.IsAny<string>(), It.IsAny<OrganizationMembership>()))
            .ReturnsAsync((string _, OrganizationMembership membership) => (membership?.Roles ?? [])
                .Select(x => new OrganizationRole { RoleId = x.RoleId })
                .ToList());
    }

    [Theory]
    [InlineData("organization-a", false, true)]
    [InlineData("organization-a", true, false)]
    [InlineData("ORGANIZATION-A", true, false)]
    public async Task IsActiveMemberAsync_OrganizationIdInAnyCase_ReturnsFalseForLockedMember(string organizationId, bool isLocked, bool expectedIsActive)
    {
        // Arrange
        SetupMember(_organizationA);
        AddMembership(_userId, _organizationA, isLocked);

        var service = CreateService();

        // Act
        var isActive = await service.IsActiveMemberAsync(_userId, _memberId, organizationId);

        // Assert
        Assert.Equal(expectedIsActive, isActive);
    }

    [Theory]
    [InlineData(_userId, true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public async Task IsActiveMemberAsync_UserId_ReturnsFalseWhenEmpty(string userId, bool expectedIsActive)
    {
        // Arrange
        SetupMember(_organizationA);

        var service = CreateService();

        // Act
        var isActive = await service.IsActiveMemberAsync(userId, _memberId, _organizationA);

        // Assert
        Assert.Equal(expectedIsActive, isActive);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task GetAccessibleOrganizationIdsAsync_EmptyUserId_ReturnsNothing(string userId)
    {
        // Arrange
        string[] organizationIds = [_organizationA, _organizationB];
        var member = new Contact { Id = _memberId, Organizations = organizationIds };

        var service = CreateService();

        // Act
        var accessibleOrganizationIds = await service.GetAccessibleOrganizationIdsAsync(userId, member, organizationIds);

        // Assert
        Assert.Empty(accessibleOrganizationIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task GetOrganizationScopedRoleIdsAsync_EmptyUserId_DoesNotReturnRolesOfAnotherUser(string userId)
    {
        // Arrange
        SetupMember(_organizationA);
        AddMembership("another-user", _organizationA, isLocked: false, _roleId);

        var service = CreateService();

        // Act
        var roleIds = await service.GetOrganizationScopedRoleIdsAsync(userId, _memberId, _organizationA);

        // Assert
        Assert.Empty(roleIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task GetPermittedOrganizationIdsAsync_EmptyUserId_DoesNotUsePermissionOfAnotherUser(string userId)
    {
        // Arrange
        SetupRole();
        SetupMember(_organizationA);
        AddMembership("another-user", _organizationA, isLocked: false, _roleId);

        var service = CreateService();

        // Act
        var organizationIds = await service.GetPermittedOrganizationIdsAsync(userId, _memberId, SecurityLoginOnBehalf);

        // Assert
        Assert.Empty(organizationIds);
    }

    [Fact]
    public async Task GetPermittedOrganizationIdsAsync_SeveralOrganizations_LoadsMembershipsOnce()
    {
        // Arrange
        SetupRole();
        SetupMember(_organizationA, _organizationB, _organizationC);
        AddMembership(_userId, _organizationA, isLocked: false, _roleId);
        AddMembership(_userId, _organizationB, isLocked: true, _roleId);
        AddMembership(_userId, _organizationC, isLocked: false, _roleId);

        string[] expectedOrganizationIds = [_organizationA, _organizationC];
        var service = CreateService();

        // Act
        var organizationIds = await service.GetPermittedOrganizationIdsAsync(_userId, _memberId, SecurityLoginOnBehalf);

        // Assert
        Assert.Equal(expectedOrganizationIds, organizationIds);
        _membershipSearchServiceMock.Verify(x => x.SearchAsync(It.IsAny<OrganizationMembershipSearchCriteria>(), It.IsAny<bool>()), Times.Once);
    }

    [Fact]
    public async Task GetPermittedOrganizationIdsAsync_MemberWithoutOrganizations_ReturnsNothing()
    {
        // Arrange
        SetupRole();
        SetupMember();
        AddMembership(_userId, _organizationA, isLocked: false, _roleId);

        var service = CreateService();

        // Act
        var organizationIds = await service.GetPermittedOrganizationIdsAsync(_userId, _memberId, SecurityLoginOnBehalf);

        // Assert
        Assert.Empty(organizationIds);
    }

    private void SetupMember(params string[] organizationIds)
    {
        _memberServiceMock
            .Setup(x => x.GetByIdAsync(_memberId, responseGroup: null, memberType: null))
            .ReturnsAsync(new Contact { Id = _memberId, Organizations = organizationIds });
    }

    private void AddMembership(string userId, string organizationId, bool isLocked, params string[] roleIds)
    {
        var membership = new OrganizationMembership
        {
            UserId = userId,
            OrganizationId = organizationId,
            Status = Approved,
            IsLocked = isLocked,
            Roles = roleIds.Select(x => new OrganizationMembershipRole { RoleId = x }).ToList(),
        };

        _memberships.Add(membership);
    }

    private OrganizationAccessService CreateService()
    {
        return new OrganizationAccessService(
            _memberServiceMock.Object,
            _membershipSearchServiceMock.Object,
            () => _roleManagerMock.Object,
            Mock.Of<IOrganizationRoleAssignmentAuthorizer>());
    }

    private void SetupRole()
    {
        var role = new Role
        {
            Id = _roleId,
            Permissions = [new Permission { Name = SecurityLoginOnBehalf, AssignedScopes = [new OrganizationScope()] }],
        };

        _roleManagerMock
            .Setup(x => x.FindByIdAsync(_roleId))
            .ReturnsAsync(role);
    }
}
