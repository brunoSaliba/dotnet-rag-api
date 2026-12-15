using System.ComponentModel.DataAnnotations;
using RagApi.Application.Abstractions;

namespace RagApi.Application.Query;

public sealed class RetrievalOptions
{
    public const string SectionName = "Rag:Retrieval";

    /// <summary>Quantos trechos buscar. Só o servidor define (I6).</summary>
    [Range(1, IDocumentRepository.MaxTopK)]
    public int TopK { get; set; } = 5;

    /// <summary>
    /// Score mínimo (1 − distância cosseno, em [−1, 1]) para um trecho ir ao prompt. Heurístico para o
    /// text-embedding-3-small (D18 da FEAT-007): sem trecho acima dele, "não sei" sem chamar o chat (I5).
    /// </summary>
    [Range(0.0, 1.0)]
    public double MinSimilarity { get; set; } = 0.30;

    /// <summary>Tamanho máximo da pergunta bruta, em unidades UTF-16 (I6).</summary>
    [Range(10, 4000)]
    public int MaxQuestionChars { get; set; } = 1000;

    /// <summary>Perguntas simultâneas na API inteira; a seguinte recebe 429 (D19 da FEAT-007).</summary>
    [Range(1, 64)]
    public int MaxConcurrentQuestions { get; set; } = 4;
}
