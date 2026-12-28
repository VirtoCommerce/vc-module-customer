using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Moq;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.CustomerModule.Data.Model;
using VirtoCommerce.CustomerModule.Data.Repositories;
using VirtoCommerce.CustomerModule.Data.Services;
using VirtoCommerce.CustomerModule.Data.Validation;
using VirtoCommerce.Platform.Caching;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Domain;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Security.Search;
using Xunit;

namespace VirtoCommerce.CustomerModule.Tests
{
    public class MemberServiceUnitTests
    {
        private readonly Mock<IMemberRepository> _repositoryMock;
        private readonly Func<IMemberRepository> _repositoryFactory;
        private readonly Mock<IUnitOfWork> _mockUnitOfWork;
        private readonly Mock<IEventPublisher> _eventPublisherMock;
        private readonly Mock<IUserSearchService> _userSearchServiceMock;
        private readonly Mock<ICacheEntry> _cacheEntryMock;
        private readonly PrimaryKeyResolvingMap _primaryKeyResolvingMap;

        public MemberServiceUnitTests()
        {
            _repositoryMock = new Mock<IMemberRepository>();
            _repositoryFactory = () => _repositoryMock.Object;
            _eventPublisherMock = new Mock<IEventPublisher>();
            _userSearchServiceMock = new Mock<IUserSearchService>();
            _mockUnitOfWork = new Mock<IUnitOfWork>();
            _repositoryMock.Setup(ss => ss.UnitOfWork).Returns(_mockUnitOfWork.Object);
            _cacheEntryMock = new Mock<ICacheEntry>();
            _cacheEntryMock.SetupGet(c => c.ExpirationTokens).Returns(new List<IChangeToken>());
            _primaryKeyResolvingMap = new PrimaryKeyResolvingMap();

            _userSearchServiceMock
                .Setup(x => x.SearchUsersAsync(It.IsAny<UserSearchCriteria>()))
                .ReturnsAsync(new UserSearchResult());

            AbstractTypeFactory<Member>.RegisterType<Organization>().MapToType<OrganizationEntity>();
            AbstractTypeFactory<Member>.RegisterType<Contact>().MapToType<ContactEntity>();

            AbstractTypeFactory<MemberEntity>.RegisterType<ContactEntity>();
            AbstractTypeFactory<MemberEntity>.RegisterType<OrganizationEntity>();
        }

        [Fact]
        public async Task DeleteAsync_TryDeleteOrganization_DeleteWithRelations()
        {
            //Arrange
            var service = GetMemberService();
            var organizationEntity = new OrganizationEntity { Id = Guid.NewGuid().ToString(), MemberType = nameof(Organization) };
            var organizationEntity2 = new OrganizationEntity { Id = Guid.NewGuid().ToString(), MemberType = nameof(Organization) };
            var contactEntity = new ContactEntity()
            {
                Id = Guid.NewGuid().ToString(),
                MemberType = nameof(Contact),
                MemberRelations = new ObservableCollection<MemberRelationEntity>
                {
                    new MemberRelationEntity { Ancestor = organizationEntity, AncestorId = organizationEntity.Id, RelationType = RelationType.Membership.ToString() },
                    new MemberRelationEntity { Ancestor = organizationEntity2, AncestorId = organizationEntity2.Id, RelationType = RelationType.Membership.ToString() }
                }
            };

            _repositoryMock.Setup(n => n.GetMembersByIdsAsync(new[] { contactEntity.Id }, null, It.IsAny<string[]>()))
                .ReturnsAsync(new[] { contactEntity });

            _repositoryMock.Setup(n => n.GetMembersByIdsAsync(new[] { organizationEntity.Id }, null, It.IsAny<string[]>()))
                .ReturnsAsync(new[] { organizationEntity });

            _repositoryMock.Setup(x => x.RemoveMembersByIdsAsync(new[] { organizationEntity.Id }, null))
                .Callback(() =>
                {
                    contactEntity.MemberRelations = new ObservableCollection<MemberRelationEntity>
                    {
                        new MemberRelationEntity { Ancestor = organizationEntity2, AncestorId = organizationEntity2.Id, RelationType = RelationType.Membership.ToString() }
                    };
                    _repositoryMock.Setup(n => n.GetMembersByIdsAsync(new[] { contactEntity.Id }, null, It.IsAny<string[]>()))
                        .ReturnsAsync(new[] { contactEntity });
                });

            //Act
            var contact = (Contact)await service.GetByIdAsync(contactEntity.Id);
            await service.DeleteAsync(new[] { organizationEntity.Id });
            var afterDeleteContact = (Contact)await service.GetByIdAsync(contactEntity.Id);

            //Assert
            Assert.Contains(organizationEntity.Id, contact.Organizations);
            Assert.DoesNotContain(organizationEntity.Id, afterDeleteContact.Organizations);
            _repositoryMock.Verify(x => x.CommitRemovalAsync(), Times.Once);
        }

