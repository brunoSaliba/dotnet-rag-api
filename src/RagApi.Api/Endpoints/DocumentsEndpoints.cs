using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using RagApi.Api.Auth;
using RagApi.Application.Abstractions;
using RagApi.Application.Domain;
using RagApi.Application.Ingestion;

namespace RagApi.Api.Endpoints;

public static class DocumentsEndpoints
{
    public const string UploadConcurrencyPolicy = "uploads";
    public const string UploadTimeoutPolicy = "upload-timeout";

    // Folga para o envelope multipart (boundaries e cabeçalhos das partes) além do arquivo.
    private const long MultipartEnvelopeAllowance = 64 * 1024;

    private static ReadOnlySpan<byte> PdfMagic => "%PDF-"u8;

    public static IEndpointRouteBuilder MapDocumentsEndpoints(this IEndpointRouteBuilder app)
    {
        var maxFileSize = app.ServiceProvider.GetRequiredService<IOptions<UploadOptions>>().Value.MaxFileSizeBytes;

        app.MapPost("/documents", UploadAsync)
            // Camada 1: o Kestrel corta o corpo acima do limite antes de bufferizar (413).
            .WithMetadata(new RequestSizeLimitAttribute(maxFileSize + MultipartEnvelopeAllowance))
            .RequireAuthorization(AuthExtensions.WritePolicy)
            .RequireRateLimiting(UploadConcurrencyPolicy)
            // O form é lido à mão (sem binding de IFormFile); isto só documenta o contrato no OpenAPI.
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<DocumentResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout)
            // Contra slowloris e provedor lento: um upload não segura um dos poucos slots por muito tempo.
            .WithRequestTimeout(UploadTimeoutPolicy);

