using Chronicle;
using Passport;

namespace Atrium.Modules;

/// <summary>Users and roles of the current tenant, from Passport.</summary>
public sealed class PassportAdminModule : IAdminModule
{
    public string Id => "passport";
    public string Title => "Users & access";
    public int Order => 10;

    public IReadOnlyList<AdminPage> Pages { get; } =
    [
        new("users", "Users", typeof(Components.UsersPage), AtriumPermissions.UsersRead),
        new("roles", "Roles", typeof(Components.RolesPage), AtriumPermissions.UsersRead),
    ];

    public IReadOnlyList<IAdminAction> Actions { get; } =
    [
        new SetActiveAction("passport.user.deactivate", "Deactivate user", false, destructive: true),
        new SetActiveAction("passport.user.activate", "Activate user", true, destructive: false),
        new ResetMfaAction(),
    ];

    private sealed class SetActiveAction(string id, string title, bool active, bool destructive) : IAdminAction
    {
        public string Id => id;
        public string Title => title;
        public string? RequiredPermission => AtriumPermissions.UsersManage;
        public bool Destructive => destructive;
        public IReadOnlyList<AdminActionParameter> Parameters { get; } = [new("principalId", "User")];

        public async Task<AdminActionResult> ExecuteAsync(AdminActionContext c, CancellationToken ct)
        {
            if (!Guid.TryParse(c.Parameters["principalId"], out var pid)) return new(false, "Invalid user id.");
            if (!active && pid.ToString() == c.User.Id) return new(false, "You cannot deactivate yourself.");
            await c.Services.GetRequiredServiceOrThrow<IPrincipalService>().SetActiveAsync(pid, active, ct);
            return new(true, active ? "User activated." : "User deactivated.", "principal", pid.ToString());
        }
    }

    private sealed class ResetMfaAction : IAdminAction
    {
        public string Id => "passport.user.reset-mfa";
        public string Title => "Reset MFA";
        public string? Description => "Removes the user's authenticator and recovery codes; they must enrol again.";
        public string? RequiredPermission => AtriumPermissions.UsersManage;
        public bool Destructive => true;
        public IReadOnlyList<AdminActionParameter> Parameters { get; } = [new("principalId", "User")];

        public async Task<AdminActionResult> ExecuteAsync(AdminActionContext c, CancellationToken ct)
        {
            if (!Guid.TryParse(c.Parameters["principalId"], out var pid)) return new(false, "Invalid user id.");
            await c.Services.GetRequiredServiceOrThrow<IMfaService>().RemoveFactorsAsync(pid, ct);
            return new(true, "MFA reset.", "principal", pid.ToString());
        }
    }
}

/// <summary>The audit log viewer and chain verification, from Chronicle.</summary>
public sealed class AuditAdminModule : IAdminModule
{
    public string Id => "audit";
    public string Title => "Audit";
    public int Order => 20;
    public IReadOnlyList<AdminPage> Pages { get; } = [new("audit", "Audit log", typeof(Components.AuditLogPage), AtriumPermissions.AuditRead)];
    public IReadOnlyList<IAdminAction> Actions { get; } = [new VerifyAction()];

    private sealed class VerifyAction : IAdminAction
    {
        public string Id => "audit.verify-chain";
        public string Title => "Verify audit chain";
        public string? Description => "Re-computes every hash link and seal for this tenant's audit history.";
        public string? RequiredPermission => AtriumPermissions.AuditVerify;

        public async Task<AdminActionResult> ExecuteAsync(AdminActionContext c, CancellationToken ct)
        {
            var v = await c.Services.GetRequiredServiceOrThrow<IChronicle>().VerifyAsync(null, ct);
            return v.IsValid
                ? new(true, $"Audit chain is intact ({v.EntriesChecked} entries verified).", "audit-chain", c.User.TenantId)
                : new(false, $"Audit chain is BROKEN at entry {v.FirstBrokenSequence}: {v.Reason}", "audit-chain", c.User.TenantId);
        }
    }
}

internal static class ServiceProviderExtensions
{
    public static T GetRequiredServiceOrThrow<T>(this IServiceProvider sp) where T : notnull
        => sp.GetService(typeof(T)) is T t ? t : throw new AtriumException($"{typeof(T).Name} is not registered.");
}
