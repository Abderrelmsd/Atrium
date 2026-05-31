using System.Security.Claims;
using Passport;

namespace Atrium;

/// <summary>Atrium's own permissions. Add them to the product's permission catalog: <c>PermissionCatalog.FromTypes(typeof(MyPermissions), typeof(AtriumPermissions))</c>.</summary>
public static class AtriumPermissions
{
    [Permission("Open the back-office")] public const string Access = "atrium.access";
    [Permission("View users, roles and tenants")] public const string UsersRead = "atrium.users.read";
    [Permission("Deactivate/activate users and reset MFA")] public const string UsersManage = "atrium.users.manage";
    [Permission("View the audit log")] public const string AuditRead = "atrium.audit.read";
    [Permission("Verify audit chain integrity")] public const string AuditVerify = "atrium.audit.verify";
}

/// <summary>The signed-in back-office user, as seen by modules (built from the Passport session).</summary>
public sealed record AdminUser(string Id, string TenantId, string? DisplayName, IReadOnlySet<string> Permissions)
{
    public bool Has(string? permission) => permission is null || Permissions.Contains(permission);

    public static AdminUser FromClaims(ClaimsPrincipal principal, PassportOptions options)
        => new(principal.FindFirst("sub")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "",
            principal.FindFirst(options.TenantClaim)?.Value ?? "", principal.Identity?.Name,
            principal.FindAll(options.PermissionClaim).Select(c => c.Value).ToHashSet(StringComparer.Ordinal));
}

/// <summary>A back-office page contributed by a module: a Blazor component mounted under <c>/admin/{Route}</c>.</summary>
/// <param name="Route">Path below /admin, e.g. "users" or "signal/deliveries".</param>
public sealed record AdminPage(string Route, string Title, Type Component, string? RequiredPermission = null, bool ShowInNav = true);

public sealed record AdminActionParameter(string Name, string Label, bool Required = true, bool Sensitive = false);

public sealed record AdminActionContext(AdminUser User, IReadOnlyDictionary<string, string> Parameters, IServiceProvider Services);

/// <summary>What an action reports back; <c>EntityType/EntityId</c> tell the audit trail what was affected.</summary>
public sealed record AdminActionResult(bool Success, string Message, string? EntityType = null, string? EntityId = null);

/// <summary>A state-changing admin operation. Executed only through <see cref="IAdminActionExecutor"/>, which authorizes and audits it.</summary>
public interface IAdminAction
{
    string Id { get; }
    string Title { get; }
    string? Description => null;
    /// <summary>Permission needed to run it (also required: <see cref="AtriumPermissions.Access"/>).</summary>
    string? RequiredPermission { get; }
    /// <summary>Destructive actions ask for confirmation in the UI.</summary>
    bool Destructive => false;
    IReadOnlyList<AdminActionParameter> Parameters => [];
    Task<AdminActionResult> ExecuteAsync(AdminActionContext context, CancellationToken cancellationToken);
}

/// <summary>A package's (or product's) slice of the back-office. Atrium knows no domain: each module brings its own pages and actions.</summary>
public interface IAdminModule
{
    string Id { get; }
    string Title { get; }
    int Order => 100;
    IReadOnlyList<AdminPage> Pages { get; }
    IReadOnlyList<IAdminAction> Actions => [];
}

public enum AdminActionStatus { Succeeded, Failed, Denied, Invalid }

public sealed record AdminActionOutcome(AdminActionStatus Status, string Message)
{
    public bool Success => Status == AdminActionStatus.Succeeded;
}

public interface IAdminRegistry
{
    /// <summary>Modules with only the pages/actions the user may see; modules with nothing visible are omitted. Ordered by <see cref="IAdminModule.Order"/>.</summary>
    IReadOnlyList<VisibleModule> GetVisibleModules(AdminUser user);

    AdminPage? FindPage(string route);
    (IAdminModule Module, IAdminAction Action)? FindAction(string actionId);
}

public sealed record VisibleModule(IAdminModule Module, IReadOnlyList<AdminPage> Pages, IReadOnlyList<IAdminAction> Actions);

public interface IAdminActionExecutor
{
    /// <summary>
    /// Authorizes, validates, audits and runs an action. The intent is recorded in Chronicle <b>before</b> execution (if that fails, nothing runs),
    /// then the outcome is recorded. Sensitive parameters never reach the audit trail.
    /// </summary>
    Task<AdminActionOutcome> ExecuteAsync(string actionId, IReadOnlyDictionary<string, string>? parameters, AdminUser user, CancellationToken cancellationToken = default);
}

/// <summary>Resolves the current back-office user (Blazor: from the authentication state).</summary>
public interface IAdminUserAccessor
{
    Task<AdminUser?> GetAsync();
}

public class AtriumException(string message) : Exception(message);
