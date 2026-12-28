using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Moq;
using Newtonsoft.Json;
using OpenIddict.Abstractions;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.CustomerModule.Data.OpenIddict;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Security.OpenIddict;
using VirtoCommerce.StoreModule.Core.Security;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants.GrantTypes;
using static VirtoCommerce.CustomerModule.Core.ModuleConstants.MembershipStatuses;
using static VirtoCommerce.CustomerModule.Core.ModuleConstants.Security.Claims;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.Claims;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.GrantTypes;
using static VirtoCommerce.Platform.Core.PlatformConstants.Security.Permissions;
using static VirtoCommerce.Platform.Core.Security.SignInLog.SignInFailureReason;

namespace VirtoCommerce.CustomerModule.Tests;

public class OrganizationLoginOnBehalfRequestValidatorTests
{
    private const string _organizationA = "organization-a";
    private const string _organizationB = "organization-b";
    private const string _organizationC = "organization-c";
    private const string _operatorUserId = "operator-user";
    private const string _operatorMemberId = "operator-member";
    private const string _targetUserId = "target-user";
    private const string _targetMemberId = "target-member";
    private const string _invalidOrganizationId = "invalid_organization_id";
    private const string _userIsLockedInOrganization = "user_is_locked_in_organization";

    private readonly Mock<IMemberService> _memberServiceMock = new();
    private readonly Mock<IOrganizationMembershipSearchService> _membershipSearchServiceMock = new();
    private readonly Mock<IOrganizationAccessService> _organizationAccessServiceMock = new();
    private readonly Mock<UserManager<ApplicationUser>> _userManagerMock = new(Mock.Of<IUserStore<ApplicationUser>>(), null, null, null, null, null, null, null, null);
    private readonly HttpContextAccessor _httpContextAccessor = new() { HttpContext = new DefaultHttpContext() };
    private readonly List<OrganizationMembership> _memberships = [];

    public OrganizationLoginOnBehalfRequestValidatorTests()
    {
        ClaimsPrincipalExtensions.UserIdClaimTypes = [ClaimTypes.NameIdentifier];

        _memberServiceMock
            .Setup(x => x.GetByIdAsync(_targetMemberId, responseGroup: null, memberType: null))
            .ReturnsAsync(new Contact { Id = _targetMemberId, Organizations = [_organizationB, _organizationA], CurrentOrganizationId = _organizationB });

        _membershipSearchServiceMock
            .Setup(x => x.SearchAsync(It.IsAny<OrganizationMembershipSearchCriteria>(), It.IsAny<bool>()))
            .ReturnsAsync((OrganizationMembershipSearchCriteria criteria, bool _) => new OrganizationMembershipSearchResult
            {
                Results = _memberships
                    .Where(x => x.UserId == criteria.UserId && x.OrganizationId == criteria.OrganizationId)
                    .ToList(),
            });

        _organizationAccessServiceMock
            .Setup(x => x.ResolveOrganizationIdAsync(_targetUserId, It.IsAny<Member>()))
            .ReturnsAsync(_organizationB);

        _userManagerMock
            .Setup(x => x.FindByIdAsync(_operatorUserId))
            .ReturnsAsync(new ApplicationUser { Id = _operatorUserId, MemberId = _operatorMemberId });
    }

