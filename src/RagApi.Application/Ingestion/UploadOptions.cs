using System.ComponentModel.DataAnnotations;

namespace RagApi.Application.Ingestion;

/// <summary>
/// Limites do upload (<c>Rag:Upload</c>). Validados no startup: configuração inválida derruba a API na subida,
/// não na primeira requisição.
/// </summary>
public sealed class UploadOptions
{
    public const string SectionName = "Rag:Upload";

    [Range(1, 50)]
    public int MaxFileSizeMb { get; set; } = 10;

    [Range(1, 10_000)]
    public int MaxPages { get; set; } = 100;

    // Teto 5M: o chunking é linear (~1,5 s por 2M caracteres) e roda no processo da API (FEAT-004, AC-C6).
    [Range(1, 5_000_000)]
    public int MaxExtractedChars { get; set; } = 2_000_000;

    /// <summary>Teto de custo e de tempo do upload (I17, D14 da FEAT-006): ~500 mil tokens, 16 lotes de embedding.</summary>
    [Range(1, 10_000)]
    public int MaxChunksPerDocument { get; set; } = 1000;

    /// <summary>Prazo total do upload; ao estourar, o middleware responde 504 e nada é gravado.</summary>
    [Range(5, 300)]
    public int RequestTimeoutSeconds { get; set; } = 60;

    [Range(1, 64)]
    public int MaxConcurrentUploads { get; set; } = 2;

    /// <summary>Tempo de parede do processo de parse, desde o start (I13).</summary>
    [Range(1, 300)]
    public int ParseTimeoutSeconds { get; set; } = 20;

    /// <summary>Teto do heap do GC no processo de parse (<c>DOTNET_GCHeapHardLimit</c>).</summary>
    [Range(32, 4096)]
    public int WorkerHeapLimitMb { get; set; } = 192;

    /// <summary>Caminho do executável <c>dotnet</c> para o worker; vazio = o muxer do runtime atual.</summary>
    public string? WorkerDotnetPath { get; set; }

    public long MaxFileSizeBytes => MaxFileSizeMb * 1024L * 1024L;

    public PdfExtractionLimits ExtractionLimits => new(MaxPages, MaxExtractedChars);
}
