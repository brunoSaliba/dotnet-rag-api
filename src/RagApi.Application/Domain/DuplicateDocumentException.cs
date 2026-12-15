namespace RagApi.Application.Domain;

/// <summary>Já existe um documento com o mesmo SHA-256.</summary>
public sealed class DuplicateDocumentException(Guid existingDocumentId)
    : Exception($"Documento já indexado: {existingDocumentId}.")
{
    public Guid ExistingDocumentId { get; } = existingDocumentId;
}
