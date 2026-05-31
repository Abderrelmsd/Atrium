using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Atrium.Modules;
using Passport;

namespace Atrium;

internal sealed class AuthenticationStateAdminUserAccessor(AuthenticationStateProvider auth, IOptions<PassportOptions> passport) : IAdminUserAccessor
{
    public async Task<AdminUser?> GetAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        return user.Identity?.IsAuthenticated == true ? AdminUser.FromClaims(user, passport.Value) : null;
    }
}

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the admin registry and audited executor plus the built-in Passport and Audit modules.
    /// Requires Passport, Chronicle and Bedrock. Register your own modules with <see cref="AddAdminModule{T}"/>.
    /// </summary>
    public static IServiceCollection AddAtrium(this IServiceCollection services, bool includeBuiltInModules = true)
    {
        services.TryAddSingleton<IAdminRegistry, AdminRegistry>();
        services.TryAddSingleton<IAdminActionExecutor, AdminActionExecutor>();
        services.TryAddScoped<IAdminUserAccessor, AuthenticationStateAdminUserAccessor>();
        if (includeBuiltInModules)
        {
            services.AddAdminModule<PassportAdminModule>();
            services.AddAdminModule<AuditAdminModule>();
        }
        return services;
    }

    public static IServiceCollection AddAdminModule<T>(this IServiceCollection services) where T : class, IAdminModule
        => services.AddSingleton<IAdminModule, T>();
}
