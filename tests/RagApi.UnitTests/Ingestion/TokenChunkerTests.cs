using System.Buffers;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using Microsoft.ML.Tokenizers;
using RagApi.Application.Ingestion;

namespace RagApi.UnitTests.Ingestion;

public sealed class TokenChunkerTests
{
    private static readonly Tokenizer Cl100k = TokenChunker.CreateTokenizer();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TokenChunker Chunker(int size, int overlap, Tokenizer? tokenizer = null) =>
        new(tokenizer ?? Cl100k, new ChunkingOptions { ChunkTokens = size, OverlapTokens = overlap });

    [Fact]
    public void Chunks_respect_the_window_overlap_and_never_cross_pages()
    {
        var page1 = string.Concat(Enumerable.Range(0, 300).Select(i => $"Cláusula {i}: o locatário paga em dia. "));
        var page2 = string.Concat(Enumerable.Range(0, 120).Select(i => $"Anexo {i} com valores. "));

        var chunks = Chunker(100, 20).Chunk([new ExtractedPage(1, page1), new ExtractedPage(2, page2)], Ct);

        Assert.All(chunks, chunk => Assert.InRange(chunk.TokenCount, 1, 100 + 6));
        Assert.All(chunks.Where(c => c.PageNumber == 1), c => Assert.Contains(c.Content, page1, StringComparison.Ordinal));
        Assert.All(chunks.Where(c => c.PageNumber == 2), c => Assert.Contains(c.Content, page2, StringComparison.Ordinal));

        // Sobreposição: o fim de um chunk reaparece no início do seguinte, dentro da mesma página.
        foreach (var (previous, next) in chunks.Zip(chunks.Skip(1)).Where(pair => pair.First.PageNumber == pair.Second.PageNumber))
        {
            var tail = previous.Content[^20..];
            Assert.Contains(tail, next.Content[..Math.Min(next.Content.Length, 200)], StringComparison.Ordinal);
        }

        // Juntos, os chunks de cada página cobrem o texto do início ao fim, sem buracos.
        foreach (var (number, text) in new[] { (1, page1), (2, page2) })
        {
            var covered = 0;
            foreach (var chunk in chunks.Where(c => c.PageNumber == number))
            {
                var start = text.IndexOf(chunk.Content, Math.Max(0, covered - chunk.Content.Length), StringComparison.Ordinal);
                Assert.InRange(start, 0, covered);
                covered = start + chunk.Content.Length;
            }

            Assert.InRange(covered, text.TrimEnd().Length, text.Length);
        }
    }

