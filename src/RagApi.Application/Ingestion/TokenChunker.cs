using System.IO.Compression;
using System.Reflection;
using Microsoft.ML.Tokenizers;

namespace RagApi.Application.Ingestion;

/// <summary>Trecho de uma página. <see cref="TokenCount"/> é a recontagem real do conteúdo.</summary>
public sealed record TextChunk(int PageNumber, int ChunkIndex, string Content, int TokenCount);

/// <summary>
/// Divide o texto de cada página em janelas de tokens com sobreposição, sem atravessar páginas (AC2 do PROJ-000).
/// </summary>
/// <remarks>
/// I15: custo linear. O texto é tokenizado em segmentos de até <see cref="MaxSegmentChars"/> caracteres e a janela
/// guarda só offsets: tokenizar a página inteira de uma vez criaria um objeto por token (milhões, no pior caso), e
/// janelar pelo resto do texto a cada passo é quadrático.
/// I16: o conteúdo é recortado do texto original pelos offsets dos tokens, que caem sempre em caracteres inteiros;
/// decodificar os ids de uma janela que começa no meio de um caractere CJK ou emoji geraria U+FFFD.
/// </remarks>
public sealed class TokenChunker(Tokenizer tokenizer, ChunkingOptions options)
{
    /// <summary>Encoding dos modelos <c>text-embedding-3-*</c> (D11 da FEAT-004).</summary>
    public const string EncodingName = "cl100k_base";

    internal const int MaxSegmentChars = 4096;

    private static readonly char[] SegmentBreaks = [' ', '\n', '\r', '\t'];

    /// <summary>
    /// <c>cl100k_base</c> <b>sem tokens especiais</b>: o texto do PDF é do atacante, e com eles a string
    /// <c>&lt;|endoftext|&gt;</c> contaria 1 token em vez de ~7, subestimando o tamanho real dos chunks. Mesmo
    /// vocabulário e mesmo pre-tokenizer do <c>CreateForEncoding</c> (os testes comparam os ids); o vocabulário vem do
    /// recurso do pacote de dados, cujo nome é fixado pela versão travada no CPM.
    /// </summary>
    public static Tokenizer CreateTokenizer()
    {
        var reference = TiktokenTokenizer.CreateForEncoding(EncodingName);
        var data = Assembly.Load("Microsoft.ML.Tokenizers.Data.Cl100kBase");
        using var resource = data.GetManifestResourceStream("cl100k_base.tiktoken.deflate")
            ?? throw new InvalidOperationException("Vocabulário cl100k_base não encontrado no pacote de dados.");
        using var vocabulary = new DeflateStream(resource, CompressionMode.Decompress);
        return TiktokenTokenizer.Create(vocabulary, reference.PreTokenizer, normalizer: null, specialTokens: null);
    }

    public IReadOnlyList<TextChunk> Chunk(IReadOnlyList<ExtractedPage> pages, CancellationToken cancellationToken)
    {
        var chunks = new List<TextChunk>();
        foreach (var page in pages)
        {
            ChunkPage(page, chunks, cancellationToken);
        }

        return chunks;
    }

    private void ChunkPage(ExtractedPage page, List<TextChunk> chunks, CancellationToken cancellationToken)
    {
        var text = page.Text;
        var size = options.ChunkTokens;
        var step = size - options.OverlapTokens;

        // Janela circular de offsets [início, fim) dos tokens; capacidade = ChunkTokens.
        var starts = new int[size];
        var ends = new int[size];
        var head = 0;
        var count = 0;
        var emittedInPage = false;

        for (var position = 0; position < text.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var length = SegmentLength(text, position);
            foreach (var token in tokenizer.EncodeToTokens(text.AsSpan(position, length), out _))
            {
                var slot = (head + count) % size;
                starts[slot] = position + token.Offset.Start.Value;
                ends[slot] = position + token.Offset.End.Value;
                count++;

                if (count == size)
                {
                    Emit(page.PageNumber, text, starts[head], ends[(head + count - 1) % size], chunks);
                    emittedInPage = true;
                    head = (head + step) % size;
                    count -= step;
                }
            }

            position += length;
        }

        // Cauda: só o que ainda não saiu num chunk anterior (mais que a sobreposição, se a página já emitiu).
        if (count > (emittedInPage ? options.OverlapTokens : 0))
        {
            Emit(page.PageNumber, text, starts[head], ends[(head + count - 1) % size], chunks);
        }
    }

    private void Emit(int pageNumber, string text, int start, int end, List<TextChunk> chunks)
    {
        var content = text[start..end];

        // Janela só de espaços (ex.: uma corrida longa de brancos no meio da página) não vira chunk: Chunk.Create a
        // recusaria e o embedding seria pago por nada. O índice segue contínuo.
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        chunks.Add(new TextChunk(pageNumber, chunks.Count, content, tokenizer.CountTokens(content)));
    }

    /// <summary>
    /// Até <see cref="MaxSegmentChars"/> caracteres, cortando no último branco do segmento (preserva a tokenização das
    /// palavras) e nunca entre as duas metades de um par surrogate.
    /// </summary>
    private static int SegmentLength(string text, int position)
    {
        var remaining = text.Length - position;
        if (remaining <= MaxSegmentChars)
        {
            return remaining;
        }

        var length = MaxSegmentChars;
        var lastBreak = text.LastIndexOfAny(SegmentBreaks, position + length - 1, length - 1);
        if (lastBreak > position)
        {
            // Não separa \r de \n: o par é um token só.
            if (text[lastBreak] == '\n' && text[lastBreak - 1] == '\r' && lastBreak - 1 > position)
            {
                lastBreak--;
            }

            length = lastBreak - position;
        }

        // length > 1: um surrogate isolado (texto não sanitizado) não pode zerar o segmento e travar o laço.
        if (length > 1 && char.IsHighSurrogate(text[position + length - 1]))
        {
            length--;
        }

        return length;
    }
}
