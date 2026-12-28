using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CustomerModule.Core.Model;

public sealed class OrganizationScope : PermissionScope
{
    public OrganizationScope()
    {
        Scope = "{{organizationId}}";
    }
}