    [Theory]
    [InlineData(null, _organizationA, null)]
    [InlineData(_organizationA, _organizationA, null)]
    [InlineData(_organizationB, _organizationB, _invalidOrganizationId)]
    public async Task ValidateAsync_Impersonate_OpensOnlyOperatorCurrentOrganization(
        string requestedOrganizationId, string expectedOrganizationId, string expectedErrorCode)
    {
        // Arrange
        SetupPermittedOrganizations(_organizationA, _organizationB);
        _httpContextAccessor.HttpContext.User = CreateOperatorPrincipal(_organizationA);

        var context = CreateContext(Impersonate, requestedOrganizationId);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId, expectedErrorCode);
    }

    [Theory]
    [InlineData(_organizationA, _organizationA, null)]
    [InlineData(_organizationB, null, _invalidOrganizationId)]
    public async Task ValidateAsync_Impersonate_ChecksPermissionInOperatorCurrentOrganization(
        string permittedOrganizationId, string expectedOrganizationId, string expectedErrorCode)
    {
        // Arrange
        SetupPermittedOrganizations(permittedOrganizationId);
        _httpContextAccessor.HttpContext.User = CreateOperatorPrincipal(_organizationA);

        var context = CreateContext(Impersonate, requestedOrganizationId: null);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId, expectedErrorCode);
    }

    [Theory]
    [InlineData(Approved, false, _organizationA, null)]
    [InlineData(Approved, true, null, _userIsLockedInOrganization)]
    [InlineData(Invited, false, null, "user_invitation_pending_in_organization")]
    [InlineData(Rejected, false, null, "user_is_rejected_in_organization")]
    [InlineData(Deleted, false, null, "user_is_removed_from_organization")]
    public async Task ValidateAsync_Impersonate_ReturnsReasonOfTargetRefusal(
        string status, bool isLocked, string expectedOrganizationId, string expectedErrorCode)
    {
        // Arrange
        SetupPermittedOrganizations(_organizationA, _organizationB);
        AddTargetMembership(_organizationA, status, isLocked);
        _httpContextAccessor.HttpContext.User = CreateOperatorPrincipal(_organizationA);

        var context = CreateContext(Impersonate, requestedOrganizationId: null);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId, expectedErrorCode);
    }

    [Fact]
    public async Task ValidateAsync_TargetOutsideOperatorCurrentOrganization_IsRefused()
    {
        // Arrange
        SetupPermittedOrganizations(_organizationA, _organizationC);
        _httpContextAccessor.HttpContext.User = CreateOperatorPrincipal(_organizationC);

        var context = CreateContext(Impersonate, requestedOrganizationId: null);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId: null, _invalidOrganizationId);
    }

    [Theory]
    [InlineData(null, false, _organizationA, null)]
    [InlineData(null, true, null, _userIsLockedInOrganization)]
    [InlineData(_organizationB, false, _organizationB, _invalidOrganizationId)]
    public async Task ValidateAsync_RefreshOfSessionOnBehalf_KeepsItsOrganization(
        string requestedOrganizationId, bool isTargetLocked, string expectedOrganizationId, string expectedErrorCode)
    {
        // Arrange
        SetupPermittedOrganizations(_organizationA, _organizationB);
        AddTargetMembership(_organizationA, Approved, isTargetLocked);

        var context = CreateContext(RefreshToken, requestedOrganizationId);
        context.Principal = CreateSessionOnBehalfPrincipal(_organizationA);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId, expectedErrorCode);
    }

    [Fact]
    public async Task ValidateAsync_ImpersonateFromSessionOnBehalf_ChecksOriginalOperator()
    {
        // Arrange
        SetupPermittedOrganizations(_organizationA);
        _httpContextAccessor.HttpContext.User = CreateSessionOnBehalfPrincipal(_organizationA);

        var context = CreateContext(Impersonate, requestedOrganizationId: null);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId: _organizationA, expectedErrorCode: null);
    }

    [Fact]
    public async Task ValidateAsync_OperatorWithoutOrganizationPermission_KeepsTargetOrganization()
    {
        // Arrange
        SetupPermittedOrganizations();
        _httpContextAccessor.HttpContext.User = CreateOperatorPrincipal(_organizationA);

        var context = CreateContext(Impersonate, requestedOrganizationId: null);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId: null, expectedErrorCode: null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(_organizationB)]
    public async Task ValidateAsync_RefreshByOperatorWithoutOrganizationPermission_KeepsRequestedOrganization(string requestedOrganizationId)
    {
        // Arrange
        SetupPermittedOrganizations();

        var context = CreateContext(RefreshToken, requestedOrganizationId);
        context.Principal = CreateSessionOnBehalfPrincipal(_organizationA);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId: requestedOrganizationId, expectedErrorCode: null);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, _invalidOrganizationId)]
    public async Task ValidateAsync_OperatorWithStoreScope_StoreCustomerIsRefusedOnlyWithOrganizationScope(bool hasOrganizationScope, string expectedErrorCode)
    {
        // Arrange
        string[] permittedOrganizationIds = hasOrganizationScope ? [_organizationA] : [];
        SetupPermittedOrganizations(permittedOrganizationIds);
        SetupTargetWithoutOrganizations();

        var storePermission = new Permission
        {
            Name = SecurityLoginOnBehalf,
            AssignedScopes = [new StoreSelectedScope { Scope = "store" }],
        };

        var operatorPrincipal = CreateOperatorPrincipal(_organizationA);
        operatorPrincipal.AddIdentity(new ClaimsIdentity([storePermission.ToClaim(new JsonSerializerSettings())]));
        _httpContextAccessor.HttpContext.User = operatorPrincipal;

        var context = CreateContext(Impersonate, requestedOrganizationId: null);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId: null, expectedErrorCode);
    }

    [Fact]
    public async Task ValidateAsync_OperatorWithoutCurrentOrganization_IsRefused()
    {
        // Arrange
        SetupPermittedOrganizations(_organizationA);
        _httpContextAccessor.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, _operatorUserId)], "test"));

        var context = CreateContext(Impersonate, requestedOrganizationId: null);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId: null, _invalidOrganizationId);
    }

    [Fact]
    public async Task ValidateAsync_ReturnToOperatorAccount_DoesNotCheckPermission()
    {
        // Arrange
        SetupPermittedOrganizations(_organizationB);
        _httpContextAccessor.HttpContext.User = CreateSessionOnBehalfPrincipal(_organizationA);

        var context = CreateContext(Impersonate, requestedOrganizationId: null);
        context.Request.SetParameter("user_id", string.Empty);
        var validator = CreateValidator();

        // Act
        var errors = await validator.ValidateAsync(context);

        // Assert
        AssertResult(context, errors, expectedOrganizationId: null, expectedErrorCode: null);
    }

    private void SetupPermittedOrganizations(params string[] organizationIds)
    {
        _organizationAccessServiceMock
            .Setup(x => x.GetPermittedOrganizationIdsAsync(_operatorUserId, _operatorMemberId, SecurityLoginOnBehalf))
            .ReturnsAsync(organizationIds);
    }

    private void SetupTargetWithoutOrganizations()
    {
        _memberServiceMock
            .Setup(x => x.GetByIdAsync(_targetMemberId, responseGroup: null, memberType: null))
            .ReturnsAsync(new Contact { Id = _targetMemberId, Organizations = [] });

        _organizationAccessServiceMock
            .Setup(x => x.ResolveOrganizationIdAsync(_targetUserId, It.IsAny<Member>()))
            .ReturnsAsync((string)null);
    }

    private void AddTargetMembership(string organizationId, string status, bool isLocked)
    {
        var membership = new OrganizationMembership
        {
            UserId = _targetUserId,
            OrganizationId = organizationId,
            Status = status,
            IsLocked = isLocked,
        };

        _memberships.Add(membership);
    }

    private static ClaimsPrincipal CreateOperatorPrincipal(string organizationId)
    {
        return new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, _operatorUserId), new(OrganizationId, organizationId)], "test"));
    }

    private static ClaimsPrincipal CreateSessionOnBehalfPrincipal(string organizationId)
    {
        Claim[] claims =
        [
            new(ClaimTypes.NameIdentifier, "another-target-user"),
            new(OperatorUserId, _operatorUserId),
            new(OrganizationId, organizationId),
        ];

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private static TokenRequestContext CreateContext(string grantType, string requestedOrganizationId)
    {
        var request = new OpenIddictRequest { GrantType = grantType };
        request.SetParameter("user_id", _targetUserId);
        request.SetParameter(Parameters.OrganizationId, requestedOrganizationId);

        return new TokenRequestContext
        {
            Request = request,
            User = new ApplicationUser { Id = _targetUserId, MemberId = _targetMemberId },
        };
    }

    private OrganizationIdRequestValidator CreateValidator()
    {
        return new OrganizationIdRequestValidator(
            _memberServiceMock.Object,
            _membershipSearchServiceMock.Object,
            _organizationAccessServiceMock.Object,
            _httpContextAccessor,
            () => _userManagerMock.Object);
    }

    private static void AssertResult(
        TokenRequestContext context, IList<TokenResponse> errors, string expectedOrganizationId, string expectedErrorCode)
    {
        Assert.Equal(expectedOrganizationId, context.Request.GetParameter(Parameters.OrganizationId)?.ToString());

        if (expectedErrorCode is null)
        {
            Assert.Empty(errors);
            Assert.Null(context.FailureReason);
        }
        else
        {
            var error = Assert.Single(errors);
            Assert.Equal(expectedErrorCode, error.Code);
            Assert.Equal(NotAllowed, context.FailureReason);
        }
    }
}
