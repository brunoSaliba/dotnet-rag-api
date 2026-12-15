using System.Collections.Frozen;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using RagApi.Application.Ingestion;

namespace RagApi.Infrastructure.Pdf.Worker;

/// <summary>
/// Protocolo entre a API e o processo de parse (I13): o PDF entra pelo stdin, os limites vão como argumentos e
/// o resultado volta pelo stdout como JSON com discriminador. O pai trata a saída como não confiável (I14).
/// </summary>
internal static class PdfWorkerProtocol
{
    public const string WorkerFlag = "--pdf-worker";
    public const string ProbeFlag = "--probe";

    public const int ExitOk = 0;
    public const int ExitUsage = 2;
    public const int ExitRejected = 3;

    public const string KindPages = "pages";
    public const string KindRejected = "rejected";

    /// <summary>
    /// Motivos que o worker pode devolver. <c>NoExtractableText</c> é decidido pela API depois da sanitização e
    /// <c>ProcessingLimit</c> só pelo pai: um worker comprometido não escolhe a resposta além destes.
    /// </summary>
    public static readonly FrozenDictionary<string, PdfRejectionReason> WorkerReasons = new[]
    {
        PdfRejectionReason.Malformed,
        PdfRejectionReason.Encrypted,
        PdfRejectionReason.TooManyPages,
        PdfRejectionReason.TooMuchText,
        PdfRejectionReason.DecompressionLimit,
        PdfRejectionReason.UnsupportedEncoding,
    }.ToFrozenDictionary(reason => reason.ToString(), StringComparer.Ordinal);

    // Sem escape de não-ASCII: o teto de saída fica previsível (até 6 bytes por caractere, nos controles escapados).
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Teto de bytes lidos do stdout do worker.</summary>
    public static long MaxOutputBytes(PdfExtractionLimits limits) =>
        (limits.MaxExtractedChars * 6L) + (limits.MaxPages * 64L) + (64 * 1024);

    public static IReadOnlyList<string> BuildArguments(PdfExtractionLimits limits, long maxFileBytes, int timeoutSeconds) =>
    [
        "--max-file-bytes", maxFileBytes.ToString(CultureInfo.InvariantCulture),
        "--max-pages", limits.MaxPages.ToString(CultureInfo.InvariantCulture),
        "--max-chars", limits.MaxExtractedChars.ToString(CultureInfo.InvariantCulture),
        "--timeout-seconds", timeoutSeconds.ToString(CultureInfo.InvariantCulture),
    ];

    public static bool TryParseArguments(IReadOnlyList<string> args, out WorkerRequest request)
    {
        request = default;
        if (args.Count != 8
            || args[0] != "--max-file-bytes" || !TryParsePositive(args[1], out var maxFileBytes)
            || args[2] != "--max-pages" || !TryParsePositive(args[3], out var maxPages) || maxPages > int.MaxValue
            || args[4] != "--max-chars" || !TryParsePositive(args[5], out var maxChars) || maxChars > int.MaxValue
            || args[6] != "--timeout-seconds" || !TryParsePositive(args[7], out var timeout) || timeout > 3600)
        {
            return false;
        }

        request = new WorkerRequest(maxFileBytes, new PdfExtractionLimits((int)maxPages, (int)maxChars), (int)timeout);
        return true;
    }

    /// <summary>
    /// Valida a saída do worker e a converte em resultado. Exit code e discriminador precisam concordar; páginas,
    /// numeração e total de caracteres são conferidos de novo. Qualquer desvio vira <c>ProcessingLimit</c>.
    /// </summary>
    public static ExtractedPdf Interpret(int exitCode, byte[] output, PdfExtractionLimits limits)
    {
        WorkerOutput? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<WorkerOutput>(output, JsonOptions);
        }
        catch (JsonException)
        {
            throw new PdfRejectedException(PdfRejectionReason.ProcessingLimit);
        }

        if (exitCode == ExitRejected && parsed is { Kind: KindRejected, Reason: { } name, Pages: null }
            && WorkerReasons.TryGetValue(name, out var reason))
        {
            throw new PdfRejectedException(reason);
        }

        // Zero páginas viraria 422 NoExtractableText, motivo que só a API decide: o worker devolve Malformed.
        if (exitCode != ExitOk || parsed is not { Kind: KindPages, Pages: { } pages, Reason: null }
            || pages.Count == 0 || pages.Count > limits.MaxPages)
        {
            throw new PdfRejectedException(PdfRejectionReason.ProcessingLimit);
        }

        var result = new List<ExtractedPage>(pages.Count);
        long totalChars = 0;
        for (var i = 0; i < pages.Count; i++)
        {
            if (pages[i] is not { Text: { } text } page || page.Number != i + 1)
            {
                throw new PdfRejectedException(PdfRejectionReason.ProcessingLimit);
            }

            totalChars += text.Length;
            if (totalChars > limits.MaxExtractedChars)
            {
                throw new PdfRejectedException(PdfRejectionReason.ProcessingLimit);
            }

            result.Add(new ExtractedPage(page.Number, text));
        }

        return new ExtractedPdf(result);
    }

    private static bool TryParsePositive(string value, out long result) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result > 0;
}

internal readonly record struct WorkerRequest(long MaxFileBytes, PdfExtractionLimits Limits, int TimeoutSeconds);

internal sealed record WorkerOutput(string? Kind, IReadOnlyList<WorkerPage>? Pages, string? Reason);

internal sealed record WorkerPage(int Number, string? Text);
