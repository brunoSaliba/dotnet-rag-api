using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.Extensions.Options;
using RagApi.Api.Endpoints;
using RagApi.Application.Ai;
using RagApi.Application.Query;

namespace RagApi.Api;

internal static class AskServiceCollectionExtensions
{
    public static IServiceCollection AddQuestionAnswering(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RetrievalOptions>()
            .Bind(configuration.GetSection(RetrievalOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(sp =>
        {
            var retrieval = sp.GetRequiredService<IOptions<RetrievalOptions>>().Value;
            var ai = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            return new AskSettings(retrieval.TopK, retrieval.MinSimilarity, ai.ChatMaxOutputTokens, ai.ChatTemperature);
        });
        services.AddScoped<AskService>();

        // Prazo = total do embedding + total do chat + margem: quem estoura primeiro é o provedor, e o 504 diz a causa certa.
        services.AddRequestTimeouts();
        services.AddOptions<RequestTimeoutOptions>().Configure<IOptions<AiOptions>>((timeouts, ai) =>
            timeouts.AddPolicy(
                AskEndpoints.AskTimeoutPolicy,
                TimeSpan.FromSeconds(ai.Value.TotalTimeoutSeconds + ai.Value.ChatTotalTimeoutSeconds + 5)));

        return services;
    }
}
