using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Atrium.Components;
using Atrium.Modules;
using Bedrock;
using Chronicle;
using Cipher;
using Passport;
using Passport.Data;

namespace Atrium.Tests;

public static class Perm { public const string OrdersRead = "orders.read"; }

internal sealed class InMemoryPassportDb(InMemoryDatabaseRoot root, string name, ITenantContext ambient) : IPassportDbFactory
{
    private PassportDb Make(ITenantContext t) => new(new DbContextOptionsBuilder<PassportDb>().UseInMemoryDatabase(name, root).AddInterceptors(new TenantSaveChangesInterceptor(t)).Options, t);
    public PassportDb CreateTenant() => Make(ambient);
    public PassportDb CreateSystem() => Make(FixedTenantContext.System);
}

public sealed class FakeAccessor : IAdminUserAccessor
{
    public AdminUser? User { get; set; }
    public Task<AdminUser?> GetAsync() => Task.FromResult(User);
}

public sealed class ThrowingChronicle : IChronicle
{
    public Task<AuditEntry> RecordAsync(AuditRecord record, CancellationToken ct = default) => throw new InvalidOperationException("audit store down");
    public Task<IReadOnlyList<AuditEntry>> QueryAsync(ChronicleQuery? query = null, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<RevealedField>> RevealAsync(AuditEntry entry, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<ChainVerification> VerifyAsync(string? tenantId = null, CancellationToken ct = default) => throw new NotSupportedException();
    public Task ShredSubjectAsync(string subjectId, string? tenantId = null, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<int> ArchiveAsync(DateTimeOffset olderThan, string? tenantId = null, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<int> ArchiveExpiredAsync(string? tenantId = null, CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>Sample product-supplied module (shows that Atrium knows no domain).</summary>
public sealed class SampleModule : IAdminModule
{
    public static int Runs;
    public string Id => "sample";
    public string Title => "Sample";
    public int Order => 5;
    public IReadOnlyList<AdminPage> Pages { get; } = [new("sample/things", "Things", typeof(Components.EntityHistory), "sample.read"), new("hidden", "Hidden", typeof(Components.EntityHistory), "sample.read", ShowInNav: false)];
    public IReadOnlyList<IAdminAction> Actions { get; } = [new Boom(), new Ping(), new Secret()];

    private sealed class Ping : IAdminAction
    {
        public string Id => "sample.ping"; public string Title => "Ping"; public string? RequiredPermission => "sample.write";
        public IReadOnlyList<AdminActionParameter> Parameters { get; } = [new("target", "Target")];
        public Task<AdminActionResult> ExecuteAsync(AdminActionContext c, CancellationToken ct) { Runs++; return Task.FromResult(new AdminActionResult(true, "pong " + c.Parameters["target"], "thing", c.Parameters["target"])); }
    }
    private sealed class Boom : IAdminAction
    {
        public string Id => "sample.boom"; public string Title => "Boom"; public string? RequiredPermission => null;
        public Task<AdminActionResult> ExecuteAsync(AdminActionContext c, CancellationToken ct) => throw new InvalidOperationException("kaboom");
    }
    private sealed class Secret : IAdminAction
    {
        public string Id => "sample.secret"; public string Title => "Rotate password"; public string? RequiredPermission => null; public bool Destructive => true;
        public IReadOnlyList<AdminActionParameter> Parameters { get; } = [new("user", "User"), new("password", "Password", Sensitive: true)];
        public Task<AdminActionResult> ExecuteAsync(AdminActionContext c, CancellationToken ct) => Task.FromResult(new AdminActionResult(true, "done"));
    }
}

public sealed class Env : IAsyncDisposable
{
    public ServiceProvider Sp { get; }
    public FakeAccessor Accessor { get; } = new();
    public ITenantContextAccessor Tenants => Sp.GetRequiredService<ITenantContextAccessor>();
    public IChronicle Chronicle => Sp.GetRequiredService<IChronicle>();
    public IAdminActionExecutor Executor => Sp.GetRequiredService<IAdminActionExecutor>();
    public IAdminRegistry Registry => Sp.GetRequiredService<IAdminRegistry>();

    public Env(bool brokenAudit = false, Action<IServiceCollection>? more = null)
    {
        var s = new ServiceCollection();
        s.AddLogging(b => b.SetMinimumLevel(LogLevel.None));
        s.AddCipher(o => o.PasswordHashIterations = 10_000);
        var ambient = new AmbientTenantContext();
        s.AddSingleton(ambient); s.AddSingleton<ITenantContextAccessor>(ambient); s.AddSingleton<ITenantContext>(ambient);
        s.AddSingleton<IPassportDbFactory>(new InMemoryPassportDb(new InMemoryDatabaseRoot(), Guid.NewGuid().ToString(), ambient));
        s.AddPassport(PermissionCatalog.FromTypes(typeof(AtriumPermissions), typeof(Perm)), o => o.MinPasswordLength = 8);
        if (brokenAudit) s.AddSingleton<IChronicle, ThrowingChronicle>(); else s.AddChronicle();
        s.AddAtrium();
        s.AddAdminModule<SampleModule>();
        s.AddSingleton<IAdminUserAccessor>(Accessor);
        more?.Invoke(s);
        Sp = s.BuildServiceProvider();
    }

    public static AdminUser User(string id = "admin-1", params string[] perms) => new(id, "acme", "Admin", perms.ToHashSet());
    public static AdminUser Admin(string id = "admin-1") => User(id, AtriumPermissions.Access, AtriumPermissions.UsersRead, AtriumPermissions.UsersManage, AtriumPermissions.AuditRead, AtriumPermissions.AuditVerify, "sample.read", "sample.write");

    public async Task<string> Render<T>(Dictionary<string, object?>? parameters = null) where T : IComponent
    {
        await using var renderer = new HtmlRenderer(Sp, Sp.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<T>(parameters is null ? ParameterView.Empty : ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    public ValueTask DisposeAsync() => Sp.DisposeAsync();
}

public class RegistryTests
{
    [Fact]
    public async Task Users_see_only_modules_pages_and_actions_they_may_use()
    {
        await using var env = new Env();
        var admin = env.Registry.GetVisibleModules(Env.Admin());
        Assert.Equal(["sample", "passport", "audit"], admin.Select(m => m.Module.Id)); // by Order: 5, 10, 20

        var reader = env.Registry.GetVisibleModules(Env.User("u", AtriumPermissions.Access, AtriumPermissions.UsersRead));
        Assert.Equal(["sample", "passport"], reader.Select(m => m.Module.Id)); // sample has permission-less actions
        var passport = reader.Single(m => m.Module.Id == "passport");
        Assert.Equal(["users", "roles"], passport.Pages.Select(p => p.Route));
        Assert.Empty(passport.Actions); // no atrium.users.manage
        Assert.Empty(reader.Single(m => m.Module.Id == "sample").Pages); // pages need sample.read

        Assert.Empty(env.Registry.GetVisibleModules(Env.User("u", AtriumPermissions.UsersRead))); // no atrium.access → nothing
    }

    [Fact]
    public async Task Pages_and_actions_are_found_by_route_and_id_and_duplicates_are_rejected()
    {
        await using var env = new Env();
        Assert.Equal("Things", env.Registry.FindPage("/sample/things/")?.Title);
        Assert.Null(env.Registry.FindPage("nope"));
        Assert.Equal("sample", env.Registry.FindAction("sample.ping")!.Value.Module.Id);

        var dup = new Env(more: s => s.AddAdminModule<SampleModule>());
        Assert.Throws<AtriumException>(() => dup.Registry);
    }
}

public class ExecutorTests
{
    [Fact]
    public async Task Successful_actions_record_intent_and_outcome_in_chronicle_with_the_actor()
    {
        await using var env = new Env();
        using var _ = env.Tenants.Use("acme");
        var outcome = await env.Executor.ExecuteAsync("sample.ping", new Dictionary<string, string> { ["target"] = "t9" }, Env.Admin("alice"));

        Assert.True(outcome.Success);
        Assert.Equal("pong t9", outcome.Message);
        var entries = (await env.Chronicle.QueryAsync()).OrderBy(e => e.Sequence).ToList();
        Assert.Equal(["atrium.action.started", "atrium.action.succeeded"], entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal("alice", e.Actor));
        Assert.Equal(("thing", "t9"), (entries[1].EntityType!, entries[1].EntityId!)); // outcome names what was affected
        Assert.Contains("\"actionId\":\"sample.ping\"", entries[0].DataJson);
        Assert.True((await env.Chronicle.VerifyAsync()).IsValid);
    }

    [Fact]
    public async Task Denied_actions_do_not_run_but_are_audited()
    {
        await using var env = new Env();
        using var _ = env.Tenants.Use("acme");
        var before = SampleModule.Runs;
        var outcome = await env.Executor.ExecuteAsync("sample.ping", new Dictionary<string, string> { ["target"] = "x" }, Env.User("bob", AtriumPermissions.Access)); // lacks sample.write

        Assert.Equal(AdminActionStatus.Denied, outcome.Status);
        Assert.Equal(before, SampleModule.Runs);
        Assert.Equal(["atrium.action.denied"], (await env.Chronicle.QueryAsync()).Select(e => e.Action));

        var noAccess = await env.Executor.ExecuteAsync("sample.boom", null, Env.User("bob")); // even a permission-less action needs atrium.access
        Assert.Equal(AdminActionStatus.Denied, noAccess.Status);
    }

    [Fact]
    public async Task Missing_required_parameters_are_rejected_without_running()
    {
        await using var env = new Env();
        using var _ = env.Tenants.Use("acme");
        var before = SampleModule.Runs;
        var outcome = await env.Executor.ExecuteAsync("sample.ping", new Dictionary<string, string> { ["target"] = " " }, Env.Admin());
        Assert.Equal(AdminActionStatus.Invalid, outcome.Status);
        Assert.Contains("Target", outcome.Message);
        Assert.Equal(before, SampleModule.Runs);
        Assert.Equal(["atrium.action.rejected"], (await env.Chronicle.QueryAsync()).Select(e => e.Action));
    }

    [Fact]
    public async Task Failing_actions_report_failure_and_are_audited()
    {
        await using var env = new Env();
        using var _ = env.Tenants.Use("acme");
        var outcome = await env.Executor.ExecuteAsync("sample.boom", null, Env.Admin());
        Assert.Equal(AdminActionStatus.Failed, outcome.Status);
        Assert.Contains("kaboom", outcome.Message);
        Assert.Equal(["atrium.action.failed", "atrium.action.started"], (await env.Chronicle.QueryAsync()).Select(e => e.Action)); // newest first
    }

    [Fact]
    public async Task Sensitive_parameters_never_reach_the_audit_trail()
    {
        await using var env = new Env();
        using var _ = env.Tenants.Use("acme");
        await env.Executor.ExecuteAsync("sample.secret", new Dictionary<string, string> { ["user"] = "carol", ["password"] = "hunter2-very-secret" }, Env.Admin());

        var entries = await env.Chronicle.QueryAsync();
        Assert.All(entries, e => Assert.DoesNotContain("hunter2", e.DataJson));
        Assert.All(entries, e => Assert.Contains("carol", e.DataJson));
        Assert.All(entries, e => Assert.Contains("\"redacted\":[\"password\"]", e.DataJson));
    }

    [Fact]
    public async Task If_the_intent_cannot_be_audited_the_action_does_not_run()
    {
        await using var env = new Env(brokenAudit: true);
        using var _ = env.Tenants.Use("acme");
        var before = SampleModule.Runs;
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Executor.ExecuteAsync("sample.ping", new Dictionary<string, string> { ["target"] = "x" }, Env.Admin()));
        Assert.Equal(before, SampleModule.Runs); // fail closed
    }

    [Fact]
    public async Task Unknown_actions_are_an_error()
    {
        await using var env = new Env();
        await Assert.ThrowsAsync<AtriumException>(() => env.Executor.ExecuteAsync("nope", null, Env.Admin()));
    }
}

public class BuiltInModuleTests
{
    private static async Task<(Guid Admin, Guid Target)> Seed(Env env)
    {
        using (env.Tenants.UseSystem()) await env.Sp.GetRequiredService<ITenantAdmin>().CreateAsync("acme", "Acme");
        using var _ = env.Tenants.Use("acme");
        var p = env.Sp.GetRequiredService<IPrincipalService>();
        return ((await p.CreateAsync("admin@x.io", "Admin")).Id, (await p.CreateAsync("target@x.io", "Target")).Id);
    }

    [Fact]
    public async Task Deactivate_and_activate_user_actions_change_passport_and_are_audited()
    {
        await using var env = new Env();
        var (admin, target) = await Seed(env);
        using var _ = env.Tenants.Use("acme");
        var principals = env.Sp.GetRequiredService<IPrincipalService>();
        var user = Env.Admin(admin.ToString());
        var args = new Dictionary<string, string> { ["principalId"] = target.ToString() };

        Assert.True((await env.Executor.ExecuteAsync("passport.user.deactivate", args, user)).Success);
        Assert.False((await principals.GetAsync(target))!.IsActive);
        Assert.True((await env.Executor.ExecuteAsync("passport.user.activate", args, user)).Success);
        Assert.True((await principals.GetAsync(target))!.IsActive);

        var succeeded = (await env.Chronicle.QueryAsync(new ChronicleQuery { Action = "atrium.action.succeeded" })).ToList();
        Assert.Equal(2, succeeded.Count);
        Assert.All(succeeded, e => Assert.Equal(("principal", target.ToString()), (e.EntityType!, e.EntityId!)));
    }

    [Fact]
    public async Task Admins_cannot_deactivate_themselves_and_bad_ids_are_reported()
    {
        await using var env = new Env();
        var (admin, _) = await Seed(env);
        using var _ = env.Tenants.Use("acme");
        var user = Env.Admin(admin.ToString());

        var self = await env.Executor.ExecuteAsync("passport.user.deactivate", new Dictionary<string, string> { ["principalId"] = admin.ToString() }, user);
        Assert.Equal(AdminActionStatus.Failed, self.Status);
        Assert.True((await env.Sp.GetRequiredService<IPrincipalService>().GetAsync(admin))!.IsActive);
        Assert.Equal(AdminActionStatus.Failed, (await env.Executor.ExecuteAsync("passport.user.deactivate", new Dictionary<string, string> { ["principalId"] = "nope" }, user)).Status);
    }

    [Fact]
    public async Task Reset_mfa_removes_factors_and_verify_chain_reports_integrity()
    {
        await using var env = new Env();
        var (admin, target) = await Seed(env);
        using var _ = env.Tenants.Use("acme");
        await env.Sp.GetRequiredService<IMfaService>().BeginTotpEnrollmentAsync(target);
        var user = Env.Admin(admin.ToString());

        Assert.True((await env.Executor.ExecuteAsync("passport.user.reset-mfa", new Dictionary<string, string> { ["principalId"] = target.ToString() }, user)).Success);
        var verify = await env.Executor.ExecuteAsync("audit.verify-chain", null, user);
        Assert.True(verify.Success);
        Assert.Contains("intact", verify.Message);
    }
}

public class ComponentTests
{
    private sealed record Row(string Name, int N);

    [Fact]
    public async Task DataGrid_renders_headers_rows_encoded_values_and_the_pager()
    {
        await using var env = new Env();
        var html = await env.Render<DataGrid<Row>>(new()
        {
            ["Columns"] = (IReadOnlyList<GridColumn<Row>>)[new("Name", r => r.Name), new("N", r => r.N.ToString())],
            ["Load"] = new Func<int, int, Task<DataPage<Row>>>((skip, take) => Task.FromResult(new DataPage<Row>([new("<b>Ada</b>", 1), new("Bob", 2)], true))),
        });

        Assert.Contains("<th>Name</th>", html);
        Assert.Contains("&lt;b&gt;Ada&lt;/b&gt;", html);   // encoded, never raw markup
        Assert.DoesNotContain("<b>Ada</b>", html);
        Assert.Contains("<td>Bob</td>", html);
        Assert.Contains("Rows 1–2", html);
    }

    [Fact]
    public async Task DataGrid_shows_empty_text()
    {
        await using var env = new Env();
        var html = await env.Render<DataGrid<Row>>(new()
        {
            ["Columns"] = (IReadOnlyList<GridColumn<Row>>)[new("Name", r => r.Name)],
            ["Load"] = new Func<int, int, Task<DataPage<Row>>>((_, _) => Task.FromResult(new DataPage<Row>([], false))),
            ["EmptyText"] = "Nobody here",
        });
        Assert.Contains("Nobody here", html);
    }

    [Fact]
    public async Task Nav_lists_only_permitted_pages()
    {
        await using var env = new Env();
        env.Accessor.User = Env.User("u", AtriumPermissions.Access, AtriumPermissions.UsersRead);
        var html = await env.Render<AdminNav>();
        Assert.Contains("/admin/users", html);
        Assert.Contains("/admin/roles", html);
        Assert.DoesNotContain("/admin/audit", html);
        Assert.DoesNotContain("/admin/sample/things", html);

        env.Accessor.User = Env.Admin();
        html = await env.Render<AdminNav>();
        Assert.Contains("/admin/audit", html);
        Assert.Contains("/admin/sample/things", html);
        Assert.DoesNotContain("/admin/hidden", html); // ShowInNav = false
    }

    [Fact]
    public async Task Action_button_is_rendered_only_for_users_allowed_to_run_it()
    {
        await using var env = new Env();
        env.Accessor.User = Env.User("u", AtriumPermissions.Access);
        Assert.DoesNotContain("<button", await env.Render<ActionButton>(new() { ["ActionId"] = "audit.verify-chain" }));

        env.Accessor.User = Env.Admin();
        var html = await env.Render<ActionButton>(new() { ["ActionId"] = "audit.verify-chain" });
        Assert.Contains("Verify audit chain", html);
        Assert.Contains("<button", html);
    }

    [Fact]
    public async Task Page_host_enforces_sign_in_access_permission_and_unknown_routes()
    {
        await using var env = new Env();

        env.Accessor.User = null;
        Assert.Contains("Sign in", await env.Render<AdminPageHost>(new() { ["Path"] = "users" }));

        env.Accessor.User = Env.User("u", AtriumPermissions.UsersRead);
        Assert.Contains("don't have access", await env.Render<AdminPageHost>(new() { ["Path"] = "users" }));

        env.Accessor.User = Env.User("u", AtriumPermissions.Access);
        Assert.Contains("don't have access", await env.Render<AdminPageHost>(new() { ["Path"] = "users" })); // page needs users.read
        Assert.Contains("Page not found", await env.Render<AdminPageHost>(new() { ["Path"] = "nope" }));
        Assert.Contains("Choose a section", await env.Render<AdminPageHost>());
    }

    [Fact]
    public async Task Built_in_pages_render_real_passport_and_chronicle_data()
    {
        await using var env = new Env();
        using (env.Tenants.UseSystem()) await env.Sp.GetRequiredService<ITenantAdmin>().CreateAsync("acme", "Acme");
        using var _ = env.Tenants.Use("acme");
        var role = await env.Sp.GetRequiredService<IRoleService>().CreateAsync("support", [AtriumPermissions.UsersRead]);
        var principals = env.Sp.GetRequiredService<IPrincipalService>();
        var ada = await principals.CreateAsync("ada@x.io", "Ada Lovelace");
        await principals.AssignRoleAsync(ada.Id, role.Id);
        await env.Chronicle.RecordAsync(new AuditRecord { Action = "thing.created", EntityType = "thing", EntityId = "7", Actor = "someone" });
        env.Accessor.User = Env.Admin();

        var users = await env.Render<UsersPage>();
        Assert.Contains("ada@x.io", users);
        Assert.Contains("Ada Lovelace", users);
        Assert.Contains("support", users);
        Assert.Contains("Deactivate user", users);

        Assert.Contains("MFA", await env.Render<RolesPage>());
        var audit = await env.Render<AuditLogPage>();
        Assert.Contains("thing.created", audit);
        Assert.Contains("thing/7", audit);

        var history = await env.Render<EntityHistory>(new() { ["EntityType"] = "thing", ["EntityId"] = "7" });
        Assert.Contains("thing.created", history);
        Assert.Contains("someone", history);
    }
}
