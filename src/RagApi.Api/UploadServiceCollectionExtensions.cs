using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RagApi.Api.Endpoints;
using Microsoft.AspNetCore.Http.Timeouts;
using RagApi.Application.Ai;
using RagApi.Application.Ingestion;
using RagApi.Infrastructure;

namespace RagApi.Api;

internal static class UploadServiceCollectionExtensions
{
    public static IServiceCollection AddDocumentUpload(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<UploadOptions>()
            .Bind(configuration.GetSection(UploadOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(sp => sp.GetRequiredService<IOptions<UploadOptions>>().Value.ExtractionLimits);
        services.AddPdfTextExtraction(typeof(Program).Assembly.Location);
        services.AddScoped<DocumentIngestionService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(sp => new IngestionSettings(
            sp.GetRequiredService<IOptions<UploadOptions>>().Value.MaxChunksPerDocument,
            sp.GetRequiredService<IOptions<AiOptions>>().Value.EmbeddingBatchSize));

        services.AddOptions<ChunkingOptions>()
            .Bind(configuration.GetSection(ChunkingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(sp => new TokenChunker(
            TokenChunker.CreateTokenizer(), sp.GetRequiredService<IOptions<ChunkingOptions>>().Value));

        // Contra slowloris e provedor lento: ao estourar, o middleware cancela o RequestAborted e responde 504.
        services.AddRequestTimeouts();
        services.AddOptions<RequestTimeoutOptions>().Configure<IOptions<UploadOptions>>((timeouts, upload) =>
            timeouts.AddPolicy(DocumentsEndpoints.UploadTimeoutPolicy, TimeSpan.FromSeconds(upload.Value.RequestTimeoutSeconds)));

        return services;
    }
}
