using System.Text.RegularExpressions;

namespace RagApi.Application.Domain;

/// <summary>Um PDF indexado. O arquivo original não é guardado: só metadados e o hash.</summary>
public sealed partial class Document
{
    public const int MaxFileNameLength = 255;

    private Document()
    {
        // Usado pelo EF Core na materialização.
    }

    public Guid Id { get; private set; }

    public string FileName { get; private set; } = string.Empty;

    /// <summary>SHA-256 do arquivo em hexadecimal minúsculo; identifica duplicados.</summary>
    public string Sha256 { get; private set; } = string.Empty;

    public int PageCount { get; private set; }

    public int ChunkCount { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static Document Create(string fileName, string sha256, int pageCount, int chunkCount, DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(sha256);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageCount, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkCount, 1);

        if (!Sha256Pattern().IsMatch(sha256))
        {
            throw new ArgumentException("O SHA-256 deve ter 64 caracteres hexadecimais.", nameof(sha256));
        }

        var trimmed = fileName.Trim();

        return new Document
        {
            // UUID v7 é ordenado pelo tempo: inserções sequenciais no índice da chave primária.
            Id = Guid.CreateVersion7(createdAt),
            FileName = Truncate(trimmed, MaxFileNameLength),
            Sha256 = sha256.ToLowerInvariant(),
            PageCount = pageCount,
            ChunkCount = chunkCount,
            // timestamptz no Postgres: o Npgsql exige offset zero.
            CreatedAt = createdAt.ToUniversalTime(),
        };
    }

    // Não corta um par substituto ao meio (ex.: emoji na borda): UTF-16 inválido falha ao gravar no Postgres.
    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return value[..length];
    }

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Pattern();
}
