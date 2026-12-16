using System;
using System.Collections.Generic;
using System.Linq;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CustomerModule.Core.Model
{
    public class Contact : Member, IHasSecurityAccounts, IHasPersonName, IHasOrganizations
    {
        public Contact()
        {
            //Retain Contact as discriminator in case of derived types must have the same MemberType
            MemberType = nameof(Contact);
        }

        public string Salutation { get; set; }
        public string FullName { get; set; }
        public string FirstName { get; set; }
        public string MiddleName { get; set; }
        public string LastName { get; set; }

        public DateTime? BirthDate { get; set; }
        public string DefaultLanguage { get; set; }
        public string CurrencyCode { get; set; }
        public string TimeZone { get; set; }
        public IList<string> Organizations { get; set; }
        public IList<string> AssociatedOrganizations { get; set; }
        public string DefaultOrganizationId { get; set; }
        public string CurrentOrganizationId { get; set; }

        public string TaxPayerId { get; set; }
        public string PreferredDelivery { get; set; }
        public string PreferredCommunication { get; set; }
        public string DefaultShippingAddressId { get; set; }
        public string DefaultBillingAddressId { get; set; }
        public string PhotoUrl { get; set; }
        public bool IsAnonymized { get; set; }
        public string About { get; set; }

        public override string ObjectType => typeof(Contact).FullName;

        #region IHasSecurityAccounts Members

        /// <summary>
        /// All security accounts associated with this contact
        /// </summary>
        public ICollection<ApplicationUser> SecurityAccounts { get; set; } = new List<ApplicationUser>();

        #endregion IHasSecurityAccounts Members

        public override void ReduceDetails(string responseGroup)
        {
            base.ReduceDetails(responseGroup);
            //Reduce details according to response group
            var memberResponseGroup = EnumUtility.SafeParseFlags(responseGroup, MemberResponseGroup.Full);

            if (!memberResponseGroup.HasFlag(MemberResponseGroup.WithSecurityAccounts))
            {
                SecurityAccounts = null;
            }
        }

        public override object Clone()
        {
            var result = (Contact)base.Clone();

            result.Organizations = Organizations?.ToList();
            result.AssociatedOrganizations = AssociatedOrganizations?.ToList();
            // The accounts too: a change to the clone must not reach the original, which may be the cached instance
            result.SecurityAccounts = SecurityAccounts?.Select(x => (ApplicationUser)x?.Clone()).ToList();

            return result;
        }
    }
}
