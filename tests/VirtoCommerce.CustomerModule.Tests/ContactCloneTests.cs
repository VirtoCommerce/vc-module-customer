using System.Linq;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.Platform.Core.Security;
using Xunit;

namespace VirtoCommerce.CustomerModule.Tests;

/// <summary>
/// A clone of a contact can be changed (for example by a JSON Patch) without changing the original, which may be the cached instance.
/// </summary>
public class ContactCloneTests
{
    [Fact]
    public void Clone_CopiesTheSecurityAccounts_NotOnlyTheList()
    {
        // Arrange
        var account = new ApplicationUser { Id = "user-1", Email = "user@example.com" };
        var contact = new Contact { Id = "contact-1", SecurityAccounts = [account] };

        // Act
        var clone = (Contact)contact.Clone();
        var clonedAccount = clone.SecurityAccounts.Single();
        clonedAccount.Id = "user-2";
        clonedAccount.Email = "other@example.com";

        // Assert
        Assert.NotSame(account, clonedAccount);
        Assert.Equal("user-1", account.Id);
        Assert.Equal("user@example.com", account.Email);
    }

    [Fact]
    public void Clone_WithoutSecurityAccounts_KeepsNull()
    {
        var clone = (Contact)new Contact { Id = "contact-1", SecurityAccounts = null }.Clone();

        Assert.Null(clone.SecurityAccounts);
    }
}
