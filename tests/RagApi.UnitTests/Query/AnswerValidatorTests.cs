using RagApi.Application.Abstractions;
using RagApi.Application.Ingestion;
using RagApi.Application.Query;

namespace RagApi.UnitTests.Query;

public sealed class AnswerValidatorTests
{
    private static readonly LabeledChunk[] Chunks =
    [
        new("S1", new ChunkSearchResult(Guid.NewGuid(), Guid.NewGuid(), "a.pdf", 1, 0, "Primeiro trecho.", 0.5)),
        new("S2", new ChunkSearchResult(Guid.NewGuid(), Guid.NewGuid(), "b.pdf", 2, 0, "Segundo trecho.", 0.9)),
    ];

    private static string Output(bool answered, string answer, params string[] citations) =>
        System.Text.Json.JsonSerializer.Serialize(new { answered, answer, citations });

    [Fact]
    public void Valid_answer_keeps_only_known_citations_deduplicated_and_ordered_by_score()
    {
        var result = AnswerValidator.Validate(Output(true, " Resposta. ", "S1", "S9", "S2", "S1", "guid"), Chunks);

        Assert.True(result.Answered);
        Assert.Equal("Resposta.", result.Answer);
        Assert.Equal([Chunks[1].Chunk.DocumentId, Chunks[0].Chunk.DocumentId], result.Sources.Select(s => s.DocumentId));
    }

    [Theory]
    [InlineData("""{"answered":true,"answer":"x","citations":["S9"]}""")]
    [InlineData("""{"answered":true,"answer":"x","citations":[]}""")]
    [InlineData("""{"answered":false,"answer":"x","citations":["S1"]}""")]
    [InlineData("""{"answered":true,"answer":"  ","citations":["S1"]}""")]
    [InlineData("""{"answered":"sim","answer":"x","citations":["S1"]}""")]
    [InlineData("""{"answered":true,"answer":"x"}""")]
    [InlineData("""["S1"]""")]
    [InlineData("""{"answered":true,""")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_outside_the_contract_is_not_answered(string? output)
    {
        Assert.Same(AskResult.NotAnswered, AnswerValidator.Validate(output, Chunks));
    }

    [Fact]
    public void Answer_and_excerpt_are_truncated_without_splitting_surrogate_pairs()
    {
        var content = new string('a', AnswerValidator.MaxExcerptChars - 1) + "😀fim";
        var chunks = new[] { new LabeledChunk("S1", new ChunkSearchResult(Guid.NewGuid(), Guid.NewGuid(), "a.pdf", 1, 0, content, 0.5)) };
        var answer = new string('b', AnswerValidator.MaxAnswerChars - 1) + "😀";

        var result = AnswerValidator.Validate(Output(true, answer, "S1"), chunks);

        Assert.Equal(AnswerValidator.MaxExcerptChars - 1, result.Sources[0].Excerpt.Length);
        Assert.Equal(AnswerValidator.MaxAnswerChars - 1, result.Answer.Length);
        Assert.False(char.IsHighSurrogate(result.Answer[^1]));
        Assert.Equal("ab", TextSanitizer.Truncate("ab😀", 3));
    }
}
