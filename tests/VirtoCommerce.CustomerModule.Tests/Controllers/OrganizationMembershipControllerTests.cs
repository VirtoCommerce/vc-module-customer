using System.Collections.Generic;
using System.Threading.Tasks;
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
}
