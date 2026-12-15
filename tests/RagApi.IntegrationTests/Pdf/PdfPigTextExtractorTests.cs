using RagApi.Application.Ingestion;
using RagApi.Infrastructure.Pdf;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests.Pdf;

/// <summary>
/// O extrator direto, sem HTTP: aqui dá para conferir o motivo exato da rejeição
/// (pelo endpoint, malformado e cifrado são ambos 400).
/// </summary>
public sealed class PdfPigTextExtractorTests
{
    private static readonly PdfExtractionLimits Limits = new(MaxPages: 100, MaxExtractedChars: 2_000_000);

    [Fact]
    public void Extracts_text_per_page_numbered_from_one()
    {
        var pdf = TestPdfs.Build("primeira pagina", "", "terceira pagina");

        var result = new PdfPigTextExtractor().Extract(pdf, Limits);

        Assert.Equal([1, 2, 3], result.Pages.Select(p => p.PageNumber));
        Assert.Contains("primeira pagina", result.Pages[0].Text, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(result.Pages[1].Text));
    }

    [Fact]
    public void Encrypted_pdf_is_rejected_as_encrypted()
    {
        var ex = Assert.Throws<PdfRejectedException>(() => new PdfPigTextExtractor().Extract(TestPdfs.Encrypted, Limits));

        Assert.Equal(PdfRejectionReason.Encrypted, ex.Reason);
    }

    [Fact]
    public void Broken_pdf_is_rejected_as_malformed_without_parser_message()
    {
        var ex = Assert.Throws<PdfRejectedException>(() => new PdfPigTextExtractor().Extract(TestPdfs.Malformed(), Limits));

        Assert.Equal(PdfRejectionReason.Malformed, ex.Reason);
        Assert.Null(ex.InnerException);
    }

    [Fact]
    public void Flate_stream_above_budget_is_rejected_before_full_decode()
    {
        // 2 MB descomprimidos contra um orçamento de 64 KB.
        var ex = Assert.Throws<PdfRejectedException>(
            () => new PdfPigTextExtractor(maxDecodedBytes: 64 * 1024).Extract(TestPdfs.DecompressionBomb, Limits));

        Assert.Equal(PdfRejectionReason.DecompressionLimit, ex.Reason);

        // Com o orçamento padrão (32 MB) o mesmo arquivo passa: o limite é o que barra, não um defeito do fixture.
        var result = new PdfPigTextExtractor().Extract(TestPdfs.DecompressionBomb, Limits);
        Assert.Single(result.Pages);
    }

    [Fact]
    public void Budget_is_per_document_so_repeating_a_stream_does_not_bypass_it()
    {
        const long Budget = 5L * 1024 * 1024;

        // Um stream de 2 MB cabe em 5 MB; referenciado 3 vezes (6 MB), não.
        Assert.Single(new PdfPigTextExtractor(Budget).Extract(TestPdfs.DecompressionBomb, Limits).Pages);
        var ex = Assert.Throws<PdfRejectedException>(() => new PdfPigTextExtractor(Budget).Extract(TestPdfs.RepeatedStream, Limits));

        Assert.Equal(PdfRejectionReason.DecompressionLimit, ex.Reason);
    }

    [Fact]
    public void Images_with_refused_filters_do_not_block_text_extraction()
    {
        // Os filtros de imagem também são recusados; o PdfPig não decodifica imagens ao extrair texto.
        var result = new PdfPigTextExtractor().Extract(TestPdfs.TextWithImages, Limits);

        Assert.Contains("Relatorio com imagem", result.Pages[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Repeated_raw_content_stream_counts_against_the_budget()
    {
        // 10 x 4 KB sem filtro: o provider nem é chamado; quem cobra é a varredura estrutural.
        Assert.Single(new PdfPigTextExtractor().Extract(TestPdfs.RawStreamRepeated, Limits).Pages);
        var ex = Assert.Throws<PdfRejectedException>(
            () => new PdfPigTextExtractor(maxDecodedBytes: 20 * 1024).Extract(TestPdfs.RawStreamRepeated, Limits));

        Assert.Equal(PdfRejectionReason.DecompressionLimit, ex.Reason);
    }

    public static TheoryData<string> FanOutVariants => ["own-resources", "page-resources", "inherited-from-pages"];

    [Theory]
    [MemberData(nameof(FanOutVariants))]
    public void Form_fan_out_is_resolved_like_pdfpig_resource_stack(string variant)
    {
        // Os nomes dos forms ficam no próprio form, só na página ou só no /Pages raiz: o PdfPig acha nos três.
        var pdf = variant switch
        {
            "own-resources" => TestPdfs.FormFanOut,
            "page-resources" => TestPdfs.FormFanOutViaPageResources,
            _ => TestPdfs.FormFanOutInheritedFromPages,
        };

        Assert.Single(new PdfPigTextExtractor().Extract(pdf, Limits).Pages);
        var ex = Assert.Throws<PdfRejectedException>(() => new PdfPigTextExtractor(maxDecodedBytes: 512 * 1024).Extract(pdf, Limits));

        Assert.Equal(PdfRejectionReason.DecompressionLimit, ex.Reason);
    }

    [Fact]
    public void Forms_too_deep_or_cyclic_are_rejected()
    {
        // Sem a varredura, o ciclo pelos recursos da página seria recursão infinita no PdfPig (StackOverflow).
        foreach (var pdf in new[] { TestPdfs.FormsTooDeep, TestPdfs.FormCycle, TestPdfs.FormCycleViaPageResources })
        {
            var ex = Assert.Throws<PdfRejectedException>(() => new PdfPigTextExtractor().Extract(pdf, Limits));
            Assert.Equal(PdfRejectionReason.DecompressionLimit, ex.Reason);
        }
    }

    [Fact]
    public void Type3_char_procs_count_against_the_budget()
    {
        // 256 glyphs x ~4 KB cru = ~1 MB por página.
        var ex = Assert.Throws<PdfRejectedException>(
            () => new PdfPigTextExtractor(maxDecodedBytes: 512 * 1024).Extract(TestPdfs.Type3RepeatedCharProcs, Limits));

        Assert.Equal(PdfRejectionReason.DecompressionLimit, ex.Reason);
        Assert.Single(new PdfPigTextExtractor().Extract(TestPdfs.Type3RepeatedCharProcs, Limits).Pages);
    }

    [Fact]
    public void Filters_without_expansion_bound_are_refused()
    {
        var ex = Assert.Throws<PdfRejectedException>(() => new PdfPigTextExtractor().Extract(TestPdfs.LzwStream, Limits));

        Assert.Equal(PdfRejectionReason.UnsupportedEncoding, ex.Reason);
    }
}
