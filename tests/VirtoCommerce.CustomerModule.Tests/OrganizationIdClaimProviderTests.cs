using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Moq;
using OpenIddict.Abstractions;
using VirtoCommerce.CustomerModule.Core;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.CustomerModule.Data.OpenIddict;
using VirtoCommerce.CustomerModule.Data.Services;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Security.OpenIddict;
using Xunit;
using static VirtoCommerce.CustomerModule.Core.ModuleConstants.Security;

namespace VirtoCommerce.CustomerModule.Tests;

public class OrganizationIdClaimProviderTests
{
    private const string OrgId = "org1";
    private const string OrgId2 = "org2";
    private const string MemberId = "member1";
    private const string UserId = "user1";

    private readonly Mock<IMemberService> _memberServiceMock = new();
    private readonly Mock<IOrganizationMembershipSearchService> _membershipServiceMock = new();
    private readonly Mock<RoleManager<Role>> _roleManagerMock = new(new Mock<IRoleStore<Role>>().Object, null, null, null, null);

    public OrganizationIdClaimProviderTests()
    {
        _membershipServiceMock
            .Setup(s => s.SearchAsync(It.IsAny<OrganizationMembershipSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync(new OrganizationMembershipSearchResult { Results = [] });

        _membershipServiceMock
            .Setup(s => s.GetRolesByUserAndOrgAsync(It.IsAny<string>(), It.IsAny<OrganizationMembership>()))
            .ReturnsAsync([]);
    }

    [Fact]
    public async Task SetClaimsAsync_AutoDetect_CurrentOrgIsInvited_SkipsItAndUsesAccessibleOrg()
    {
        //Arrange
        var user = new ApplicationUser { Id = UserId, MemberId = MemberId };
        _memberServiceMock.Setup(s => s.GetByIdAsync(MemberId, null, null))
            .ReturnsAsync(new Contact { Id = MemberId, Organizations = [OrgId, OrgId2], CurrentOrganizationId = OrgId });

        _membershipServiceMock
            .Setup(s => s.SearchAsync(
                It.Is<OrganizationMembershipSearchCriteria>(c => c.UserId == UserId && c.OrganizationIds != null && c.OrganizationIds.Contains(OrgId)),
                It.IsAny<bool>()))
            .ReturnsAsync(new OrganizationMembershipSearchResult
            {
                Results = [new OrganizationMembership { OrganizationId = OrgId, Status = ModuleConstants.MembershipStatuses.Invited }],
            });

        var principal = new ClaimsPrincipal(new ClaimsIdentity());
        var context = BuildContext(orgId: null, user: user);

        var provider = GetProvider();

        // Act
        await provider.SetClaimsAsync(principal, context);

        // Assert — must NOT be the still-Invited org1; must fall through to the accessible org2
        Assert.Equal(OrgId2, principal.FindFirstValue(Claims.OrganizationId));
    }

    [Fact]
    public async Task SetClaimsAsync_ExplicitOrganizationIdRequested_UsesItVerbatim()
    {
        var user = new ApplicationUser { Id = UserId, MemberId = MemberId };
        var principal = new ClaimsPrincipal(new ClaimsIdentity());
        var context = BuildContext(OrgId, user: user);

        var provider = GetProvider();

        await provider.SetClaimsAsync(principal, context);

        Assert.Equal(OrgId, principal.FindFirstValue(Claims.OrganizationId));
    }

    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "Purchasing agent" }, false)]
    public async Task SetClaimsAsync_OrganizationRoleNotOnTheWhitelist_GivesNoPermissions(string[] whitelist, bool expectAdminPermission)
    {
        // Arrange
        var user = new ApplicationUser { Id = UserId, MemberId = MemberId };
        _memberServiceMock.Setup(s => s.GetByIdAsync(MemberId, null, null))
            .ReturnsAsync(new Contact { Id = MemberId, Organizations = [OrgId] });
        _memberServiceMock.Setup(s => s.GetByIdAsync(OrgId, null, nameof(Organization)))
            .ReturnsAsync(new Organization { Id = OrgId, Roles = [new OrganizationRole { RoleId = "role-admin", RoleName = "Administrator role" }] });
        _membershipServiceMock
            .Setup(s => s.GetRolesByUserAndOrgAsync(OrgId, It.IsAny<OrganizationMembership>()))
            .ReturnsAsync([new OrganizationRole { RoleId = "role-admin" }, new OrganizationRole { RoleId = "role-buyer" }]);

        SetupRole("role-admin", "Administrator role", "platform:security:update");
        SetupRole("role-buyer", "Purchasing agent", "order:read");

        var roleAuthorizer = new Mock<IOrganizationRoleAssignmentAuthorizer>();
        roleAuthorizer.Setup(x => x.GetAllowedOrganizationRoleIdsAsync()).ReturnsAsync(whitelist);

        var principal = new ClaimsPrincipal(new ClaimsIdentity());
        var provider = GetProvider(roleAuthorizer.Object);

        // Act
        await provider.SetClaimsAsync(principal, BuildContext(OrgId, user));

        // Assert
        var permissions = principal.FindAll(VirtoCommerce.Platform.Core.PlatformConstants.Security.Claims.PermissionClaimType).Select(x => x.Value).ToList();
        Assert.Contains("order:read", permissions);
        Assert.Equal(expectAdminPermission, permissions.Contains("platform:security:update"));
    }

    [Theory]
    // The stored role name is written by the client: a matching name does not make a role allowed
    [InlineData("Purchasing agent", false, false)]
    // A role the membership itself holds stays effective
    [InlineData("Administrator role", true, true)]
    public async Task SetClaimsAsync_WhitelistIsMatchedOnTheRealRole(string storedRoleName, bool membershipHasRole, bool expectAdminPermission)
    {
        // Arrange
        var user = new ApplicationUser { Id = UserId, MemberId = MemberId };
        _memberServiceMock.Setup(s => s.GetByIdAsync(MemberId, null, null))
            .ReturnsAsync(new Contact { Id = MemberId, Organizations = [OrgId] });
        _memberServiceMock.Setup(s => s.GetByIdAsync(OrgId, null, nameof(Organization)))
            .ReturnsAsync(new Organization { Id = OrgId, Roles = [new OrganizationRole { RoleId = "role-admin", RoleName = storedRoleName }] });
        var membership = new OrganizationMembership
        {
            OrganizationId = OrgId,
            Status = ModuleConstants.MembershipStatuses.Approved,
            Roles = membershipHasRole ? [new OrganizationMembershipRole { RoleId = "role-admin" }] : [],
        };
        _membershipServiceMock
            .Setup(s => s.SearchAsync(It.Is<OrganizationMembershipSearchCriteria>(c => c.UserId == UserId && c.OrganizationId == OrgId), It.IsAny<bool>()))
            .ReturnsAsync(new OrganizationMembershipSearchResult { Results = [membership] });
        _membershipServiceMock
            .Setup(s => s.GetRolesByUserAndOrgAsync(OrgId, It.IsAny<OrganizationMembership>()))
            .ReturnsAsync([new OrganizationRole { RoleId = "role-admin" }]);
        SetupRole("role-admin", "Administrator role", "platform:security:update");

        var roleAuthorizer = new Mock<IOrganizationRoleAssignmentAuthorizer>();
        roleAuthorizer.Setup(x => x.GetAllowedOrganizationRoleIdsAsync()).ReturnsAsync(["Purchasing agent"]);

        var principal = new ClaimsPrincipal(new ClaimsIdentity());
        var provider = GetProvider(roleAuthorizer.Object);

        // Act
        await provider.SetClaimsAsync(principal, BuildContext(OrgId, user));

        // Assert
        var permissions = principal.FindAll(VirtoCommerce.Platform.Core.PlatformConstants.Security.Claims.PermissionClaimType).Select(x => x.Value).ToList();
        Assert.Equal(expectAdminPermission, permissions.Contains("platform:security:update"));
    }

    private void SetupRole(string id, string name, string permission)
    {
        var role = new Role { Id = id, Name = name };
        _roleManagerMock.Setup(x => x.FindByIdAsync(id)).ReturnsAsync(role);
        _roleManagerMock.Setup(x => x.GetClaimsAsync(role))
            .ReturnsAsync([new Claim(VirtoCommerce.Platform.Core.PlatformConstants.Security.Claims.PermissionClaimType, permission)]);
    }

    private OrganizationIdClaimProvider GetProvider() =>
        GetProvider(Mock.Of<IOrganizationRoleAssignmentAuthorizer>());

    private OrganizationIdClaimProvider GetProvider(IOrganizationRoleAssignmentAuthorizer roleAuthorizer)
    {
        var organizationAccessService = new OrganizationAccessService(
            _memberServiceMock.Object,
            _membershipServiceMock.Object,
            () => _roleManagerMock.Object,
            roleAuthorizer);

        return new OrganizationIdClaimProvider(_memberServiceMock.Object, () => _roleManagerMock.Object, organizationAccessService);
    }

    private static TokenRequestContext BuildContext(string orgId, ApplicationUser user)
    {
        var request = new OpenIddictRequest();
        if (orgId != null)
        {
            request.SetParameter(Parameters.OrganizationId, orgId);
        }

        return new TokenRequestContext { Request = request, User = user };
    }
}