    [Fact]
    public void Chunks_carry_page_continuous_index_and_real_token_count()
    {
        var pages = Enumerable.Range(1, 3)
            .Select(n => new ExtractedPage(n, string.Concat(Enumerable.Repeat($"Página {n}, texto corrido. ", 60))))
            .ToList();

        var chunks = Chunker(50, 10).Chunk(pages, Ct);

        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(c => c.ChunkIndex));
        Assert.Equal([1, 2, 3], chunks.Select(c => c.PageNumber).Distinct());
        Assert.All(chunks, c => Assert.Equal(Cl100k.CountTokens(c.Content), c.TokenCount));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("   \n\t  ", 0)]
    [InlineData("Uma frase curta.", 1)]
    public void Empty_pages_yield_nothing_and_short_pages_one_chunk(string text, int expected)
    {
        Assert.Equal(expected, Chunker(500, 75).Chunk([new ExtractedPage(1, text)], Ct).Count);
    }

    [Fact]
    public void One_token_windows_without_overlap_rebuild_the_text()
    {
        const string text = "hello world, chunk de um token.";

        var chunks = Chunker(1, 0).Chunk([new ExtractedPage(1, text)], Ct);

        Assert.Equal(Cl100k.CountTokens(text), chunks.Count);
        Assert.Equal(text, string.Concat(chunks.Select(c => c.Content)));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(50, 0)]
    [InlineData(500, 75)]
    public void Recount_stays_within_six_tokens_of_the_window_with_multi_token_characters(int size, int overlap)
    {
        // Hieróglifo, emoji com ZWJ, tailandês e CJK: um caractere vira vários tokens de byte.
        var text = string.Concat(Enumerable.Repeat("𓀀🧑‍🔬กิꙮ漢 ", 3_000));

        var chunks = Chunker(size, overlap).Chunk([new ExtractedPage(1, text)], Ct);

        Assert.All(chunks, c => Assert.InRange(c.TokenCount, 1, size + 6));
    }

    [Fact]
    public void Special_token_strings_in_the_pdf_count_as_plain_text()
    {
        var text = string.Concat(Enumerable.Repeat("<|endoftext|> ", 200));

        var chunks = Chunker(8000, 0).Chunk([new ExtractedPage(1, text)], Ct);

        var single = Assert.Single(chunks);
        Assert.True(single.TokenCount >= 200 * 5, $"Contou {single.TokenCount} tokens: <|endoftext|> virou token especial.");
    }

    [Fact]
    public void Tokenizer_matches_cl100k_base_on_regular_text()
    {
        const string text = "Contrato de locação: o LOCATÁRIO paga R$ 1.234,56 até o dia 05.\r\n漢字 😀 it's done.";

        Assert.Equal(TiktokenTokenizer.CreateForEncoding("cl100k_base").EncodeToIds(text), Cl100k.EncodeToIds(text));
    }

    [Fact]
    public void Whitespace_only_windows_are_dropped_and_index_stays_continuous()
    {
        var chunks = Chunker(50, 10).Chunk([new ExtractedPage(1, "a" + new string(' ', 20_000) + "b")], Ct);

        Assert.NotEmpty(chunks);
        Assert.All(chunks, c => Assert.False(string.IsNullOrWhiteSpace(c.Content)));
        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(c => c.ChunkIndex));
    }

    [Theory]
    [InlineData(500, 75, true)]
    [InlineData(8000, 4000, true)]
    [InlineData(500, 500, false)]
    [InlineData(8000, 7999, false)]
    [InlineData(500, 251, false)]
    [InlineData(0, 0, false)]
    [InlineData(99, 0, false)]
    [InlineData(8001, 75, false)]
    [InlineData(500, -1, false)]
    public void Chunking_options_are_validated(int size, int overlap, bool valid)
    {
        var options = new ChunkingOptions { ChunkTokens = size, OverlapTokens = overlap };
        Assert.Equal(valid, Validator.TryValidateObject(options, new ValidationContext(options), [], validateAllProperties: true));
    }

    [Fact]
    public void Max_extracted_chars_is_capped_at_five_million()
    {
        var options = new UploadOptions { MaxExtractedChars = 5_000_001 };
        Assert.False(Validator.TryValidateObject(options, new ValidationContext(options), [], validateAllProperties: true));
    }

    [Fact]
    public void Chunking_is_cancellable()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => Chunker(500, 75).Chunk([new ExtractedPage(1, "texto qualquer")], cancelled.Token));
    }

    public static TheoryData<string> PathologicalTexts() => new()
    {
        "letras",
        "cjk",
        "emoji",
        "espacos",
    };

    [Theory]
    [MemberData(nameof(PathologicalTexts))]
    public void Pathological_two_million_chars_chunk_in_linear_time_and_bounded_segments(string kind)
    {
        var text = kind switch
        {
            "letras" => new string('a', 2_000_000),
            "cjk" => new string('漢', 2_000_000),
            "emoji" => string.Concat(Enumerable.Repeat("😀", 1_000_000)),
            _ => "a" + new string(' ', 2_000_000) + "b",
        };
        var recording = new RecordingTokenizer(Cl100k);
        var stopwatch = Stopwatch.StartNew();

        var chunks = Chunker(500, 75, recording).Chunk([new ExtractedPage(1, text)], Ct);

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"Demorou {stopwatch.Elapsed}.");
        Assert.InRange(recording.LongestEncodeInput, 1, 4096);
        Assert.EndsWith(chunks[^1].Content, text.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void Chunks_never_split_surrogate_pairs()
    {
        var text = string.Concat(Enumerable.Repeat("Ação 漢字 😀👍🏽 fim. ", 2_000));

        var chunks = Chunker(7, 3).Chunk([new ExtractedPage(1, text)], Ct);

        Assert.All(chunks, c =>
        {
            Assert.Contains(c.Content, text, StringComparison.Ordinal);
            Assert.DoesNotContain('\uFFFD', c.Content);
            Assert.False(char.IsLowSurrogate(c.Content[0]), "Chunk começa com low surrogate.");
            Assert.False(char.IsHighSurrogate(c.Content[^1]), "Chunk termina com high surrogate.");
        });
    }

    /// <summary>Delegador que registra o maior trecho passado a <c>EncodeToTokens</c> (parte de memória do I15).</summary>
    private sealed class RecordingTokenizer(Tokenizer inner) : Tokenizer
    {
        public int LongestEncodeInput { get; private set; }

        protected override EncodeResults<EncodedToken> EncodeToTokens(string? text, ReadOnlySpan<char> textSpan, EncodeSettings settings)
        {
            var span = text is null ? textSpan : text.AsSpan();
            LongestEncodeInput = Math.Max(LongestEncodeInput, span.Length);
            var tokens = inner.EncodeToTokens(span, out var normalized, settings.ConsiderPreTokenization, settings.ConsiderNormalization);
            return new EncodeResults<EncodedToken> { Tokens = tokens, NormalizedText = normalized, CharsConsumed = span.Length };
        }

        protected override int CountTokens(string? text, ReadOnlySpan<char> textSpan, EncodeSettings settings) =>
            inner.CountTokens(text is null ? textSpan : text.AsSpan(), settings.ConsiderPreTokenization, settings.ConsiderNormalization);

        public override OperationStatus Decode(IEnumerable<int> ids, Span<char> destination, out int idsConsumed, out int charsWritten) =>
            inner.Decode(ids, destination, out idsConsumed, out charsWritten);
    }
}
