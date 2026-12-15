using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Moq;
using VirtoCommerce.CustomerModule.Core;
using VirtoCommerce.CustomerModule.Data.Services;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Settings;
using Xunit;

namespace VirtoCommerce.CustomerModule.Tests;

public class OrganizationRoleAssignmentAuthorizerTests
{
    private static readonly Role _buyer = new() { Id = "role-buyer", Name = "Purchasing agent" };
    private static readonly Role _admin = new() { Id = "role-admin", Name = "Administrator role" };

    private readonly Mock<RoleManager<Role>> _roleManager = new(new Mock<IRoleStore<Role>>().Object, null, null, null, null);
    private readonly Mock<IUserSecurityChangeAuthorizer> _securityChangeAuthorizer = new();
    private readonly Mock<ISettingsManager> _settingsManager = new();
    private readonly ClaimsPrincipal _principal = new(new ClaimsIdentity("test"));

    private string[] _organizationWhitelist = [];
    private string[] _membershipWhitelist = [];

    public OrganizationRoleAssignmentAuthorizerTests()
    {
        foreach (var role in new[] { _buyer, _admin })
        {
            _roleManager.Setup(x => x.FindByIdAsync(role.Id)).ReturnsAsync(role);
        }

        _securityChangeAuthorizer
            .Setup(x => x.GetRoleDenialReasons(It.IsAny<ClaimsPrincipal>(), It.IsAny<Role>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns([]);

        SetupWhitelist(ModuleConstants.Settings.General.OrganizationRolesWhitelist, () => _organizationWhitelist);
        SetupWhitelist(ModuleConstants.Settings.General.MembershipRolesWhitelist, () => _membershipWhitelist);
    }

    [Fact]
    public async Task UnchangedRoles_AreNotChecked()
    {
        var result = await CreateAuthorizer().CheckOrganizationRolesAsync(_principal, [_admin.Id], [_admin.Id.ToUpperInvariant()]);

        Assert.True(result.Succeeded);
        _securityChangeAuthorizer.Verify(x => x.GetRoleDenialReasons(It.IsAny<ClaimsPrincipal>(), It.IsAny<Role>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AddedRole_NotFound_IsAValidationError()
    {
        var result = await CreateAuthorizer().CheckOrganizationRolesAsync(_principal, [], ["missing"]);

        Assert.False(result.IsValid);
        Assert.True(result.IsAllowed);
    }

    [Fact]
    public async Task AddedRole_CallerMayNotAssignIt_IsDenied()
    {
        _securityChangeAuthorizer
            .Setup(x => x.GetRoleDenialReasons(_principal, _admin, nameof(UserType.Customer), nameof(UserType.Customer)))
            .Returns(["not allowed"]);

        var result = await CreateAuthorizer().CheckOrganizationRolesAsync(_principal, [], [_admin.Id]);

        Assert.True(result.IsValid);
        Assert.False(result.IsAllowed);
    }

    [Fact]
    public async Task RemovedRole_CallerMayNotRemoveIt_IsDenied()
    {
        _securityChangeAuthorizer
            .Setup(x => x.GetRoleDenialReasons(_principal, _admin, It.IsAny<string>(), It.IsAny<string>()))
            .Returns(["not allowed"]);

        var result = await CreateAuthorizer().CheckOrganizationRolesAsync(_principal, [_admin.Id], []);

        Assert.False(result.IsAllowed);
    }

    [Fact]
    public async Task RemovedRole_ThatNoLongerExists_CanBeRemoved()
    {
        var result = await CreateAuthorizer().CheckOrganizationRolesAsync(_principal, ["deleted-role"], []);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task OrganizationWhitelist_RoleNotOnTheList_IsAValidationError()
    {
        _organizationWhitelist = [_buyer.Name];

        var result = await CreateAuthorizer().CheckOrganizationRolesAsync(_principal, [], [_admin.Id]);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task OrganizationWhitelist_RoleOnTheList_ByNameOrId_IsAllowed()
    {
        _organizationWhitelist = [_buyer.Name, _admin.Id];

        var result = await CreateAuthorizer().CheckOrganizationRolesAsync(_principal, [], [_buyer.Id, _admin.Id]);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task OrganizationWhitelist_Empty_DoesNotLimitRoles()
    {
        var result = await CreateAuthorizer().CheckOrganizationRolesAsync(_principal, [], [_admin.Id]);

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task MembershipWhitelist_IsUsedForMembershipRoles()
    {
        _membershipWhitelist = [_buyer.Name];

        var authorizer = CreateAuthorizer();

        Assert.True((await authorizer.CheckMembershipRolesAsync(_principal, [], [_buyer.Id])).Succeeded);
        Assert.False((await authorizer.CheckMembershipRolesAsync(_principal, [], [_admin.Id])).IsValid);
    }

    [Fact]
    public async Task MembershipWhitelist_NotSaved_DefaultValuesDoNotLimitRoles()
    {
        // The descriptor's default values apply to invitations; saving roles through the API is limited only by a saved list
        _membershipWhitelist = null;

        var result = await CreateAuthorizer().CheckMembershipRolesAsync(_principal, [], [_admin.Id]);

        Assert.True(result.Succeeded);
        Assert.NotEmpty(ModuleConstants.Settings.General.MembershipRolesWhitelist.AllowedValues);
    }

    [Fact]
    public async Task GetAllowedOrganizationRoleIdsAsync_ReturnsTheWhitelist()
    {
        _organizationWhitelist = [_buyer.Name];

        var allowed = await CreateAuthorizer().GetAllowedOrganizationRoleIdsAsync();

        Assert.Equal([_buyer.Name], allowed);
    }

    private void SetupWhitelist(SettingDescriptor descriptor, System.Func<string[]> values)
    {
        _settingsManager
            .Setup(x => x.GetObjectSettingAsync(descriptor.Name, null, null))
            .ReturnsAsync(() => values() == null
                ? new ObjectSettingEntry(descriptor)
                : new ObjectSettingEntry(descriptor) { Id = descriptor.Name, AllowedValues = values().Cast<object>().ToArray() });
    }

    private OrganizationRoleAssignmentAuthorizer CreateAuthorizer()
    {
        return new OrganizationRoleAssignmentAuthorizer(() => _roleManager.Object, _settingsManager.Object, _securityChangeAuthorizer.Object);
    }
}
