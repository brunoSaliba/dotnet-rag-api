using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;

namespace RagApi.Api.Auth;

internal static class AuthExtensions
{
    public const string ReadPolicy = "scope:read";
    public const string WritePolicy = "scope:write";

    public static IServiceCollection AddApiKeyAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ApiKeyOptions>()
            .Bind(configuration.GetSection(ApiKeyOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<ApiKeyVerifier>();

        services.AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, configureOptions: null);

        services.AddAuthorizationBuilder()
            // D34: endpoint sem política explícita exige chave; abrir um endpoint é sempre AllowAnonymous explícito (I26).
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(ApiKeyAuthenticationHandler.SchemeName).RequireAuthenticatedUser().Build())
            .AddPolicy(ReadPolicy, policy => policy.RequireAuthenticatedUser().RequireClaim(ApiKeyAuthenticationHandler.ScopeClaim, ApiKeyScopes.Read))
            .AddPolicy(WritePolicy, policy => policy.RequireAuthenticatedUser().RequireClaim(ApiKeyAuthenticationHandler.ScopeClaim, ApiKeyScopes.Write));

        return services;
    }

    /// <summary>
    /// Autentica antes do rate limiter (partição por chave, I31). O id da chave entra num log scope para correlação;
    /// a chave nunca (I28). A autorização vem depois do rate limiter, para tentativas sem chave gastarem o bucket por IP.
    /// </summary>
    public static WebApplication UseApiKeyAuthentication(this WebApplication app)
    {
        app.UseAuthentication();

        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("RagApi.Api.Auth");
        app.Use(async (context, next) =>
        {
            var keyId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (keyId is null)
            {
                await next(context);
                return;
            }

            using (logger.BeginScope(new Dictionary<string, object?> { ["ApiKeyId"] = keyId }))
            {
                await next(context);
            }
        });

        return app;
    }
}
