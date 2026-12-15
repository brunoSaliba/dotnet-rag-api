using System.Security.Cryptography;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace RagApi.Evaluation;

/// <summary>
/// Gera o PDF de um documento do dataset: uma página por item, texto quebrado em linhas. As fontes Standard14 do PdfPig
/// não têm acentos; usa uma TrueType do sistema (nenhum binário de fonte no repositório). Com <c>--export-pdfs</c>, o PDF vai para a
/// carga de demonstração; a API guarda só os chunks de texto, não o arquivo.
/// </summary>
internal static class DatasetPdfBuilder
{
    private const int CharsPerLine = 90;
    private const double FontSize = 11;
    private const double LineHeight = 15;

    private static readonly string[] CandidateFonts =
    [
        @"C:\Windows\Fonts\arial.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        "/usr/share/fonts/dejavu/DejaVuSans.ttf",
        "/System/Library/Fonts/Supplemental/Arial.ttf",
    ];

    public static string? FindFont(string? configured) =>
        configured is { Length: > 0 } ? (File.Exists(configured) ? configured : null) : CandidateFonts.FirstOrDefault(File.Exists);

    public static byte[] Build(IReadOnlyList<string> pages, string fontPath)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddTrueTypeFont(File.ReadAllBytes(fontPath));

        foreach (var text in pages)
        {
            var page = builder.AddPage(PageSize.A4);
            var y = 790.0;
            foreach (var line in Wrap(text))
            {
                page.AddText(line, FontSize, new PdfPoint(40, y), font);
                y -= LineHeight;
            }
        }

        return WithDeterministicId(builder.Build(), pages);
    }

    /// <summary>
    /// O PdfPig grava um GUID aleatório no <c>/ID</c> do trailer, e cada exportação teria um SHA-256 diferente; a API deduplica
    /// por hash, então um reenvio viraria documento duplicado (FEAT-013). Troca o ID por um derivado do texto, com o mesmo
    /// tamanho, sem deslocar a tabela xref.
    /// </summary>
    private static byte[] WithDeterministicId(byte[] pdf, IReadOnlyList<string> pages)
    {
        var marker = Encoding.ASCII.GetBytes("/ID [ <");
        var start = pdf.AsSpan().LastIndexOf(marker);
        const int HexLength = 32;
        if (start < 0 || start + marker.Length + (2 * HexLength) + 2 > pdf.Length)
        {
            throw new InvalidOperationException("Trailer do PDF sem /ID no formato esperado: o PdfPig mudou de formato?");
        }

        var id = Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\f', pages))), 0, HexLength / 2));
        var first = start + marker.Length;
        var second = first + HexLength + 2; // pula o '>' e o '<' entre os dois IDs
        if (pdf[first + HexLength] != (byte)'>' || pdf[second - 1] != (byte)'<' || pdf[second + HexLength] != (byte)'>')
        {
            throw new InvalidOperationException("Trailer do PDF sem /ID no formato esperado: o PdfPig mudou de formato?");
        }

        id.CopyTo(pdf, first);
        id.CopyTo(pdf, second);
        return pdf;
    }

    private static IEnumerable<string> Wrap(string text)
    {
        var line = new List<string>();
        var length = 0;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (length + word.Length + 1 > CharsPerLine && line.Count > 0)
            {
                yield return string.Join(' ', line);
                line.Clear();
                length = 0;
            }

            line.Add(word);
            length += word.Length + 1;
        }

        if (line.Count > 0)
        {
            yield return string.Join(' ', line);
        }
    }
}
