using RagApi.Application.Ingestion;

namespace RagApi.UnitTests.Ingestion;

public sealed class TextSanitizerTests
{
    [Theory]
    [InlineData("a\0b", "ab")]                       // NUL: o Postgres recusa em text
    [InlineData("a\u0007b\u007Fc\u0085d", "abcd")]   // controles C0, DEL e C1
    [InlineData("linha 1\r\nlinha 2\tfim", "linha 1\r\nlinha 2\tfim")]
    [InlineData("emoji 😀", "emoji 😀")] // par válido é mantido
    public void SanitizeText_removes_controls_and_keeps_tab_and_line_breaks(string input, string expected) =>
        Assert.Equal(expected, TextSanitizer.SanitizeText(input));

    [Fact]
    public void SanitizeText_replaces_lone_surrogates()
    {
        // Montado em código: o xUnit corrompe surrogates isolados ao serializar InlineData.
        Assert.Equal("a\uFFFDb", TextSanitizer.SanitizeText(new string(['a', (char)0xD800, 'b'])));
        Assert.Equal("a\uFFFD", TextSanitizer.SanitizeText(new string(['a', (char)0xDC00])));
    }

    [Theory]
    [InlineData("rel\r\natório.pdf", "relatório.pdf")] // CR/LF no nome: log injection
    [InlineData("  contrato\0.pdf ", "contrato.pdf")]
    [InlineData(" \t\n ", TextSanitizer.DefaultFileName)]
    [InlineData(null, TextSanitizer.DefaultFileName)]
    [InlineData("fatura\u202Efdp.exe", "faturafdp.exe")] // RLO (Cf): exibido como "fatura exe.pdf"
    [InlineData("a\u200Bb\u2028c.pdf", "abc.pdf")] // zero-width (Cf) e separador de linha (Zl)
    public void SanitizeFileName_strips_line_breaks_and_falls_back_when_empty(string? input, string expected) =>
        Assert.Equal(expected, TextSanitizer.SanitizeFileName(input));

    [Fact]
    public void SanitizeFileName_truncates_without_splitting_surrogate_pairs()
    {
        Assert.Equal(255, TextSanitizer.SanitizeFileName(new string('a', 300)).Length);

        // 254 letras + emoji (par de surrogates nas posições 254-255): o par inteiro sai.
        Assert.Equal(new string('a', 254), TextSanitizer.SanitizeFileName(new string('a', 254) + "\U0001F600.pdf"));
    }
}
