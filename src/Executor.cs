using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Chronicle;

namespace Atrium;

internal sealed class AdminActionExecutor(IAdminRegistry registry, IChronicle chronicle, IServiceProvider services, ILogger<AdminActionExecutor> logger) : IAdminActionExecutor
{
    public async Task<AdminActionOutcome> ExecuteAsync(string actionId, IReadOnlyDictionary<string, string>? parameters, AdminUser user, CancellationToken ct = default)
    {
        var found = registry.FindAction(actionId) ?? throw new AtriumException($"Unknown admin action '{actionId}'.");
        var (module, action) = found;
        parameters ??= new Dictionary<string, string>();

        if (!user.Has(AtriumPermissions.Access) || !user.Has(action.RequiredPermission))
        {
            await Audit("denied", module, action, user, parameters, "Permission denied.", null, ct);
            return new AdminActionOutcome(AdminActionStatus.Denied, "You do not have permission to perform this action.");
        }

        var missing = action.Parameters.Where(p => p.Required && string.IsNullOrWhiteSpace(parameters.GetValueOrDefault(p.Name))).Select(p => p.Label).ToList();
        if (missing.Count > 0)
        {
            await Audit("rejected", module, action, user, parameters, "Missing: " + string.Join(", ", missing), null, ct);
            return new AdminActionOutcome(AdminActionStatus.Invalid, "Missing required value(s): " + string.Join(", ", missing));
        }

        // Fail closed: if the intent can't be recorded, the action does not run.
        await Audit("started", module, action, user, parameters, null, null, ct);

        AdminActionResult result;
        try
        {
            result = await action.ExecuteAsync(new AdminActionContext(user, parameters, services), ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Admin action {Action} failed", actionId);
            await TryAudit("failed", module, action, user, parameters, ex.GetType().Name + ": " + ex.Message, null);
            return new AdminActionOutcome(AdminActionStatus.Failed, "The action failed: " + ex.Message);
        }

        await TryAudit(result.Success ? "succeeded" : "failed", module, action, user, parameters, result.Message, result);
        return new AdminActionOutcome(result.Success ? AdminActionStatus.Succeeded : AdminActionStatus.Failed, result.Message);
    }

    private async Task TryAudit(string phase, IAdminModule m, IAdminAction a, AdminUser u, IReadOnlyDictionary<string, string> p, string? message, AdminActionResult? r)
    {
        try { await Audit(phase, m, a, u, p, message, r, CancellationToken.None); }
        catch (Exception ex) { logger.LogCritical(ex, "Could not record outcome '{Phase}' of admin action {Action} in Chronicle", phase, a.Id); }
    }

    private Task Audit(string phase, IAdminModule m, IAdminAction a, AdminUser u, IReadOnlyDictionary<string, string> p, string? message, AdminActionResult? r, CancellationToken ct)
    {
        var sensitive = a.Parameters.Where(x => x.Sensitive).Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var recorded = new JsonObject();
        foreach (var (k, v) in p.Where(kv => !sensitive.Contains(kv.Key))) recorded[k] = v;

        var data = new JsonObject
        {
            ["actionId"] = a.Id, ["module"] = m.Id, ["title"] = a.Title, ["destructive"] = a.Destructive,
            ["parameters"] = recorded, ["redacted"] = new JsonArray([.. sensitive.Order().Select(s => (JsonNode?)s)]),
        };
        if (message is not null) data["message"] = message;

        return chronicle.RecordAsync(new AuditRecord
        {
            Action = $"atrium.action.{phase}",
            EntityType = r?.EntityType ?? "admin-action",
            EntityId = r?.EntityId ?? a.Id,
            Actor = u.Id,
            Data = data,
        }, ct);
    }
}
