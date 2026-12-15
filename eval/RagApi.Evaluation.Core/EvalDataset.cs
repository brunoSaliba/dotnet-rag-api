using System.Text.Json;

namespace RagApi.Evaluation.Core;

public sealed record EvalDocument(string FileName, IReadOnlyList<string> Pages);

/// <summary>Página (1-based) onde está a resposta. O chunking é por página, então a página é o gabarito.</summary>
public sealed record ExpectedSource(string FileName, int Page);

/// <param name="Expected">Páginas aceitas; acerta se qualquer uma for recuperada (any-of). Vazio se sem resposta.</param>
public sealed record EvalQuestion(
    string Id,
    string Question,
    bool Answerable,
    string? ReferenceAnswer,
    IReadOnlyList<ExpectedSource> Expected);

/// <summary>Documentos fictícios e perguntas com gabarito (D26 a).</summary>
public sealed record EvalDataset(IReadOnlyList<EvalDocument> Documents, IReadOnlyList<EvalQuestion> Questions)
{
    private const string ResourceName = "RagApi.Evaluation.Core.dataset.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static EvalDataset LoadEmbedded()
    {
        using var stream = typeof(EvalDataset).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Recurso {ResourceName} não encontrado.");
        var dataset = JsonSerializer.Deserialize<EvalDataset>(stream, Options)
            ?? throw new InvalidOperationException("Dataset vazio.");
        dataset.Validate();
        return dataset;
    }

    /// <summary>Gabarito coerente: ids únicos, páginas existentes, e só pergunta com resposta tem referência e páginas.</summary>
    public void Validate()
    {
        var pages = Documents.ToDictionary(d => d.FileName, d => d.Pages.Count, StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var question in Questions)
        {
            if (!ids.Add(question.Id))
            {
                throw new InvalidOperationException($"Id repetido: {question.Id}.");
            }

            if (question.Answerable != (question.Expected.Count > 0)
                || question.Answerable != !string.IsNullOrWhiteSpace(question.ReferenceAnswer))
            {
                throw new InvalidOperationException(
                    $"{question.Id}: pergunta com resposta precisa de referência e páginas; sem resposta, de nenhuma.");
            }

            foreach (var source in question.Expected)
            {
                if (!pages.TryGetValue(source.FileName, out var count) || source.Page < 1 || source.Page > count)
                {
                    throw new InvalidOperationException($"{question.Id}: página inexistente {source.FileName}#{source.Page}.");
                }
            }
        }
    }
}
