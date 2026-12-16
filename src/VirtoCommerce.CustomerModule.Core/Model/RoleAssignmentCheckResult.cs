using System.Collections.Generic;

namespace VirtoCommerce.CustomerModule.Core.Model;

/// <summary>
/// The result of checking a change of organization or membership roles.
/// </summary>
public class RoleAssignmentCheckResult
{
    /// <summary>
    /// Roles that cannot be assigned at all: unknown roles and roles not allowed by the whitelist.
    /// </summary>
    public IList<string> Errors { get; set; } = [];

    /// <summary>
    /// Reasons the caller may not make the change.
    /// </summary>
    public IList<string> DenialReasons { get; set; } = [];

    public bool IsValid => Errors.Count == 0;

    public bool IsAllowed => DenialReasons.Count == 0;

    public bool Succeeded => IsValid && IsAllowed;

    public static RoleAssignmentCheckResult Invalid(params string[] errors) => new() { Errors = [.. errors] };

    public static RoleAssignmentCheckResult Denied(params string[] reasons) => new() { DenialReasons = [.. reasons] };
}
