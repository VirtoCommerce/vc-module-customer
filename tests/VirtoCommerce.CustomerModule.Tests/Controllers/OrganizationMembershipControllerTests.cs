using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.CustomerModule.Web.Controllers.Api;
using Xunit;

namespace VirtoCommerce.CustomerModule.Tests.Controllers;

public class OrganizationMembershipControllerTests
{
    private readonly Mock<IOrganizationMembershipService> _membershipServiceMock = new();

    [Fact]
    public async Task Update_KeepsStoredUserAndOrganization()
    {
        // Arrange
        _membershipServiceMock
            .Setup(x => x.GetAsync(It.Is<IList<string>>(ids => ids.Contains("m1")), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync([new OrganizationMembership { Id = "m1", UserId = "user-1", OrganizationId = "org-1", Status = "Approved" }]);

        var controller = new OrganizationMembershipController(_membershipServiceMock.Object, Mock.Of<IOrganizationMembershipSearchService>());
        var body = new OrganizationMembership { UserId = "user-2", OrganizationId = "org-2", Status = "Approved" };

        // Act
        await controller.Update("m1", body);

        // Assert
        _membershipServiceMock.Verify(x => x.SaveChangesAsync(It.Is<IList<OrganizationMembership>>(list =>
            list.Count == 1 && list[0].Id == "m1" && list[0].UserId == "user-1" && list[0].OrganizationId == "org-1")), Times.Once);
    }

    [Fact]
    public async Task Update_ChangedRoles_CallerMayNotAssignThem_ReturnsForbid_AndDoesNotSave()
    {
        // Arrange
        _membershipServiceMock
            .Setup(x => x.GetAsync(It.Is<IList<string>>(ids => ids.Contains("m1")), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync([new OrganizationMembership { Id = "m1", UserId = "user-1", OrganizationId = "org-1", Status = "Approved", Roles = [] }]);
        var roleAuthorizer = new Mock<IOrganizationRoleAssignmentAuthorizer>();
        roleAuthorizer
            .Setup(x => x.CheckMembershipRolesAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(RoleAssignmentCheckResult.Denied("not allowed"));

        var controller = CreateController(roleAuthorizer.Object);
        var body = new OrganizationMembership { Status = "Approved", Roles = [new OrganizationMembershipRole { RoleId = "role-admin" }] };

        // Act
        var result = await controller.Update("m1", body);

        // Assert
        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, objectResult.StatusCode);
        _membershipServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<IList<OrganizationMembership>>()), Times.Never);
    }

    [Fact]
    public async Task Create_WithRolesNotAllowed_ReturnsBadRequest_AndDoesNotSave()
    {
        // Arrange
        var roleAuthorizer = new Mock<IOrganizationRoleAssignmentAuthorizer>();
        roleAuthorizer
            .Setup(x => x.CheckMembershipRolesAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(RoleAssignmentCheckResult.Invalid("Role 'role-admin' is not allowed"));

        var controller = CreateController(roleAuthorizer.Object);
        var body = new OrganizationMembership { UserId = "user-1", OrganizationId = "org-1", Roles = [new OrganizationMembershipRole { RoleId = "role-admin" }] };

        // Act
        var result = await controller.Create(body);

        // Assert
        Assert.IsType<BadRequestObjectResult>(result.Result);
        _membershipServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<IList<OrganizationMembership>>()), Times.Never);
    }

    [Fact]
    public async Task Update_UnchangedRoles_DoesNotCheckRoles_AndSaves()
    {
        // Arrange
        _membershipServiceMock
            .Setup(x => x.GetAsync(It.Is<IList<string>>(ids => ids.Contains("m1")), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync([new OrganizationMembership { Id = "m1", UserId = "user-1", OrganizationId = "org-1", Status = "Approved", Roles = [new OrganizationMembershipRole { RoleId = "role-buyer" }] }]);
        var roleAuthorizer = new Mock<IOrganizationRoleAssignmentAuthorizer>(MockBehavior.Strict);

        var controller = CreateController(roleAuthorizer.Object);
        var body = new OrganizationMembership { Status = "Approved", Roles = [new OrganizationMembershipRole { RoleId = "ROLE-BUYER" }] };

        // Act
        await controller.Update("m1", body);

        // Assert
        _membershipServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<IList<OrganizationMembership>>()), Times.Once);
    }

    [Fact]
    public async Task Update_BodyWithoutRoles_RemovesTheStoredRoles_AndIsChecked()
    {
        // A body without "roles" deserializes to an empty list and clears the stored roles: that is a removal
        _membershipServiceMock
            .Setup(x => x.GetAsync(It.Is<IList<string>>(ids => ids.Contains("m1")), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync([new OrganizationMembership { Id = "m1", UserId = "user-1", OrganizationId = "org-1", Status = "Approved", Roles = [new OrganizationMembershipRole { RoleId = "role-buyer" }] }]);
        var roleAuthorizer = new Mock<IOrganizationRoleAssignmentAuthorizer>();
        roleAuthorizer
            .Setup(x => x.CheckMembershipRolesAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<IEnumerable<string>>(), It.Is<IEnumerable<string>>(roles => !roles.Any())))
            .ReturnsAsync(RoleAssignmentCheckResult.Denied("not allowed"));

        var result = await CreateController(roleAuthorizer.Object).Update("m1", new OrganizationMembership { Status = "Approved" });

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, objectResult.StatusCode);
    }

    private OrganizationMembershipController CreateController(IOrganizationRoleAssignmentAuthorizer roleAuthorizer)
    {
        return new OrganizationMembershipController(_membershipServiceMock.Object, Mock.Of<IOrganizationMembershipSearchService>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    RequestServices = new ServiceCollection().AddSingleton(roleAuthorizer).BuildServiceProvider(),
                },
            },
        };
    }
}