        [Fact]
        public async Task GetByIdsAsync_GetThenSaveContact_ReturnCachedContact()
        {
            //Arrange
            var id = Guid.NewGuid().ToString();
            var newContact = new Contact
            {
                Id = id,
                Name = "some contact",
            };
            var newContactEntity = AbstractTypeFactory<ContactEntity>.TryCreateInstance().FromModel(newContact, new PrimaryKeyResolvingMap());
            var service = GetMemberService();
            _repositoryMock.Setup(x => x.Add(newContactEntity))
                .Callback(() =>
                {
                    _repositoryMock.Setup(o => o.GetMembersByIdsAsync(new[] { id }, null, It.IsAny<string[]>()))
                        .ReturnsAsync(new[] { newContactEntity });
                });

            //Act
            var nullContact = await service.GetByIdAsync(id, null);
            await service.SaveChangesAsync(new[] { newContact });
            var contact = await service.GetByIdAsync(id, null);

            //Assert
            Assert.NotEqual(nullContact, contact);
        }

        [Fact]
        public async Task SaveChanges_SaveExistingContact_ModifiedDateIsSet()
        {
            //Arrange
            var id = Guid.NewGuid().ToString();
            var contact = new Contact
            {
                Id = id,
            };

            var originalEntity = new ContactEntity
            {
                Id = id,
            };

            _repositoryMock.Setup(x => x.GetMembersByIdsAsync(new[] { contact.Id }, It.IsAny<string>(), It.IsAny<string[]>())).ReturnsAsync(new[] { originalEntity });
            var service = GetMemberService();

            //Act
            await service.SaveChangesAsync(new[] { contact });

            //Assert
            Assert.NotNull(originalEntity.ModifiedDate);
        }

        [Fact]
        public async Task GetByIdAsync_WithSecurityAccounts_ReturnsAccountsWithoutPasswordHashAndSecurityStamp()
        {
            //Arrange
            var contactEntity = new ContactEntity
            {
                Id = Guid.NewGuid().ToString(),
                MemberType = nameof(Contact),
            };

            var user = new ApplicationUser
            {
                Id = Guid.NewGuid().ToString(),
                UserName = "contact-user",
                MemberId = contactEntity.Id,
                PasswordHash = "password-hash",
                SecurityStamp = "security-stamp",
            };

            _repositoryMock
                .Setup(x => x.GetMembersByIdsAsync(new[] { contactEntity.Id }, It.IsAny<string>(), It.IsAny<string[]>()))
                .ReturnsAsync([contactEntity]);

            _userSearchServiceMock
                .Setup(x => x.SearchUsersAsync(It.IsAny<UserSearchCriteria>()))
                .ReturnsAsync(new UserSearchResult { TotalCount = 1, Results = [user] });

            var service = GetMemberService();

            //Act
            var contact = (Contact)await service.GetByIdAsync(contactEntity.Id, nameof(MemberResponseGroup.Full));

            //Assert
            var account = Assert.Single(contact.SecurityAccounts);
            Assert.Equal(user.Id, account.Id);
            Assert.Equal(user.UserName, account.UserName);
            Assert.Null(account.PasswordHash);
            Assert.Null(account.SecurityStamp);
            Assert.Equal("password-hash", user.PasswordHash);
            Assert.Equal("security-stamp", user.SecurityStamp);
        }


        private MemberService GetMemberService()
        {
            var memoryCache = new MemoryCache(Options.Create(new MemoryCacheOptions()));
            var platformMemoryCache = new PlatformMemoryCache(memoryCache, Options.Create(new CachingOptions()), new Mock<ILogger<PlatformMemoryCache>>().Object);

            return new MemberService(_repositoryFactory, _userSearchServiceMock.Object, _eventPublisherMock.Object, platformMemoryCache, new MemberValidator(), null);
        }
    }
}
