using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using RagApi.Api.Auth;
using RagApi.Api.Endpoints;
using RagApi.Application.Ingestion;
using RagApi.Application.Query;

namespace RagApi.Api;

/// <summary>
/// Rate limit em duas camadas. Global, por cliente (chave de API ou IP, token bucket, D20): os endpoints de IA têm o próprio limite, mais
/// estrito; os demais, o limite geral; health fica de fora. Por endpoint: concorrência global de uploads e perguntas.
/// </summary>
internal static class RateLimitingExtensions
{
    public const string AiClientLimitTitle = "Limite de requisições de IA atingido para este cliente. Tente novamente mais tarde.";

    public const string ClientLimitTitle = "Muitas requisições deste cliente. Tente novamente mais tarde.";

    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RateLimitOptions>()
            .Bind(configuration.GetSection(RateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddRateLimiter(options =>
        {
            // Um limiter por cliente e por requisição: os endpoints de IA ficam só com o limite deles (nunca maior que o
            // geral, validado), assim o 429 tem um título inequívoco. O global roda antes da policy do endpoint: uma
            // recusa pela concorrência já gastou um token do limite por cliente (aceito).
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                var limits = context.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value;
                var client = ClientOf(context);
                return PolicyOf(context) switch
                {
                    AskEndpoints.AskConcurrencyPolicy => PerMinute($"ask:{client}", limits.AskPerMinute),
                    DocumentsEndpoints.UploadConcurrencyPolicy => PerMinute($"upload:{client}", limits.UploadsPerMinute),
                    _ => PerMinute($"all:{client}", limits.RequestsPerMinute),
                };
            });

            // I12: no máximo N uploads ao mesmo tempo, sem fila (cada upload ocupa um processo de parse).
            // Sem chave, as policies de concorrência não contam: a requisição termina em 401 e não ocupa slot das chaves
            // válidas; o bucket por IP do global limiter já a limitou.
            options.AddPolicy(DocumentsEndpoints.UploadConcurrencyPolicy, context => !IsAuthenticated(context)
                ? RateLimitPartition.GetNoLimiter("anonymous")
                : RateLimitPartition.GetConcurrencyLimiter("uploads", _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = context.RequestServices.GetRequiredService<IOptions<UploadOptions>>().Value.MaxConcurrentUploads,
                    QueueLimit = 0,
                }));

            // D19 da FEAT-007: teto de perguntas simultâneas, somando todos os clientes.
            options.AddPolicy(AskEndpoints.AskConcurrencyPolicy, context => !IsAuthenticated(context)
                ? RateLimitPartition.GetNoLimiter("anonymous")
                : RateLimitPartition.GetConcurrencyLimiter("ask", _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = context.RequestServices.GetRequiredService<IOptions<RetrievalOptions>>().Value.MaxConcurrentQuestions,
                    QueueLimit = 0,
                }));

            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (rejected, cancellationToken) =>
            {
                var httpContext = rejected.HttpContext;
                var policy = PolicyOf(httpContext);

                // Só o token bucket por cliente informa RetryAfter; sem ele, quem recusou foi a concorrência.
                string title;
                if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    httpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    title = policy is null ? ClientLimitTitle : AiClientLimitTitle;
                }
                else
                {
                    title = policy == AskEndpoints.AskConcurrencyPolicy
                        ? "Muitas perguntas em andamento. Tente novamente em instantes."
                        : "Muitos uploads em andamento. Tente novamente em instantes.";
                }

                var context = new ProblemDetailsContext
                {
                    HttpContext = httpContext,
                    ProblemDetails = { Status = StatusCodes.Status429TooManyRequests, Title = title },
                };

                // WriteAsync lança se nenhum writer aceita o Accept do cliente (ex.: text/plain), e o 429 viraria 500.
                var problemDetails = httpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
                if (!await problemDetails.TryWriteAsync(context))
                {
                    await httpContext.Response.WriteAsJsonAsync(
                        context.ProblemDetails, (JsonSerializerOptions?)null, "application/problem+json", cancellationToken);
                }
            };
        });

        return services;
    }

    /// <summary>
    /// I31: autenticada, a partição é a chave (clientes atrás do mesmo NAT não dividem limite); sem chave, ou com chave
    /// inválida, é o IP, o que também freia força bruta de chaves.
    /// </summary>
    private static string ClientOf(HttpContext context) =>
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } keyId
            ? $"key:{keyId}"
            : $"ip:{ClientIp.PartitionKey(context.Connection.RemoteIpAddress)}";

    private static bool IsAuthenticated(HttpContext context) => context.User.Identity?.IsAuthenticated == true;

    private static string? PolicyOf(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;

    /// <summary>Reposição inteira a cada minuto (sem frações), o que mantém o comportamento previsível e testável.</summary>
    private static RateLimitPartition<string> PerMinute(string key, int permits) =>
        RateLimitPartition.GetTokenBucketLimiter(key, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = permits,
            TokensPerPeriod = permits,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
}
