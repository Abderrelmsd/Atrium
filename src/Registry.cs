namespace Atrium;

internal sealed class AdminRegistry : IAdminRegistry
{
    private readonly IReadOnlyList<IAdminModule> _modules;
    private readonly Dictionary<string, AdminPage> _pages;
    private readonly Dictionary<string, (IAdminModule, IAdminAction)> _actions;

    public AdminRegistry(IEnumerable<IAdminModule> modules)
    {
        _modules = [.. modules.OrderBy(m => m.Order).ThenBy(m => m.Title, StringComparer.Ordinal)];
        _pages = new Dictionary<string, AdminPage>(StringComparer.OrdinalIgnoreCase);
        _actions = new Dictionary<string, (IAdminModule, IAdminAction)>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var m in _modules)
        {
            if (!ids.Add(m.Id)) throw new AtriumException($"Duplicate admin module id '{m.Id}'.");
            foreach (var p in m.Pages)
                if (!_pages.TryAdd(Normalize(p.Route), p)) throw new AtriumException($"Duplicate admin page route '{p.Route}' (module '{m.Id}').");
            foreach (var a in m.Actions)
                if (!_actions.TryAdd(a.Id, (m, a))) throw new AtriumException($"Duplicate admin action id '{a.Id}' (module '{m.Id}').");
        }
    }

    public IReadOnlyList<VisibleModule> GetVisibleModules(AdminUser user)
    {
        if (!user.Has(AtriumPermissions.Access)) return [];
        return [.. _modules
            .Select(m => new VisibleModule(m, [.. m.Pages.Where(p => user.Has(p.RequiredPermission))], [.. m.Actions.Where(a => user.Has(a.RequiredPermission))]))
            .Where(v => v.Pages.Count > 0 || v.Actions.Count > 0)];
    }

    public AdminPage? FindPage(string route) => _pages.GetValueOrDefault(Normalize(route));
    public (IAdminModule Module, IAdminAction Action)? FindAction(string actionId) => _actions.TryGetValue(actionId, out var v) ? v : null;

    private static string Normalize(string route) => route.Trim('/');
}
