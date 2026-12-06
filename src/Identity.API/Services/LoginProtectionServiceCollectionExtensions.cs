namespace eShop.Identity.API.Services;

public static class LoginProtectionServiceCollectionExtensions
{
    public static IServiceCollection AddUnknownUserLoginProtection(this IServiceCollection services)
    {
        services.AddSingleton<UnknownUserPasswordVerifier>();
        return services;
    }
}
