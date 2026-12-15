using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;
using Polly;
using RagApi.Application.Ai;
using RagApi.Application.Domain;

namespace RagApi.Infrastructure.Ai;

public static class AiServiceCollectionExtensions
{
    /// <summary>Gerador "cru" do SDK; os testes trocam este serviço e mantêm o mapeamento de erros real.</summary>
    public const string ProviderKey = "ai-provider";

    public const string ChatProviderKey = "ai-chat";

    internal const string HttpClientName = "ai-provider";

    internal const string ChatHttpClientName = "ai-chat";

    /// <summary>
    /// OpenAI ou Azure OpenAI (endpoint v1, D13 da FEAT-006) pelo mesmo SDK, com a resiliência do
    /// <c>Microsoft.Extensions.Http.Resilience</c> no transporte e os retries do SDK desligados.
    /// </summary>
    public static IServiceCollection AddAiProvider(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        services.AddOptions<AiOptions>()
            .Bind(configuration.GetSection(AiOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<AiPricingOptions>()
            .Bind(configuration.GetSection(AiPricingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Dois HttpClient nomeados, cada um com timeouts, retry e circuit breaker próprios: o chat é mais lento, e um
        // circuito aberto num não derruba o outro. Um só nível de retry: o do handler (o do SDK fica desligado).
        AddResilientClient(services, HttpClientName, ai => (ai.AttemptTimeoutSeconds, ai.TotalTimeoutSeconds, ai.MaxRetries), embeddings: true);
        AddResilientClient(services, ChatHttpClientName, ai => (ai.ChatAttemptTimeoutSeconds, ai.ChatTotalTimeoutSeconds, ai.ChatMaxRetries), embeddings: false);

        services.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>(ProviderKey, (sp, _) =>
        {
            var ai = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            return CreateClient(sp, ai, HttpClientName, ai.TotalTimeoutSeconds)
                .GetEmbeddingClient(ai.EmbeddingModel)
                .AsIEmbeddingGenerator(EmbeddingSpec.Dimensions);
        });

        // Ordem: uso (tokens, latência, custo) → mapeamento de erros → SDK.
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp => new UsageLoggingEmbeddingGenerator(
            new ProviderErrorMappingEmbeddingGenerator(
                sp.GetRequiredKeyedService<IEmbeddingGenerator<string, Embedding<float>>>(ProviderKey),
                sp.GetRequiredService<ILogger<ProviderErrorMappingEmbeddingGenerator>>()),
            sp.GetRequiredService<IOptions<AiOptions>>().Value.EmbeddingModel,
            sp.GetRequiredService<IOptions<AiPricingOptions>>().Value,
            sp.GetRequiredService<ILoggerFactory>()));

        // Segundo OpenAIClient: o transporte é um por cliente. Sem UseLogging/OpenTelemetry no pipeline (I7).
        services.AddKeyedSingleton<IChatClient>(ChatProviderKey, (sp, _) =>
        {
            var ai = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            return CreateClient(sp, ai, ChatHttpClientName, ai.ChatTotalTimeoutSeconds)
                .GetChatClient(ai.ChatModel)
                .AsIChatClient();
        });

        services.AddSingleton<IChatClient>(sp => new UsageLoggingChatClient(
            new ProviderErrorMappingChatClient(
                sp.GetRequiredKeyedService<IChatClient>(ChatProviderKey),
                sp.GetRequiredService<ILogger<ProviderErrorMappingChatClient>>()),
            sp.GetRequiredService<IOptions<AiOptions>>().Value.ChatModel,
            sp.GetRequiredService<IOptions<AiPricingOptions>>().Value,
            sp.GetRequiredService<ILoggerFactory>()));

        return services;
    }

    private static void AddResilientClient(
        IServiceCollection services,
        string name,
        Func<AiOptions, (int Attempt, int Total, int Retries)> timeouts,
        bool embeddings)
    {
        var builder = services.AddHttpClient(name)
            // I19: sem redirect (o destino é só o da configuração). Conexões recicladas para acompanhar o DNS,
            // já que o HttpClient vive dentro do singleton do SDK.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                // I19: HTTPS_PROXY/ALL_PROXY do ambiente não desviam o tráfego (um proxy com interceptação TLS veria a chave).
                UseProxy = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            });

        if (embeddings)
        {
            // Fora da resiliência: resposta fora de ordem não é transitória, não adianta repetir.
            builder.AddHttpMessageHandler(() => new EmbeddingOrderHandler());
        }

        builder.AddStandardResilienceHandler()
            .Configure((HttpStandardResilienceOptions resilience, IServiceProvider sp) =>
            {
                var (attempt, total, retries) = timeouts(sp.GetRequiredService<IOptions<AiOptions>>().Value);
                var ai = sp.GetRequiredService<IOptions<AiOptions>>().Value;

                resilience.AttemptTimeout.Timeout = TimeSpan.FromSeconds(attempt);
                resilience.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(total);

                // 429, 5xx e erros de rede; respeita Retry-After. Teto de chamadas = 1 + retries (I17).
                resilience.Retry.MaxRetryAttempts = retries;
                resilience.Retry.Delay = TimeSpan.FromMilliseconds(ai.RetryBaseDelayMilliseconds);
                resilience.Retry.BackoffType = DelayBackoffType.Exponential;
                resilience.Retry.UseJitter = true;

                // Os padrões (100 chamadas na janela) nunca abririam neste volume. O handler exige janela ≥ 2 × tentativa.
                resilience.CircuitBreaker.MinimumThroughput = 5;
                resilience.CircuitBreaker.FailureRatio = 0.5;
                resilience.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(Math.Max(60, 2 * attempt));
                resilience.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
            });
    }

    private static OpenAIClient CreateClient(IServiceProvider sp, AiOptions ai, string httpClientName, int totalTimeoutSeconds)
    {
        var clientOptions = new OpenAIClientOptions
        {
            Transport = new HttpClientPipelineTransport(sp.GetRequiredService<IHttpClientFactory>().CreateClient(httpClientName)),
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
            // Acima do total do handler, para não cortar antes dele (o padrão de 100 s fica implícito demais).
            NetworkTimeout = TimeSpan.FromSeconds(totalTimeoutSeconds + 5),
        };

        if (ai.IsAzure)
        {
            // Endpoint v1 do Azure OpenAI (GA desde ago/2025): compatível com a API da OpenAI, sem api-version;
            // a chave vai em Authorization: Bearer.
            clientOptions.Endpoint = new Uri(new Uri(ai.Endpoint!), "openai/v1/");
        }

        return new OpenAIClient(new ApiKeyCredential(ai.ApiKey!), clientOptions);
    }
}
