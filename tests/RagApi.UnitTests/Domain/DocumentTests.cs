using RagApi.Application.Domain;

namespace RagApi.UnitTests.Domain;

public sealed class DocumentTests
{
    private static readonly string ValidSha = new('a', 64);
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(-3));

    [Fact]
    public void Create_normalizes_valid_input()
    {
        var longName = new string('x', 300) + ".pdf";

        var document = Document.Create($"  {longName}  ", ValidSha.ToUpperInvariant(), pageCount: 3, chunkCount: 5, Now);

        Assert.NotEqual(Guid.Empty, document.Id);
        Assert.Equal(Document.MaxFileNameLength, document.FileName.Length);
        Assert.Equal(ValidSha, document.Sha256);
        Assert.Equal(TimeSpan.Zero, document.CreatedAt.Offset);
    }

    [Theory]
    [InlineData(" ", "valid", 1, 1)]
    [InlineData("a.pdf", "abc", 1, 1)]
    [InlineData("a.pdf", "zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz", 1, 1)]
    [InlineData("a.pdf", "valid", 0, 1)]
    [InlineData("a.pdf", "valid", 1, 0)]
    public void Create_rejects_invalid_input(string fileName, string sha256, int pageCount, int chunkCount)
    {
        var sha = sha256 == "valid" ? ValidSha : sha256;

        Assert.ThrowsAny<ArgumentException>(() => Document.Create(fileName, sha, pageCount, chunkCount, Now));
    }
}
