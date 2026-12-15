using System.Security.Claims;
using System.Text.Json;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace RagApi.Api.Auth;

/// <summary>
/// Esquema <c>ApiKey</c> (header <c>X-API-Key</c>, D33). Sem header: sem resultado (o desafio vira 401). Vazio, repetido
/// ou desconhecido: falha, sempre com a mesma mensagem, que não ecoa o valor (I28).
/// </summary>
internal sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ApiKeyVerifier verifier,
    IProblemDetailsService problemDetails)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";
    public const string HeaderName = "X-API-Key";
    public const string ScopeClaim = "scope";

    public const string UnauthorizedTitle = "Chave de API ausente ou inválida. Envie-a no header X-API-Key.";
    public const string ForbiddenTitle = "A chave de API não tem permissão para esta operação.";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var values))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        if (values.Count != 1 || verifier.Verify(values[0]) is not { } identity)
        {
            return Task.FromResult(AuthenticateResult.Fail("Chave de API inválida."));
        }

        List<Claim> claims = [new(ClaimTypes.NameIdentifier, identity.Id)];
        claims.AddRange(identity.Scopes.Select(scope => new Claim(ScopeClaim, scope)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = SchemeName;
        return WriteProblemAsync(StatusCodes.Status401Unauthorized, UnauthorizedTitle);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        WriteProblemAsync(StatusCodes.Status403Forbidden, ForbiddenTitle);

    private async Task WriteProblemAsync(int status, string title)
    {
        Response.StatusCode = status;
        var context = new ProblemDetailsContext
        {
            HttpContext = Context,
            ProblemDetails = { Status = status, Title = title },
        };

        // WriteAsync lança se nenhum writer aceita o Accept (ex.: text/plain): o 401 viraria 500 com log de erro, que um
        // cliente anônimo poderia repetir à vontade. Mesmo tratamento do 429.
        if (!await problemDetails.TryWriteAsync(context))
        {
            await Response.WriteAsJsonAsync(context.ProblemDetails, (JsonSerializerOptions?)null, "application/problem+json", Context.RequestAborted);
        }
    }
}
