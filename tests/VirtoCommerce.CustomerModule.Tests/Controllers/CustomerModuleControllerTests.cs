using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.JsonPatch;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Model.Search;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.CustomerModule.Web.Authorization;
using VirtoCommerce.CustomerModule.Web.Controllers.Api;
using Xunit;
using Permissions = VirtoCommerce.CustomerModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CustomerModule.Tests.Controllers;

public class CustomerModuleControllerTests
{
    private const string ContactId = "contact1";
    private const string OtherContactId = "contact2";
    private const string OrgId = "org1";
    private const string OtherOrgId = "org2";

    private readonly Mock<IAuthorizationService> _authorizationServiceMock = new();
    private readonly Mock<IMemberService> _memberServiceMock = new();
    private readonly Mock<IMemberSearchService> _memberSearchServiceMock = new();
    private readonly List<(object Resource, string Permission)> _authorizationRequests = [];
    private readonly Mock<IOrganizationRoleAssignmentAuthorizer> _roleAuthorizerMock = new();
    private RoleAssignmentCheckResult _roleCheck = new();

    // Default policy: every check succeeds unless a test overrides it.
    private Func<object, string, bool> _authorize = (_, _) => true;

    public CustomerModuleControllerTests()
    {
        _authorizationServiceMock
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<IEnumerable<IAuthorizationRequirement>>()))
            .ReturnsAsync((ClaimsPrincipal _, object resource, IEnumerable<IAuthorizationRequirement> requirements) =>
            {
                var permission = requirements.OfType<CustomerAuthorizationRequirement>().Single().Permission;
                _authorizationRequests.Add((resource, permission));

                return _authorize(resource, permission) ? AuthorizationResult.Success() : AuthorizationResult.Failed();
            });

        _memberServiceMock
            .Setup(x => x.GetByIdsAsync(It.IsAny<string[]>(), It.IsAny<string>(), It.IsAny<string[]>()))
            .ReturnsAsync([]);

        _memberSearchServiceMock
            .Setup(x => x.SearchMembersAsync(It.IsAny<MembersSearchCriteria>()))
            .ReturnsAsync(new MemberSearchResult { Results = [] });

        _roleAuthorizerMock
            .Setup(x => x.CheckOrganizationRolesAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(() => _roleCheck);
    }

    [Fact]
    public async Task PatchContact_ReplaceId_ReturnsBadRequest_AndDoesNotSave()
    {
        // Arrange
        SetupStoredMember(new Contact { Id = ContactId, Organizations = [OrgId] }, nameof(Contact));
        var patch = new JsonPatchDocument<Contact>();
        patch.Replace(x => x.Id, OtherContactId);

        // Act
        var result = await GetController().PatchContact(ContactId, patch);

        // Assert
        Assert.IsType<BadRequestObjectResult>(result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task PatchOrganization_ReplaceId_ReturnsBadRequest_AndDoesNotSave()
    {
        // Arrange
        SetupStoredMember(new Organization { Id = OrgId }, nameof(Organization));
        var patch = new JsonPatchDocument<Organization>();
        patch.Replace(x => x.Id, OtherOrgId);

        // Act
        var result = await GetController().PatchOrganization(OrgId, patch);

        // Assert
        Assert.IsType<BadRequestObjectResult>(result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task PatchMember_ReplaceId_ReturnsBadRequest_AndDoesNotSave()
    {
        // Arrange
        SetupStoredMember(new Contact { Id = ContactId, Organizations = [OrgId] }, memberType: null);
        var patch = new JsonPatchDocument<Member>();
        patch.Replace(x => x.Id, OtherContactId);

        // Act
        var result = await GetController().PatchMember(ContactId, patch);

        // Assert
        Assert.IsType<BadRequestObjectResult>(result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task PatchContact_PatchedStateIsAuthorized_ForbidsWhenPatchedStateIsNotAllowed()
    {
        // Arrange
        var stored = new Contact { Id = ContactId, Organizations = [OrgId] };
        SetupStoredMember(stored, nameof(Contact));
        _authorize = (resource, _) => resource is not Contact contact || !contact.Organizations.Contains(OtherOrgId);

        var patch = new JsonPatchDocument<Contact>();
        patch.Add(x => x.Organizations, OtherOrgId);

        // Act
        var result = await GetController().PatchContact(ContactId, patch);

        // Assert
        Assert.IsType<ForbidResult>(result);
        VerifyNotSaved();
        Assert.Equal(2, _authorizationRequests.Count(x => x.Permission == Permissions.Update));
    }

    [Fact]
    public async Task PatchContact_DoesNotChangeTheLoadedInstance()
    {
        // Arrange
        var stored = new Contact { Id = ContactId, FirstName = "Old", Organizations = [OrgId] };
        SetupStoredMember(stored, nameof(Contact));

        var patch = new JsonPatchDocument<Contact>();
        patch.Replace(x => x.FirstName, "New");
        patch.Add(x => x.Organizations, OtherOrgId);

        // Act
        var result = await GetController().PatchContact(ContactId, patch);

        // Assert
        Assert.IsType<NoContentResult>(result);
        Assert.Equal("Old", stored.FirstName);
        Assert.Equal([OrgId], stored.Organizations);
        _memberServiceMock.Verify(x => x.SaveChangesAsync(It.Is<Member[]>(m =>
            m.Length == 1 && ((Contact)m[0]).FirstName == "New" && ((Contact)m[0]).Organizations.Contains(OtherOrgId))), Times.Once);
    }

    [Fact]
    public async Task CreateContact_ExistingId_WithoutUpdatePermission_IsForbidden()
    {
        // Arrange
        _memberServiceMock
            .Setup(x => x.GetByIdsAsync(It.Is<string[]>(ids => ids.Contains(ContactId)), It.IsAny<string>(), It.IsAny<string[]>()))
            .ReturnsAsync([new Contact { Id = ContactId }]);
        _authorize = (_, permission) => permission == Permissions.Create;

        // Act
        var result = await GetController().CreateContact(new Contact { Id = ContactId, Organizations = [OrgId] });

        // Assert
        Assert.IsType<ForbidResult>(result.Result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task CreateEmployee_ExistingId_WithoutUpdatePermission_IsForbidden()
    {
        // Arrange
        _memberServiceMock
            .Setup(x => x.GetByIdsAsync(It.Is<string[]>(ids => ids.Contains(ContactId)), It.IsAny<string>(), It.IsAny<string[]>()))
            .ReturnsAsync([new Employee { Id = ContactId }]);
        _authorize = (_, permission) => permission == Permissions.Create;

        // Act
        var result = await GetController().CreateEmployee(new Employee { Id = ContactId });

        // Assert
        Assert.IsType<ForbidResult>(result.Result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task CreateContact_NewId_WithCreatePermission_Saves()
    {
        // Arrange
        _authorize = (_, permission) => permission == Permissions.Create;

        // Act
        var result = await GetController().CreateContact(new Contact { Id = ContactId, Organizations = [OrgId] });

        // Assert
        Assert.IsType<OkObjectResult>(result.Result);
        _memberServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<Member[]>()), Times.Once);
    }

    [Fact]
    public async Task ListOrganizations_RequiresReadPermission()
    {
        // Arrange
        _authorize = (_, permission) => permission == Permissions.Access;

        // Act
        var result = await GetController().ListOrganizations();

        // Assert
        Assert.IsType<ForbidResult>(result.Result);
        Assert.Contains(_authorizationRequests, x => x.Permission == Permissions.Read);
    }

    [Fact]
    public async Task UpdateOrganization_ChangedRoles_CallerMayNotAssignThem_ReturnsForbid_AndDoesNotSave()
    {
        // Arrange
        SetupStoredOrganizations(new Organization { Id = OrgId, Roles = [] });
        _roleCheck = RoleAssignmentCheckResult.Denied("not allowed");

        // Act
        var result = await GetController().UpdateOrganization(OrganizationWithRoles("role-admin"));

        // Assert
        AssertForbidden(result.Result);
        VerifyNotSaved();
        _roleAuthorizerMock.Verify(x => x.CheckOrganizationRolesAsync(It.IsAny<ClaimsPrincipal>(),
            It.Is<IEnumerable<string>>(stored => !stored.Any()), It.Is<IEnumerable<string>>(added => added.Single() == "role-admin")), Times.Once);
    }

    [Fact]
    public async Task UpdateOrganization_ChangedRoles_NotAllowedForOrganizations_ReturnsBadRequest_AndDoesNotSave()
    {
        // Arrange
        SetupStoredOrganizations(new Organization { Id = OrgId, Roles = [] });
        _roleCheck = RoleAssignmentCheckResult.Invalid("Role 'role-admin' is not allowed");

        // Act
        var result = await GetController().UpdateOrganization(OrganizationWithRoles("role-admin"));

        // Assert
        Assert.IsType<BadRequestObjectResult>(result.Result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task UpdateOrganization_WithoutRoles_DoesNotCheckRoles_AndSaves()
    {
        // Act
        var result = await GetController().UpdateOrganization(new Organization { Id = OrgId, Roles = null });

        // Assert
        Assert.IsType<NoContentResult>(result.Result);
        _roleAuthorizerMock.Verify(x => x.CheckOrganizationRolesAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>()), Times.Never);
        _memberServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<Member[]>()), Times.Once);
    }

    [Fact]
    public async Task UpdateMember_OrganizationWithChangedRoles_IsChecked()
    {
        // Arrange
        SetupStoredOrganizations(new Organization { Id = OrgId, Roles = [] });
        _roleCheck = RoleAssignmentCheckResult.Denied("not allowed");

        // Act
        var result = await GetController().UpdateMember(OrganizationWithRoles("role-admin"));

        // Assert
        AssertForbidden(result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task BulkCreateOrganizations_NewOrganizationWithRoles_IsChecked()
    {
        // Arrange
        _roleCheck = RoleAssignmentCheckResult.Denied("not allowed");

        // Act
        var result = await GetController().BulkCreateOrganizations([OrganizationWithRoles("role-admin")]);

        // Assert
        AssertForbidden(result.Result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task PatchOrganization_AddedRole_IsChecked()
    {
        // Arrange
        SetupStoredMember(new Organization { Id = OrgId, Roles = [] }, nameof(Organization));
        _roleCheck = RoleAssignmentCheckResult.Denied("not allowed");
        var patch = new JsonPatchDocument<Organization>();
        patch.Add(x => x.Roles, new OrganizationRole { RoleId = "role-admin" });

        // Act
        var result = await GetController().PatchOrganization(OrgId, patch);

        // Assert
        AssertForbidden(result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task UpdateOrganization_SameRoles_Saves()
    {
        // Arrange
        SetupStoredOrganizations(new Organization { Id = OrgId, Roles = [new OrganizationRole { RoleId = "role-buyer" }] });

        // Act
        var result = await GetController().UpdateOrganization(OrganizationWithRoles("role-buyer"));

        // Assert
        Assert.IsType<NoContentResult>(result.Result);
        _memberServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<Member[]>()), Times.Once);
    }

    [Fact]
    public async Task UpdateOrganization_Denied_Returns403_WithTheReasons()
    {
        // Arrange
        SetupStoredOrganizations(new Organization { Id = OrgId, Roles = [] });
        _roleCheck = RoleAssignmentCheckResult.Denied("Assigning role 'Admin' requires platform:security:update:role.");

        // Act
        var result = await GetController().UpdateOrganization(OrganizationWithRoles("role-admin"));

        // Assert
        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, objectResult.StatusCode);
        var body = Assert.IsType<VirtoCommerce.Platform.Core.Security.SecurityResult>(objectResult.Value);
        Assert.Contains("Assigning role 'Admin' requires platform:security:update:role.", body.Errors);
    }

    [Fact]
    public async Task CreateOrganization_WithRoles_IsChecked()
    {
        _roleCheck = RoleAssignmentCheckResult.Denied("not allowed");

        var result = await GetController().CreateOrganization(OrganizationWithRoles("role-admin"));

        AssertForbidden(result.Result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task BulkUpdateOrganizations_ChangedRoles_AreChecked()
    {
        SetupStoredOrganizations(new Organization { Id = OrgId, Roles = [] });
        _roleCheck = RoleAssignmentCheckResult.Denied("not allowed");

        var result = await GetController().BulkUpdateOrganizations([OrganizationWithRoles("role-admin")]);

        AssertForbidden(result.Result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task CreateMember_OrganizationWithRoles_IsChecked()
    {
        _roleCheck = RoleAssignmentCheckResult.Invalid("Role 'role-admin' is not found.");

        var result = await GetController().CreateMember(OrganizationWithRoles("role-admin"));

        Assert.IsType<BadRequestObjectResult>(result.Result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task BulkCreateMembers_OrganizationWithRoles_IsChecked()
    {
        _roleCheck = RoleAssignmentCheckResult.Denied("not allowed");

        var result = await GetController().BulkCreateMembers([new Contact { Id = ContactId, Organizations = [OrgId] }, OrganizationWithRoles("role-admin")]);

        AssertForbidden(result.Result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task BulkUpdateMembers_OrganizationWithChangedRoles_IsChecked()
    {
        SetupStoredOrganizations(new Organization { Id = OrgId, Roles = [] });
        _roleCheck = RoleAssignmentCheckResult.Denied("not allowed");

        var result = await GetController().BulkUpdateMembers([OrganizationWithRoles("role-admin")]);

        AssertForbidden(result);
        VerifyNotSaved();
    }

    [Fact]
    public async Task PatchMember_OrganizationWithAddedRole_IsChecked()
    {
        SetupStoredMember(new Organization { Id = OrgId, Roles = [] }, memberType: null);
        _roleCheck = RoleAssignmentCheckResult.Denied("not allowed");
        var patch = new JsonPatchDocument<Member>();
        patch.Operations.Add(new Microsoft.AspNetCore.JsonPatch.Operations.Operation<Member>("add", "/roles/-", from: null, value: new OrganizationRole { RoleId = "role-admin" }));

        var result = await GetController().PatchMember(OrgId, patch);

        AssertForbidden(result);
        VerifyNotSaved();
    }

    private static void AssertForbidden(IActionResult result)
    {
        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, objectResult.StatusCode);
    }

    private static Organization OrganizationWithRoles(params string[] roleIds)
    {
        return new Organization { Id = OrgId, Roles = roleIds.Select(x => new OrganizationRole { RoleId = x }).ToList() };
    }

    private void SetupStoredOrganizations(params Organization[] organizations)
    {
        _memberServiceMock
            .Setup(x => x.GetByIdsAsync(It.IsAny<string[]>(), It.IsAny<string>(), It.IsAny<string[]>()))
            .ReturnsAsync((string[] ids, string _, string[] _) => organizations.Where(o => ids.Contains(o.Id)).Cast<Member>().ToArray());
    }

    private void SetupStoredMember(Member member, string memberType)
    {
        _memberServiceMock
            .Setup(x => x.GetByIdAsync(member.Id, It.IsAny<string>(), memberType))
            .ReturnsAsync(member);
    }

    private void VerifyNotSaved()
    {
        _memberServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<Member[]>()), Times.Never);
    }

    private CustomerModuleController GetController()
    {
        return new CustomerModuleController(
            _authorizationServiceMock.Object,
            _memberServiceMock.Object,
            _memberSearchServiceMock.Object,
            Mock.Of<IInviteCustomerService>(),
            signInManager: null,
            Mock.Of<IOrganizationMembershipSearchService>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    RequestServices = new ServiceCollection().AddSingleton(_roleAuthorizerMock.Object).BuildServiceProvider(),
                },
            },
        };
    }
}