        app.MapGet("/documents", ListAsync)
            .RequireAuthorization(AuthExtensions.ReadPolicy)
            .Produces<IReadOnlyList<DocumentResponse>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        app.MapGet("/documents/{id:guid}", GetAsync)
            .RequireAuthorization(AuthExtensions.ReadPolicy)
            .Produces<DocumentResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapDelete("/documents/{id:guid}", DeleteAsync)
            .RequireAuthorization(AuthExtensions.WritePolicy)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IResult> UploadAsync(
        HttpRequest request,
        DocumentIngestionService ingestion,
        IOptions<UploadOptions> uploadOptions,
        CancellationToken cancellationToken)
    {
        var options = uploadOptions.Value;

        if (!IsMultipartFormData(request.ContentType))
        {
            return Problem(StatusCodes.Status415UnsupportedMediaType, "Envie o arquivo como multipart/form-data.");
        }

        IFormCollection form;
        try
        {
            // Camada 2: limites explícitos do leitor multipart.
            var formOptions = new FormOptions
            {
                MultipartBodyLengthLimit = options.MaxFileSizeBytes,
                ValueCountLimit = 16,
            };
            form = await request.ReadFormAsync(formOptions, cancellationToken);
        }
        catch (BadHttpRequestException ex)
        {
            // Estouro do limite do Kestrel (413) ou corpo inválido (400).
            return Problem(ex.StatusCode, "Requisição inválida ou acima do tamanho permitido.");
        }
        catch (InvalidDataException)
        {
            // Lançada pelo leitor multipart; a mensagem não diz de forma confiável qual limite estourou.
            // Sem Content-Length (envio chunked) o estouro cai no 400: aceito e registrado no plano.
            return request.ContentLength > options.MaxFileSizeBytes
                ? Problem(StatusCodes.Status413PayloadTooLarge, $"O arquivo excede {options.MaxFileSizeMb} MB.")
                : Problem(StatusCodes.Status400BadRequest, "Formulário multipart inválido.");
        }

        if (form.Files.Count != 1)
        {
            return Problem(StatusCodes.Status400BadRequest, "Envie exatamente um arquivo PDF.");
        }

        var file = form.Files[0];
        if (file.Length == 0)
        {
            return Problem(StatusCodes.Status400BadRequest, "O arquivo está vazio.");
        }

        // Camada 3: o tamanho do próprio arquivo.
        if (file.Length > options.MaxFileSizeBytes)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, $"O arquivo excede {options.MaxFileSizeMb} MB.");
        }

        var bytes = new byte[file.Length];
        await using (var stream = file.OpenReadStream())
        {
            await stream.ReadExactlyAsync(bytes, cancellationToken);
        }

        // Extensão e Content-Type da parte são declarados pelo cliente; os primeiros bytes não mentem.
        if (!bytes.AsSpan().StartsWith(PdfMagic))
        {
            return Problem(StatusCodes.Status415UnsupportedMediaType, "O arquivo não é um PDF.");
        }

        try
        {
            var document = await ingestion.IngestAsync(file.FileName, bytes, cancellationToken);
            return TypedResults.Created($"/documents/{document.Id}", DocumentResponse.From(document));
        }
        catch (DuplicateDocumentException ex)
        {
            return TypedResults.Problem(
                title: "Este PDF já foi enviado.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["documentId"] = ex.ExistingDocumentId });
        }
        catch (PdfRejectedException ex)
        {
            return ex.Reason switch
            {
                PdfRejectionReason.Encrypted => Problem(StatusCodes.Status400BadRequest, "PDF cifrado ou protegido por senha não é suportado."),
                PdfRejectionReason.TooManyPages => Problem(StatusCodes.Status400BadRequest, $"O PDF excede o limite de {options.MaxPages} páginas."),
                PdfRejectionReason.TooMuchText => Problem(StatusCodes.Status400BadRequest, "O PDF excede o limite de texto extraído."),
                PdfRejectionReason.DecompressionLimit or PdfRejectionReason.ProcessingLimit or PdfRejectionReason.TooManyChunks => Problem(StatusCodes.Status400BadRequest, "O PDF excede os limites de processamento."),
                PdfRejectionReason.UnsupportedEncoding => Problem(StatusCodes.Status400BadRequest, "O PDF usa uma compressão não suportada."),
                PdfRejectionReason.NoExtractableText => Problem(StatusCodes.Status422UnprocessableEntity, "O PDF não tem texto extraível (PDF escaneado não é suportado)."),
                _ => Problem(StatusCodes.Status400BadRequest, "PDF inválido ou corrompido."),
            };
        }
    }

    private static async Task<IResult> ListAsync(IDocumentRepository repository, CancellationToken cancellationToken)
    {
        var documents = await repository.ListAsync(cancellationToken);
        return TypedResults.Ok(documents.Select(DocumentResponse.From).ToList());
    }

    private static async Task<IResult> GetAsync(Guid id, IDocumentRepository repository, CancellationToken cancellationToken) =>
        await repository.GetAsync(id, cancellationToken) is { } document
            ? TypedResults.Ok(DocumentResponse.From(document))
            : Problem(StatusCodes.Status404NotFound, "Documento não encontrado.");

    private static async Task<IResult> DeleteAsync(Guid id, IDocumentRepository repository, CancellationToken cancellationToken) =>
        await repository.DeleteAsync(id, cancellationToken)
            ? TypedResults.NoContent()
            : Problem(StatusCodes.Status404NotFound, "Documento não encontrado.");

    private static bool IsMultipartFormData(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var mediaType)
        && mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase);

    // Títulos fixos: nada do arquivo nem do parser vai para a resposta (invariante I7).
    private static IResult Problem(int statusCode, string title) =>
        TypedResults.Problem(title: title, statusCode: statusCode);
}

public sealed record DocumentResponse(Guid Id, string FileName, int PageCount, int ChunkCount, DateTimeOffset CreatedAt)
{
    public static DocumentResponse From(Document document) =>
        new(document.Id, document.FileName, document.PageCount, document.ChunkCount, document.CreatedAt);
}
