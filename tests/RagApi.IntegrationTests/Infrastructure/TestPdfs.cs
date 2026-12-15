using System.Globalization;
using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace RagApi.IntegrationTests.Infrastructure;

/// <summary>PDFs de teste gerados em código (sem binários no repositório).</summary>
internal static class TestPdfs
{
    /// <summary>
    /// Um PDF com uma página por texto informado; texto vazio gera página em branco. Título aleatório: cada
    /// chamada gera um hash novo (o banco da collection é compartilhado e duplicados viram 409).
    /// </summary>
    public static byte[] Build(params string[] pageTexts)
    {
        var builder = new PdfDocumentBuilder();
        builder.DocumentInformation.Title = Guid.NewGuid().ToString();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);

        foreach (var text in pageTexts)
        {
            var page = builder.AddPage(PageSize.A4);
            if (text.Length > 0)
            {
                page.AddText(text, 12, new PdfPoint(25, 700), font);
            }
        }

        return builder.Build();
    }

    /// <summary>Texto único por chamada: o banco é compartilhado e o hash do PDF precisa ser único.</summary>
    public static byte[] Unique(string prefix = "Contrato de teste") => Build($"{prefix} {Guid.NewGuid()}");

    /// <summary>
    /// Cadeia de <paramref name="depth"/> forms distintos, cada um chamando o próximo com <c>/F %c\nDo</c>. O
    /// comentário entre operando e operador escapa da contagem do <c>PdfStructureGuard</c>, e o PdfPig recursa
    /// uma vez por nível até estourar a pilha (StackOverflow, que não pode ser capturado). Sem ciclo: o PdfPig
    /// detecta auto-chamada.
    /// </summary>
    public static byte[] FormChainWithComments(int depth)
    {
        const string Call = "/F %c\nDo";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /F 5 0 R >> >> /Contents 4 0 R >>",
            Stream(string.Empty, Call),
        };

        for (var i = 0; i < depth; i++)
        {
            var last = i == depth - 1;
            var resources = last ? string.Empty : $"/Resources << /XObject << /F {6 + i} 0 R >> >>";
            objects.Add(Stream($"/Type /XObject /Subtype /Form /BBox [0 0 200 200] {resources}", last ? "BT ET" : Call));
        }

        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>(objects.Count);
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());

        static string Stream(string dictionary, string data) =>
            $"<< {dictionary} /Length {data.Length} >>\nstream\n{data}\nendstream";
    }

    /// <summary>Começa com <c>%PDF-</c> (passa nos magic bytes), mas não é um PDF.</summary>
    public static byte[] Malformed(string content = "não é um PDF de verdade") =>
        Encoding.UTF8.GetBytes($"%PDF-1.7\n{content}\n%%EOF");

    /// <summary>Gerado com pypdf 5.1 (RC4-128, senha de usuário vazia, senha de dono definida): abre sem senha, mas é cifrado.</summary>
    public static byte[] Encrypted => Convert.FromBase64String(EncryptedBase64);

    /// <summary>Gerado com pypdf 5.1: content stream Flate com 2 MB de espaços, comprimido para poucos KB.</summary>
    public static byte[] DecompressionBomb => Convert.FromBase64String(DecompressionBombBase64);

    /// <summary>Gerado com pypdf 5.1: o stream da bomba referenciado 3 vezes no /Contents da mesma página (6 MB decodificados).</summary>
    public static byte[] RepeatedStream => Convert.FromBase64String(RepeatedStreamBase64);

    /// <summary>Gerado com pypdf 5.1: content stream com /Filter /LZWDecode.</summary>
    public static byte[] LzwStream => Convert.FromBase64String(LzwStreamBase64);

    /// <summary>
    /// Gerado com PyMuPDF 1.24 + pypdf 5.1: texto, um JPEG (XObject /DCTDecode) e uma imagem inline /RL.
    /// Os dois filtros são recusados pelo orçamento; a extração de texto não pode decodificá-los.
    /// </summary>
    public static byte[] TextWithImages => Convert.FromBase64String(TextWithImagesBase64);

    /// <summary>Gerados com pypdf 5.1 (varredura estrutural): stream cru de 4 KB referenciado 10 vezes no /Contents.</summary>
    public static byte[] RawStreamRepeated => Convert.FromBase64String(RawStreamRepeatedBase64);

    /// <summary>Página chama X1 10x, X1 chama X2 10x, X2 chama X3 10x; X3 é cru (~1 KB): ~1 MB processado.</summary>
    public static byte[] FormFanOut => Convert.FromBase64String(FormFanOutBase64);

    /// <summary>Quatro níveis de Form XObjects aninhados.</summary>
    public static byte[] FormsTooDeep => Convert.FromBase64String(FormsTooDeepBase64);

    /// <summary>Form XObject que chama a si mesmo.</summary>
    public static byte[] FormCycle => Convert.FromBase64String(FormCycleBase64);

    /// <summary>Fan-out 10×10×10 com forms de /Resources vazio: os nomes só existem nos recursos da página.</summary>
    public static byte[] FormFanOutViaPageResources => Convert.FromBase64String(FormFanOutViaPageResourcesBase64);

    /// <summary>Form de /Resources vazio que chama a si mesmo pelo nome definido na página.</summary>
    public static byte[] FormCycleViaPageResources => Convert.FromBase64String(FormCycleViaPageResourcesBase64);

    /// <summary>Fan-out 10×10×10 em que a página (/Resources sem /XObject) herda os forms do /Pages raiz.</summary>
    public static byte[] FormFanOutInheritedFromPages => Convert.FromBase64String(FormFanOutInheritedFromPagesBase64);

    /// <summary>Fonte Type3 com 256 CharProcs apontando para o mesmo stream cru de ~4 KB (~1 MB por página).</summary>
    public static byte[] Type3RepeatedCharProcs => Convert.FromBase64String(Type3RepeatedCharProcsBase64);

    private const string FormFanOutViaPageResourcesBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA3IDAgUiBdCj4+CmVuZG9iagozIDAgb2JqCjw8Ci9UeXBlIC9DYXRhbG9nCi9QYWdlcyAyIDAg" +
        "Ugo+PgplbmRvYmoKNCAwIG9iago8PAovVHlwZSAvWE9iamVjdAovU3VidHlwZSAvRm9ybQovQkJveCBbIDAuMCAwLjAgMTAgMTAg" +
        "XQovUmVzb3VyY2VzIDw8Cj4+Ci9MZW5ndGggMTAyMAo+PgpzdHJlYW0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAw" +
        "IG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0K" +
        "MCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAw" +
        "IG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0K" +
        "MCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAw" +
        "IG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0K" +
        "MCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAw" +
        "IG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0K" +
        "MCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAw" +
        "IG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0K" +
        "MCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAw" +
        "IG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0K" +
        "MCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAw" +
        "IG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0KMCAwIG0K" +
        "MCAwIG0KMCAwIG0KCmVuZHN0cmVhbQplbmRvYmoKNSAwIG9iago8PAovVHlwZSAvWE9iamVjdAovU3VidHlwZSAvRm9ybQovQkJv" +
        "eCBbIDAuMCAwLjAgMTAgMTAgXQovUmVzb3VyY2VzIDw8Cj4+Ci9MZW5ndGggNzAKPj4Kc3RyZWFtCi9YMyBEbwovWDMgRG8KL1gz" +
        "IERvCi9YMyBEbwovWDMgRG8KL1gzIERvCi9YMyBEbwovWDMgRG8KL1gzIERvCi9YMyBEbwoKZW5kc3RyZWFtCmVuZG9iago2IDAg" +
        "b2JqCjw8Ci9UeXBlIC9YT2JqZWN0Ci9TdWJ0eXBlIC9Gb3JtCi9CQm94IFsgMC4wIDAuMCAxMCAxMCBdCi9SZXNvdXJjZXMgPDwK" +
        "Pj4KL0xlbmd0aCA3MAo+PgpzdHJlYW0KL1gyIERvCi9YMiBEbwovWDIgRG8KL1gyIERvCi9YMiBEbwovWDIgRG8KL1gyIERvCi9Y" +
        "MiBEbwovWDIgRG8KL1gyIERvCgplbmRzdHJlYW0KZW5kb2JqCjcgMCBvYmoKPDwKL1R5cGUgL1BhZ2UKL1Jlc291cmNlcyA8PAov" +
        "WE9iamVjdCA8PAovWDEgNiAwIFIKL1gyIDUgMCBSCi9YMyA0IDAgUgo+Pgo+PgovTWVkaWFCb3ggWyAwLjAgMC4wIDIwMCAyMDAg" +
        "XQovUGFyZW50IDIgMCBSCi9Db250ZW50cyA4IDAgUgo+PgplbmRvYmoKOCAwIG9iago8PAovTGVuZ3RoIDcwCj4+CnN0cmVhbQov" +
        "WDEgRG8KL1gxIERvCi9YMSBEbwovWDEgRG8KL1gxIERvCi9YMSBEbwovWDEgRG8KL1gxIERvCi9YMSBEbwovWDEgRG8KCmVuZHN0" +
        "cmVhbQplbmRvYmoKeHJlZgowIDkKMDAwMDAwMDAwMCA2NTUzNSBmIAowMDAwMDAwMDE1IDAwMDAwIG4gCjAwMDAwMDAwNTQgMDAw" +
        "MDAgbiAKMDAwMDAwMDExMyAwMDAwMCBuIAowMDAwMDAwMTYyIDAwMDAwIG4gCjAwMDAwMDEzMDUgMDAwMDAgbiAKMDAwMDAwMTQ5" +
        "NiAwMDAwMCBuIAowMDAwMDAxNjg3IDAwMDAwIG4gCjAwMDAwMDE4NDIgMDAwMDAgbiAKdHJhaWxlcgo8PAovU2l6ZSA5Ci9Sb290" +
        "IDMgMCBSCi9JbmZvIDEgMCBSCj4+CnN0YXJ0eHJlZgoxOTYyCiUlRU9GCg==";

    private const string FormCycleViaPageResourcesBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA1IDAgUiBdCj4+CmVuZG9iagozIDAgb2JqCjw8Ci9UeXBlIC9DYXRhbG9nCi9QYWdlcyAyIDAg" +
        "Ugo+PgplbmRvYmoKNCAwIG9iago8PAovVHlwZSAvWE9iamVjdAovU3VidHlwZSAvRm9ybQovQkJveCBbIDAuMCAwLjAgMTAgMTAg" +
        "XQovUmVzb3VyY2VzIDw8Cj4+Ci9MZW5ndGggNgo+PgpzdHJlYW0KL01lIERvCmVuZHN0cmVhbQplbmRvYmoKNSAwIG9iago8PAov" +
        "VHlwZSAvUGFnZQovUmVzb3VyY2VzIDw8Ci9YT2JqZWN0IDw8Ci9NZSA0IDAgUgo+Pgo+PgovTWVkaWFCb3ggWyAwLjAgMC4wIDIw" +
        "MCAyMDAgXQovUGFyZW50IDIgMCBSCi9Db250ZW50cyA2IDAgUgo+PgplbmRvYmoKNiAwIG9iago8PAovTGVuZ3RoIDYKPj4Kc3Ry" +
        "ZWFtCi9NZSBEbwplbmRzdHJlYW0KZW5kb2JqCnhyZWYKMCA3CjAwMDAwMDAwMDAgNjU1MzUgZiAKMDAwMDAwMDAxNSAwMDAwMCBu" +
        "IAowMDAwMDAwMDU0IDAwMDAwIG4gCjAwMDAwMDAxMTMgMDAwMDAgbiAKMDAwMDAwMDE2MiAwMDAwMCBuIAowMDAwMDAwMjg4IDAw" +
        "MDAwIG4gCjAwMDAwMDA0MjMgMDAwMDAgbiAKdHJhaWxlcgo8PAovU2l6ZSA3Ci9Sb290IDMgMCBSCi9JbmZvIDEgMCBSCj4+CnN0" +
        "YXJ0eHJlZgo0NzgKJSVFT0YK";

    private const string FormFanOutInheritedFromPagesBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA3IDAgUiBdCi9SZXNvdXJjZXMgPDwKL1hPYmplY3QgPDwKL1gxIDYgMCBSCi9YMiA1IDAgUgov" +
        "WDMgNCAwIFIKPj4KPj4KPj4KZW5kb2JqCjMgMCBvYmoKPDwKL1R5cGUgL0NhdGFsb2cKL1BhZ2VzIDIgMCBSCj4+CmVuZG9iago0" +
        "IDAgb2JqCjw8Ci9UeXBlIC9YT2JqZWN0Ci9TdWJ0eXBlIC9Gb3JtCi9CQm94IFsgMC4wIDAuMCAxMCAxMCBdCi9SZXNvdXJjZXMg" +
        "PDwKPj4KL0xlbmd0aCAxMDIwCj4+CnN0cmVhbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAg" +
        "bQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQow" +
        "IDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAg" +
        "bQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQow" +
        "IDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAg" +
        "bQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQow" +
        "IDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAg" +
        "bQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQow" +
        "IDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAg" +
        "bQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQow" +
        "IDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAg" +
        "bQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQow" +
        "IDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAg" +
        "bQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQowIDAgbQoK" +
        "ZW5kc3RyZWFtCmVuZG9iago1IDAgb2JqCjw8Ci9UeXBlIC9YT2JqZWN0Ci9TdWJ0eXBlIC9Gb3JtCi9CQm94IFsgMC4wIDAuMCAx" +
        "MCAxMCBdCi9SZXNvdXJjZXMgPDwKPj4KL0xlbmd0aCA3MAo+PgpzdHJlYW0KL1gzIERvCi9YMyBEbwovWDMgRG8KL1gzIERvCi9Y" +
        "MyBEbwovWDMgRG8KL1gzIERvCi9YMyBEbwovWDMgRG8KL1gzIERvCgplbmRzdHJlYW0KZW5kb2JqCjYgMCBvYmoKPDwKL1R5cGUg" +
        "L1hPYmplY3QKL1N1YnR5cGUgL0Zvcm0KL0JCb3ggWyAwLjAgMC4wIDEwIDEwIF0KL1Jlc291cmNlcyA8PAo+PgovTGVuZ3RoIDcw" +
        "Cj4+CnN0cmVhbQovWDIgRG8KL1gyIERvCi9YMiBEbwovWDIgRG8KL1gyIERvCi9YMiBEbwovWDIgRG8KL1gyIERvCi9YMiBEbwov" +
        "WDIgRG8KCmVuZHN0cmVhbQplbmRvYmoKNyAwIG9iago8PAovVHlwZSAvUGFnZQovUmVzb3VyY2VzIDw8Cj4+Ci9NZWRpYUJveCBb" +
        "IDAuMCAwLjAgMjAwIDIwMCBdCi9QYXJlbnQgMiAwIFIKL0NvbnRlbnRzIDggMCBSCj4+CmVuZG9iago4IDAgb2JqCjw8Ci9MZW5n" +
        "dGggNzAKPj4Kc3RyZWFtCi9YMSBEbwovWDEgRG8KL1gxIERvCi9YMSBEbwovWDEgRG8KL1gxIERvCi9YMSBEbwovWDEgRG8KL1gx" +
        "IERvCi9YMSBEbwoKZW5kc3RyZWFtCmVuZG9iagp4cmVmCjAgOQowMDAwMDAwMDAwIDY1NTM1IGYgCjAwMDAwMDAwMTUgMDAwMDAg" +
        "biAKMDAwMDAwMDA1NCAwMDAwMCBuIAowMDAwMDAwMTc1IDAwMDAwIG4gCjAwMDAwMDAyMjQgMDAwMDAgbiAKMDAwMDAwMTM2NyAw" +
        "MDAwMCBuIAowMDAwMDAxNTU4IDAwMDAwIG4gCjAwMDAwMDE3NDkgMDAwMDAgbiAKMDAwMDAwMTg1OSAwMDAwMCBuIAp0cmFpbGVy" +
        "Cjw8Ci9TaXplIDkKL1Jvb3QgMyAwIFIKL0luZm8gMSAwIFIKPj4Kc3RhcnR4cmVmCjE5NzkKJSVFT0YK";

    private const string Type3RepeatedCharProcsBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA2IDAgUiBdCj4+CmVuZG9iagozIDAgb2JqCjw8Ci9UeXBlIC9DYXRhbG9nCi9QYWdlcyAyIDAg" +
        "Ugo+PgplbmRvYmoKNCAwIG9iago8PAovTGVuZ3RoIDQyMDAKPj4Kc3RyZWFtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCgplbmRzdHJlYW0KZW5kb2JqCjUgMCBvYmoKPDwK" +
        "L1R5cGUgL0ZvbnQKL1N1YnR5cGUgL1R5cGUzCi9Gb250QkJveCBbIDAgMCAwIDAgXQovRm9udE1hdHJpeCBbIDAuMDAxIDAuMCAw" +
        "LjAgMC4wMDEgMC4wIDAuMCBdCi9DaGFyUHJvY3MgPDwKL2cwIDQgMCBSCi9nMSA0IDAgUgovZzIgNCAwIFIKL2czIDQgMCBSCi9n" +
        "NCA0IDAgUgovZzUgNCAwIFIKL2c2IDQgMCBSCi9nNyA0IDAgUgovZzggNCAwIFIKL2c5IDQgMCBSCi9nMTAgNCAwIFIKL2cxMSA0" +
        "IDAgUgovZzEyIDQgMCBSCi9nMTMgNCAwIFIKL2cxNCA0IDAgUgovZzE1IDQgMCBSCi9nMTYgNCAwIFIKL2cxNyA0IDAgUgovZzE4" +
        "IDQgMCBSCi9nMTkgNCAwIFIKL2cyMCA0IDAgUgovZzIxIDQgMCBSCi9nMjIgNCAwIFIKL2cyMyA0IDAgUgovZzI0IDQgMCBSCi9n" +
        "MjUgNCAwIFIKL2cyNiA0IDAgUgovZzI3IDQgMCBSCi9nMjggNCAwIFIKL2cyOSA0IDAgUgovZzMwIDQgMCBSCi9nMzEgNCAwIFIK" +
        "L2czMiA0IDAgUgovZzMzIDQgMCBSCi9nMzQgNCAwIFIKL2czNSA0IDAgUgovZzM2IDQgMCBSCi9nMzcgNCAwIFIKL2czOCA0IDAg" +
        "UgovZzM5IDQgMCBSCi9nNDAgNCAwIFIKL2c0MSA0IDAgUgovZzQyIDQgMCBSCi9nNDMgNCAwIFIKL2c0NCA0IDAgUgovZzQ1IDQg" +
        "MCBSCi9nNDYgNCAwIFIKL2c0NyA0IDAgUgovZzQ4IDQgMCBSCi9nNDkgNCAwIFIKL2c1MCA0IDAgUgovZzUxIDQgMCBSCi9nNTIg" +
        "NCAwIFIKL2c1MyA0IDAgUgovZzU0IDQgMCBSCi9nNTUgNCAwIFIKL2c1NiA0IDAgUgovZzU3IDQgMCBSCi9nNTggNCAwIFIKL2c1" +
        "OSA0IDAgUgovZzYwIDQgMCBSCi9nNjEgNCAwIFIKL2c2MiA0IDAgUgovZzYzIDQgMCBSCi9nNjQgNCAwIFIKL2c2NSA0IDAgUgov" +
        "ZzY2IDQgMCBSCi9nNjcgNCAwIFIKL2c2OCA0IDAgUgovZzY5IDQgMCBSCi9nNzAgNCAwIFIKL2c3MSA0IDAgUgovZzcyIDQgMCBS" +
        "Ci9nNzMgNCAwIFIKL2c3NCA0IDAgUgovZzc1IDQgMCBSCi9nNzYgNCAwIFIKL2c3NyA0IDAgUgovZzc4IDQgMCBSCi9nNzkgNCAw" +
        "IFIKL2c4MCA0IDAgUgovZzgxIDQgMCBSCi9nODIgNCAwIFIKL2c4MyA0IDAgUgovZzg0IDQgMCBSCi9nODUgNCAwIFIKL2c4NiA0" +
        "IDAgUgovZzg3IDQgMCBSCi9nODggNCAwIFIKL2c4OSA0IDAgUgovZzkwIDQgMCBSCi9nOTEgNCAwIFIKL2c5MiA0IDAgUgovZzkz" +
        "IDQgMCBSCi9nOTQgNCAwIFIKL2c5NSA0IDAgUgovZzk2IDQgMCBSCi9nOTcgNCAwIFIKL2c5OCA0IDAgUgovZzk5IDQgMCBSCi9n" +
        "MTAwIDQgMCBSCi9nMTAxIDQgMCBSCi9nMTAyIDQgMCBSCi9nMTAzIDQgMCBSCi9nMTA0IDQgMCBSCi9nMTA1IDQgMCBSCi9nMTA2" +
        "IDQgMCBSCi9nMTA3IDQgMCBSCi9nMTA4IDQgMCBSCi9nMTA5IDQgMCBSCi9nMTEwIDQgMCBSCi9nMTExIDQgMCBSCi9nMTEyIDQg" +
        "MCBSCi9nMTEzIDQgMCBSCi9nMTE0IDQgMCBSCi9nMTE1IDQgMCBSCi9nMTE2IDQgMCBSCi9nMTE3IDQgMCBSCi9nMTE4IDQgMCBS" +
        "Ci9nMTE5IDQgMCBSCi9nMTIwIDQgMCBSCi9nMTIxIDQgMCBSCi9nMTIyIDQgMCBSCi9nMTIzIDQgMCBSCi9nMTI0IDQgMCBSCi9n" +
        "MTI1IDQgMCBSCi9nMTI2IDQgMCBSCi9nMTI3IDQgMCBSCi9nMTI4IDQgMCBSCi9nMTI5IDQgMCBSCi9nMTMwIDQgMCBSCi9nMTMx" +
        "IDQgMCBSCi9nMTMyIDQgMCBSCi9nMTMzIDQgMCBSCi9nMTM0IDQgMCBSCi9nMTM1IDQgMCBSCi9nMTM2IDQgMCBSCi9nMTM3IDQg" +
        "MCBSCi9nMTM4IDQgMCBSCi9nMTM5IDQgMCBSCi9nMTQwIDQgMCBSCi9nMTQxIDQgMCBSCi9nMTQyIDQgMCBSCi9nMTQzIDQgMCBS" +
        "Ci9nMTQ0IDQgMCBSCi9nMTQ1IDQgMCBSCi9nMTQ2IDQgMCBSCi9nMTQ3IDQgMCBSCi9nMTQ4IDQgMCBSCi9nMTQ5IDQgMCBSCi9n" +
        "MTUwIDQgMCBSCi9nMTUxIDQgMCBSCi9nMTUyIDQgMCBSCi9nMTUzIDQgMCBSCi9nMTU0IDQgMCBSCi9nMTU1IDQgMCBSCi9nMTU2" +
        "IDQgMCBSCi9nMTU3IDQgMCBSCi9nMTU4IDQgMCBSCi9nMTU5IDQgMCBSCi9nMTYwIDQgMCBSCi9nMTYxIDQgMCBSCi9nMTYyIDQg" +
        "MCBSCi9nMTYzIDQgMCBSCi9nMTY0IDQgMCBSCi9nMTY1IDQgMCBSCi9nMTY2IDQgMCBSCi9nMTY3IDQgMCBSCi9nMTY4IDQgMCBS" +
        "Ci9nMTY5IDQgMCBSCi9nMTcwIDQgMCBSCi9nMTcxIDQgMCBSCi9nMTcyIDQgMCBSCi9nMTczIDQgMCBSCi9nMTc0IDQgMCBSCi9n" +
        "MTc1IDQgMCBSCi9nMTc2IDQgMCBSCi9nMTc3IDQgMCBSCi9nMTc4IDQgMCBSCi9nMTc5IDQgMCBSCi9nMTgwIDQgMCBSCi9nMTgx" +
        "IDQgMCBSCi9nMTgyIDQgMCBSCi9nMTgzIDQgMCBSCi9nMTg0IDQgMCBSCi9nMTg1IDQgMCBSCi9nMTg2IDQgMCBSCi9nMTg3IDQg" +
        "MCBSCi9nMTg4IDQgMCBSCi9nMTg5IDQgMCBSCi9nMTkwIDQgMCBSCi9nMTkxIDQgMCBSCi9nMTkyIDQgMCBSCi9nMTkzIDQgMCBS" +
        "Ci9nMTk0IDQgMCBSCi9nMTk1IDQgMCBSCi9nMTk2IDQgMCBSCi9nMTk3IDQgMCBSCi9nMTk4IDQgMCBSCi9nMTk5IDQgMCBSCi9n" +
        "MjAwIDQgMCBSCi9nMjAxIDQgMCBSCi9nMjAyIDQgMCBSCi9nMjAzIDQgMCBSCi9nMjA0IDQgMCBSCi9nMjA1IDQgMCBSCi9nMjA2" +
        "IDQgMCBSCi9nMjA3IDQgMCBSCi9nMjA4IDQgMCBSCi9nMjA5IDQgMCBSCi9nMjEwIDQgMCBSCi9nMjExIDQgMCBSCi9nMjEyIDQg" +
        "MCBSCi9nMjEzIDQgMCBSCi9nMjE0IDQgMCBSCi9nMjE1IDQgMCBSCi9nMjE2IDQgMCBSCi9nMjE3IDQgMCBSCi9nMjE4IDQgMCBS" +
        "Ci9nMjE5IDQgMCBSCi9nMjIwIDQgMCBSCi9nMjIxIDQgMCBSCi9nMjIyIDQgMCBSCi9nMjIzIDQgMCBSCi9nMjI0IDQgMCBSCi9n" +
        "MjI1IDQgMCBSCi9nMjI2IDQgMCBSCi9nMjI3IDQgMCBSCi9nMjI4IDQgMCBSCi9nMjI5IDQgMCBSCi9nMjMwIDQgMCBSCi9nMjMx" +
        "IDQgMCBSCi9nMjMyIDQgMCBSCi9nMjMzIDQgMCBSCi9nMjM0IDQgMCBSCi9nMjM1IDQgMCBSCi9nMjM2IDQgMCBSCi9nMjM3IDQg" +
        "MCBSCi9nMjM4IDQgMCBSCi9nMjM5IDQgMCBSCi9nMjQwIDQgMCBSCi9nMjQxIDQgMCBSCi9nMjQyIDQgMCBSCi9nMjQzIDQgMCBS" +
        "Ci9nMjQ0IDQgMCBSCi9nMjQ1IDQgMCBSCi9nMjQ2IDQgMCBSCi9nMjQ3IDQgMCBSCi9nMjQ4IDQgMCBSCi9nMjQ5IDQgMCBSCi9n" +
        "MjUwIDQgMCBSCi9nMjUxIDQgMCBSCi9nMjUyIDQgMCBSCi9nMjUzIDQgMCBSCi9nMjU0IDQgMCBSCi9nMjU1IDQgMCBSCj4+Ci9F" +
        "bmNvZGluZyA8PAovRGlmZmVyZW5jZXMgWyAwIC9nMCAvZzEgL2cyIC9nMyAvZzQgL2c1IC9nNiAvZzcgL2c4IC9nOSAvZzEwIC9n" +
        "MTEgL2cxMiAvZzEzIC9nMTQgL2cxNSAvZzE2IC9nMTcgL2cxOCAvZzE5IC9nMjAgL2cyMSAvZzIyIC9nMjMgL2cyNCAvZzI1IC9n" +
        "MjYgL2cyNyAvZzI4IC9nMjkgL2czMCAvZzMxIC9nMzIgL2czMyAvZzM0IC9nMzUgL2czNiAvZzM3IC9nMzggL2czOSAvZzQwIC9n" +
        "NDEgL2c0MiAvZzQzIC9nNDQgL2c0NSAvZzQ2IC9nNDcgL2c0OCAvZzQ5IC9nNTAgL2c1MSAvZzUyIC9nNTMgL2c1NCAvZzU1IC9n" +
        "NTYgL2c1NyAvZzU4IC9nNTkgL2c2MCAvZzYxIC9nNjIgL2c2MyAvZzY0IC9nNjUgL2c2NiAvZzY3IC9nNjggL2c2OSAvZzcwIC9n" +
        "NzEgL2c3MiAvZzczIC9nNzQgL2c3NSAvZzc2IC9nNzcgL2c3OCAvZzc5IC9nODAgL2c4MSAvZzgyIC9nODMgL2c4NCAvZzg1IC9n" +
        "ODYgL2c4NyAvZzg4IC9nODkgL2c5MCAvZzkxIC9nOTIgL2c5MyAvZzk0IC9nOTUgL2c5NiAvZzk3IC9nOTggL2c5OSAvZzEwMCAv" +
        "ZzEwMSAvZzEwMiAvZzEwMyAvZzEwNCAvZzEwNSAvZzEwNiAvZzEwNyAvZzEwOCAvZzEwOSAvZzExMCAvZzExMSAvZzExMiAvZzEx" +
        "MyAvZzExNCAvZzExNSAvZzExNiAvZzExNyAvZzExOCAvZzExOSAvZzEyMCAvZzEyMSAvZzEyMiAvZzEyMyAvZzEyNCAvZzEyNSAv" +
        "ZzEyNiAvZzEyNyAvZzEyOCAvZzEyOSAvZzEzMCAvZzEzMSAvZzEzMiAvZzEzMyAvZzEzNCAvZzEzNSAvZzEzNiAvZzEzNyAvZzEz" +
        "OCAvZzEzOSAvZzE0MCAvZzE0MSAvZzE0MiAvZzE0MyAvZzE0NCAvZzE0NSAvZzE0NiAvZzE0NyAvZzE0OCAvZzE0OSAvZzE1MCAv" +
        "ZzE1MSAvZzE1MiAvZzE1MyAvZzE1NCAvZzE1NSAvZzE1NiAvZzE1NyAvZzE1OCAvZzE1OSAvZzE2MCAvZzE2MSAvZzE2MiAvZzE2" +
        "MyAvZzE2NCAvZzE2NSAvZzE2NiAvZzE2NyAvZzE2OCAvZzE2OSAvZzE3MCAvZzE3MSAvZzE3MiAvZzE3MyAvZzE3NCAvZzE3NSAv" +
        "ZzE3NiAvZzE3NyAvZzE3OCAvZzE3OSAvZzE4MCAvZzE4MSAvZzE4MiAvZzE4MyAvZzE4NCAvZzE4NSAvZzE4NiAvZzE4NyAvZzE4" +
        "OCAvZzE4OSAvZzE5MCAvZzE5MSAvZzE5MiAvZzE5MyAvZzE5NCAvZzE5NSAvZzE5NiAvZzE5NyAvZzE5OCAvZzE5OSAvZzIwMCAv" +
        "ZzIwMSAvZzIwMiAvZzIwMyAvZzIwNCAvZzIwNSAvZzIwNiAvZzIwNyAvZzIwOCAvZzIwOSAvZzIxMCAvZzIxMSAvZzIxMiAvZzIx" +
        "MyAvZzIxNCAvZzIxNSAvZzIxNiAvZzIxNyAvZzIxOCAvZzIxOSAvZzIyMCAvZzIyMSAvZzIyMiAvZzIyMyAvZzIyNCAvZzIyNSAv" +
        "ZzIyNiAvZzIyNyAvZzIyOCAvZzIyOSAvZzIzMCAvZzIzMSAvZzIzMiAvZzIzMyAvZzIzNCAvZzIzNSAvZzIzNiAvZzIzNyAvZzIz" +
        "OCAvZzIzOSAvZzI0MCAvZzI0MSAvZzI0MiAvZzI0MyAvZzI0NCAvZzI0NSAvZzI0NiAvZzI0NyAvZzI0OCAvZzI0OSAvZzI1MCAv" +
        "ZzI1MSAvZzI1MiAvZzI1MyAvZzI1NCAvZzI1NSBdCj4+Ci9GaXJzdENoYXIgMAovTGFzdENoYXIgMjU1Ci9XaWR0aHMgWyAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAwIDEwMDAgMTAwMCAxMDAw" +
        "IF0KL1Jlc291cmNlcyA8PAo+Pgo+PgplbmRvYmoKNiAwIG9iago8PAovVHlwZSAvUGFnZQovUmVzb3VyY2VzIDw8Ci9Gb250IDw8" +
        "Ci9UMyA1IDAgUgo+Pgo+PgovTWVkaWFCb3ggWyAwLjAgMC4wIDIwMCAyMDAgXQovUGFyZW50IDIgMCBSCi9Db250ZW50cyA3IDAg" +
        "Ugo+PgplbmRvYmoKNyAwIG9iago8PAovTGVuZ3RoIDMzCj4+CnN0cmVhbQpCVCAvVDMgMTIgVGYgMTAgMTAgVGQgKGFiYykgVGog" +
        "RVQKZW5kc3RyZWFtCmVuZG9iagp4cmVmCjAgOAowMDAwMDAwMDAwIDY1NTM1IGYgCjAwMDAwMDAwMTUgMDAwMDAgbiAKMDAwMDAw" +
        "MDA1NCAwMDAwMCBuIAowMDAwMDAwMTEzIDAwMDAwIG4gCjAwMDAwMDAxNjIgMDAwMDAgbiAKMDAwMDAwNDQxNCAwMDAwMCBuIAow" +
        "MDAwMDEwMzA1IDAwMDAwIG4gCjAwMDAwMTA0MzcgMDAwMDAgbiAKdHJhaWxlcgo8PAovU2l6ZSA4Ci9Sb290IDMgMCBSCi9JbmZv" +
        "IDEgMCBSCj4+CnN0YXJ0eHJlZgoxMDUyMAolJUVPRgo=";

    private const string RawStreamRepeatedBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA0IDAgUiBdCj4+CmVuZG9iagozIDAgb2JqCjw8Ci9UeXBlIC9DYXRhbG9nCi9QYWdlcyAyIDAg" +
        "Ugo+PgplbmRvYmoKNCAwIG9iago8PAovVHlwZSAvUGFnZQovUmVzb3VyY2VzIDw8Cj4+Ci9NZWRpYUJveCBbIDAuMCAwLjAgMjAw" +
        "IDIwMCBdCi9QYXJlbnQgMiAwIFIKL0NvbnRlbnRzIFsgNSAwIFIgNSAwIFIgNSAwIFIgNSAwIFIgNSAwIFIgNSAwIFIgNSAwIFIg" +
        "NSAwIFIgNSAwIFIgNSAwIFIgXQo+PgplbmRvYmoKNSAwIG9iago8PAovTGVuZ3RoIDQyMDAKPj4Kc3RyZWFtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCgplbmRzdHJlYW0K" +
        "ZW5kb2JqCnhyZWYKMCA2CjAwMDAwMDAwMDAgNjU1MzUgZiAKMDAwMDAwMDAxNSAwMDAwMCBuIAowMDAwMDAwMDU0IDAwMDAwIG4g" +
        "CjAwMDAwMDAxMTMgMDAwMDAgbiAKMDAwMDAwMDE2MiAwMDAwMCBuIAowMDAwMDAwMzMwIDAwMDAwIG4gCnRyYWlsZXIKPDwKL1Np" +
        "emUgNgovUm9vdCAzIDAgUgovSW5mbyAxIDAgUgo+PgpzdGFydHhyZWYKNDU4MgolJUVPRgo=";

    private const string FormFanOutBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA3IDAgUiBdCj4+CmVuZG9iagozIDAgb2JqCjw8Ci9UeXBlIC9DYXRhbG9nCi9QYWdlcyAyIDAg" +
        "Ugo+PgplbmRvYmoKNCAwIG9iago8PAovVHlwZSAvWE9iamVjdAovU3VidHlwZSAvRm9ybQovQkJveCBbIDAuMCAwLjAgMTAgMTAg" +
        "XQovTGVuZ3RoIDEwMjAKPj4Kc3RyZWFtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBt" +
        "CjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAg" +
        "MCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCjAgMCBtCgplbmRz" +
        "dHJlYW0KZW5kb2JqCjUgMCBvYmoKPDwKL1R5cGUgL1hPYmplY3QKL1N1YnR5cGUgL0Zvcm0KL0JCb3ggWyAwLjAgMC4wIDEwIDEw" +
        "IF0KL1Jlc291cmNlcyA8PAovWE9iamVjdCA8PAovWDMgNCAwIFIKPj4KPj4KL0xlbmd0aCA3MAo+PgpzdHJlYW0KL1gzIERvCi9Y" +
        "MyBEbwovWDMgRG8KL1gzIERvCi9YMyBEbwovWDMgRG8KL1gzIERvCi9YMyBEbwovWDMgRG8KL1gzIERvCgplbmRzdHJlYW0KZW5k" +
        "b2JqCjYgMCBvYmoKPDwKL1R5cGUgL1hPYmplY3QKL1N1YnR5cGUgL0Zvcm0KL0JCb3ggWyAwLjAgMC4wIDEwIDEwIF0KL1Jlc291" +
        "cmNlcyA8PAovWE9iamVjdCA8PAovWDIgNSAwIFIKPj4KPj4KL0xlbmd0aCA3MAo+PgpzdHJlYW0KL1gyIERvCi9YMiBEbwovWDIg" +
        "RG8KL1gyIERvCi9YMiBEbwovWDIgRG8KL1gyIERvCi9YMiBEbwovWDIgRG8KL1gyIERvCgplbmRzdHJlYW0KZW5kb2JqCjcgMCBv" +
        "YmoKPDwKL1R5cGUgL1BhZ2UKL1Jlc291cmNlcyA8PAovWE9iamVjdCA8PAovWDEgNiAwIFIKPj4KPj4KL01lZGlhQm94IFsgMC4w" +
        "IDAuMCAyMDAgMjAwIF0KL1BhcmVudCAyIDAgUgovQ29udGVudHMgOCAwIFIKPj4KZW5kb2JqCjggMCBvYmoKPDwKL0xlbmd0aCA3" +
        "MAo+PgpzdHJlYW0KL1gxIERvCi9YMSBEbwovWDEgRG8KL1gxIERvCi9YMSBEbwovWDEgRG8KL1gxIERvCi9YMSBEbwovWDEgRG8K" +
        "L1gxIERvCgplbmRzdHJlYW0KZW5kb2JqCnhyZWYKMCA5CjAwMDAwMDAwMDAgNjU1MzUgZiAKMDAwMDAwMDAxNSAwMDAwMCBuIAow" +
        "MDAwMDAwMDU0IDAwMDAwIG4gCjAwMDAwMDAxMTMgMDAwMDAgbiAKMDAwMDAwMDE2MiAwMDAwMCBuIAowMDAwMDAxMjg4IDAwMDAw" +
        "IG4gCjAwMDAwMDE1MDQgMDAwMDAgbiAKMDAwMDAwMTcyMCAwMDAwMCBuIAowMDAwMDAxODU1IDAwMDAwIG4gCnRyYWlsZXIKPDwK" +
        "L1NpemUgOQovUm9vdCAzIDAgUgovSW5mbyAxIDAgUgo+PgpzdGFydHhyZWYKMTk3NQolJUVPRgo=";

    private const string FormsTooDeepBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA4IDAgUiBdCj4+CmVuZG9iagozIDAgb2JqCjw8Ci9UeXBlIC9DYXRhbG9nCi9QYWdlcyAyIDAg" +
        "Ugo+PgplbmRvYmoKNCAwIG9iago8PAovVHlwZSAvWE9iamVjdAovU3VidHlwZSAvRm9ybQovQkJveCBbIDAuMCAwLjAgMTAgMTAg" +
        "XQovTGVuZ3RoIDUKPj4Kc3RyZWFtCjAgMCBtCmVuZHN0cmVhbQplbmRvYmoKNSAwIG9iago8PAovVHlwZSAvWE9iamVjdAovU3Vi" +
        "dHlwZSAvRm9ybQovQkJveCBbIDAuMCAwLjAgMTAgMTAgXQovUmVzb3VyY2VzIDw8Ci9YT2JqZWN0IDw8Ci9GNCA0IDAgUgo+Pgo+" +
        "PgovTGVuZ3RoIDYKPj4Kc3RyZWFtCi9GNCBEbwplbmRzdHJlYW0KZW5kb2JqCjYgMCBvYmoKPDwKL1R5cGUgL1hPYmplY3QKL1N1" +
        "YnR5cGUgL0Zvcm0KL0JCb3ggWyAwLjAgMC4wIDEwIDEwIF0KL1Jlc291cmNlcyA8PAovWE9iamVjdCA8PAovRjMgNSAwIFIKPj4K" +
        "Pj4KL0xlbmd0aCA2Cj4+CnN0cmVhbQovRjMgRG8KZW5kc3RyZWFtCmVuZG9iago3IDAgb2JqCjw8Ci9UeXBlIC9YT2JqZWN0Ci9T" +
        "dWJ0eXBlIC9Gb3JtCi9CQm94IFsgMC4wIDAuMCAxMCAxMCBdCi9SZXNvdXJjZXMgPDwKL1hPYmplY3QgPDwKL0YyIDYgMCBSCj4+" +
        "Cj4+Ci9MZW5ndGggNgo+PgpzdHJlYW0KL0YyIERvCmVuZHN0cmVhbQplbmRvYmoKOCAwIG9iago8PAovVHlwZSAvUGFnZQovUmVz" +
        "b3VyY2VzIDw8Ci9YT2JqZWN0IDw8Ci9GMSA3IDAgUgo+Pgo+PgovTWVkaWFCb3ggWyAwLjAgMC4wIDIwMCAyMDAgXQovUGFyZW50" +
        "IDIgMCBSCi9Db250ZW50cyA5IDAgUgo+PgplbmRvYmoKOSAwIG9iago8PAovTGVuZ3RoIDYKPj4Kc3RyZWFtCi9GMSBEbwplbmRz" +
        "dHJlYW0KZW5kb2JqCnhyZWYKMCAxMAowMDAwMDAwMDAwIDY1NTM1IGYgCjAwMDAwMDAwMTUgMDAwMDAgbiAKMDAwMDAwMDA1NCAw" +
        "MDAwMCBuIAowMDAwMDAwMTEzIDAwMDAwIG4gCjAwMDAwMDAxNjIgMDAwMDAgbiAKMDAwMDAwMDI3MCAwMDAwMCBuIAowMDAwMDAw" +
        "NDIxIDAwMDAwIG4gCjAwMDAwMDA1NzIgMDAwMDAgbiAKMDAwMDAwMDcyMyAwMDAwMCBuIAowMDAwMDAwODU4IDAwMDAwIG4gCnRy" +
        "YWlsZXIKPDwKL1NpemUgMTAKL1Jvb3QgMyAwIFIKL0luZm8gMSAwIFIKPj4Kc3RhcnR4cmVmCjkxMwolJUVPRgo=";

    private const string FormCycleBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA1IDAgUiBdCj4+CmVuZG9iagozIDAgb2JqCjw8Ci9UeXBlIC9DYXRhbG9nCi9QYWdlcyAyIDAg" +
        "Ugo+PgplbmRvYmoKNCAwIG9iago8PAovVHlwZSAvWE9iamVjdAovU3VidHlwZSAvRm9ybQovQkJveCBbIDAuMCAwLjAgMTAgMTAg" +
        "XQovUmVzb3VyY2VzIDw8Ci9YT2JqZWN0IDw8Ci9NZSA0IDAgUgo+Pgo+PgovTGVuZ3RoIDYKPj4Kc3RyZWFtCi9NZSBEbwplbmRz" +
        "dHJlYW0KZW5kb2JqCjUgMCBvYmoKPDwKL1R5cGUgL1BhZ2UKL1Jlc291cmNlcyA8PAovWE9iamVjdCA8PAovTWUgNCAwIFIKPj4K" +
        "Pj4KL01lZGlhQm94IFsgMC4wIDAuMCAyMDAgMjAwIF0KL1BhcmVudCAyIDAgUgovQ29udGVudHMgNiAwIFIKPj4KZW5kb2JqCjYg" +
        "MCBvYmoKPDwKL0xlbmd0aCA2Cj4+CnN0cmVhbQovTWUgRG8KZW5kc3RyZWFtCmVuZG9iagp4cmVmCjAgNwowMDAwMDAwMDAwIDY1" +
        "NTM1IGYgCjAwMDAwMDAwMTUgMDAwMDAgbiAKMDAwMDAwMDA1NCAwMDAwMCBuIAowMDAwMDAwMTEzIDAwMDAwIG4gCjAwMDAwMDAx" +
        "NjIgMDAwMDAgbiAKMDAwMDAwMDMxMyAwMDAwMCBuIAowMDAwMDAwNDQ4IDAwMDAwIG4gCnRyYWlsZXIKPDwKL1NpemUgNwovUm9v" +
        "dCAzIDAgUgovSW5mbyAxIDAgUgo+PgpzdGFydHhyZWYKNTAzCiUlRU9GCg==";

    private const string TextWithImagesBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovVHlwZSAvQ2F0YWxvZwovUGFnZXMgMiAwIFIKL0luZm8gPDwKL1Byb2R1Y2VyIChN" +
        "dVBERiAxXDA1NjI4XDA1NjYpCj4+Cj4+CmVuZG9iagoyIDAgb2JqCjw8Ci9UeXBlIC9QYWdlcwovQ291bnQgMQovS2lkcyBbIDMg" +
        "MCBSIF0KPj4KZW5kb2JqCjMgMCBvYmoKPDwKL1R5cGUgL1BhZ2UKL01lZGlhQm94IFsgMCAwIDU5NSA4NDIgXQovUm90YXRlIDAK" +
        "L1Jlc291cmNlcyA0IDAgUgovUGFyZW50IDIgMCBSCi9Db250ZW50cyBbIDkgMCBSIDEwIDAgUiAxMSAwIFIgXQo+PgplbmRvYmoK" +
        "NCAwIG9iago8PAovRm9udCA8PAovaGVsdiA1IDAgUgo+PgovWE9iamVjdCA8PAovZnpJbWcwIDYgMCBSCj4+Cj4+CmVuZG9iago1" +
        "IDAgb2JqCjw8Ci9UeXBlIC9Gb250Ci9TdWJ0eXBlIC9UeXBlMQovQmFzZUZvbnQgL0hlbHZldGljYQovRW5jb2RpbmcgL1dpbkFu" +
        "c2lFbmNvZGluZwo+PgplbmRvYmoKNiAwIG9iago8PAovVHlwZSAvWE9iamVjdAovU3VidHlwZSAvSW1hZ2UKL0ZpbHRlciAvRENU" +
        "RGVjb2RlCi9CaXRzUGVyQ29tcG9uZW50IDgKL1dpZHRoIDMyCi9IZWlnaHQgMzIKL0NvbG9yU3BhY2UgNyAwIFIKL0xlbmd0aCA1" +
        "MzQKPj4Kc3RyZWFtCv/Y/+AAEEpGSUYAAQEBAGAAYAAA/9sAQwACAQEBAQECAQEBAgICAgIEAwICAgIFBAQDBAYFBgYGBQYGBgcJ" +
        "CAYHCQcGBggLCAkKCgoKCgYICwwLCgwJCgoK/9sAQwECAgICAgIFAwMFCgcGBwoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoK" +
        "CgoKCgoKCgoKCgoKCgoKCgoKCgoK/8IAEQgAIAAgAwERAAIRAQMRAf/EABUAAQEAAAAAAAAAAAAAAAAAAAAH/8QAFgEBAQEAAAAA" +
        "AAAAAAAAAAAAAAYI/9oADAMBAAIQAxAAAAGQwuqgAAAAAAB//8QAFBABAAAAAAAAAAAAAAAAAAAAQP/aAAgBAQABBQIH/8QAFBEB" +
        "AAAAAAAAAAAAAAAAAAAAQP/aAAgBAwEBPwEH/8QAFBEBAAAAAAAAAAAAAAAAAAAAQP/aAAgBAgEBPwEH/8QAFBABAAAAAAAAAAAA" +
        "AAAAAAAAQP/aAAgBAQAGPwIH/8QAFBABAAAAAAAAAAAAAAAAAAAAQP/aAAgBAQABPyEH/9oADAMBAAIAAwAAABAAAAAAAAD/xAAU" +
        "EQEAAAAAAAAAAAAAAAAAAABA/9oACAEDAQE/EAf/xAAUEQEAAAAAAAAAAAAAAAAAAABA/9oACAECAQE/EAf/xAAUEAEAAAAAAAAA" +
        "AAAAAAAAAABA/9oACAEBAAE/EAf/2QplbmRzdHJlYW0KZW5kb2JqCjcgMCBvYmoKWyAvSUNDQmFzZWQgOCAwIFIgXQplbmRvYmoK" +
        "OCAwIG9iago8PAovTiAzCi9BbHRlcm5hdGUgL0RldmljZVJHQgovTGVuZ3RoIDI1NzYKPj4Kc3RyZWFtCgAAChAAAAAAAhAAAG1u" +
        "dHJSR0IgWFlaIAAAAAAAAAAAAAAAAGFjc3BBUFBMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAD21gABAAAAANMtAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACmRlc2MAAAD8AAAAfGNwcnQAAAF4AAAAKHd0cHQAAAGg" +
        "AAAAFGJrcHQAAAG0AAAAFHJYWVoAAAHIAAAAFGdYWVoAAAHcAAAAFGJYWVoAAAHwAAAAFHJUUkMAAAIEAAAIDGdUUkMAAAIEAAAI" +
        "DGJUUkMAAAIEAAAIDGRlc2MAAAAAAAAAIkFydGlmZXggU29mdHdhcmUgc1JHQiBJQ0MgUHJvZmlsZQAAAAAAAAAAAAAAIkFydGlm" +
        "ZXggU29mdHdhcmUgc1JHQiBJQ0MgUHJvZmlsZQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB0ZXh0AAAAAENvcHly" +
        "aWdodCBBcnRpZmV4IFNvZnR3YXJlIDIwMTEAWFlaIAAAAAAAAPNRAAEAAAABFsxYWVogAAAAAAAAAAAAAAAAAAAAAFhZWiAAAAAA" +
        "AABvogAAOPUAAAOQWFlaIAAAAAAAAGKZAAC3hQAAGNpYWVogAAAAAAAAJKAAAA+EAAC2z2N1cnYAAAAAAAAEAAAAAAUACgAPABQA" +
        "GQAeACMAKAAtADIANwA7AEAARQBKAE8AVABZAF4AYwBoAG0AcgB3AHwAgQCGAIsAkACVAJoAnwCkAKkArgCyALcAvADBAMYAywDQ" +
        "ANUA2wDgAOUA6wDwAPYA+wEBAQcBDQETARkBHwElASsBMgE4AT4BRQFMAVIBWQFgAWcBbgF1AXwBgwGLAZIBmgGhAakBsQG5AcEB" +
        "yQHRAdkB4QHpAfIB+gIDAgwCFAIdAiYCLwI4AkECSwJUAl0CZwJxAnoChAKOApgCogKsArYCwQLLAtUC4ALrAvUDAAMLAxYDIQMt" +
        "AzgDQwNPA1oDZgNyA34DigOWA6IDrgO6A8cD0wPgA+wD+QQGBBMEIAQtBDsESARVBGMEcQR+BIwEmgSoBLYExATTBOEE8AT+BQ0F" +
        "HAUrBToFSQVYBWcFdwWGBZYFpgW1BcUF1QXlBfYGBgYWBicGNwZIBlkGagZ7BowGnQavBsAG0QbjBvUHBwcZBysHPQdPB2EHdAeG" +
        "B5kHrAe/B9IH5Qf4CAsIHwgyCEYIWghuCIIIlgiqCL4I0gjnCPsJEAklCToJTwlkCXkJjwmkCboJzwnlCfsKEQonCj0KVApqCoEK" +
        "mAquCsUK3ArzCwsLIgs5C1ELaQuAC5gLsAvIC+EL+QwSDCoMQwxcDHUMjgynDMAM2QzzDQ0NJg1ADVoNdA2ODakNww3eDfgOEw4u" +
        "DkkOZA5/DpsOtg7SDu4PCQ8lD0EPXg96D5YPsw/PD+wQCRAmEEMQYRB+EJsQuRDXEPURExExEU8RbRGMEaoRyRHoEgcSJhJFEmQS" +
        "hBKjEsMS4xMDEyMTQxNjE4MTpBPFE+UUBhQnFEkUahSLFK0UzhTwFRIVNBVWFXgVmxW9FeAWAxYmFkkWbBaPFrIW1hb6Fx0XQRdl" +
        "F4kXrhfSF/cYGxhAGGUYihivGNUY+hkgGUUZaxmRGbcZ3RoEGioaURp3Gp4axRrsGxQbOxtjG4obshvaHAIcKhxSHHscoxzMHPUd" +
        "Hh1HHXAdmR3DHeweFh5AHmoelB6+HukfEx8+H2kflB+/H+ogFSBBIGwgmCDEIPAhHCFIIXUhoSHOIfsiJyJVIoIiryLdIwojOCNm" +
        "I5QjwiPwJB8kTSR8JKsk2iUJJTglaCWXJccl9yYnJlcmhya3JugnGCdJJ3onqyfcKA0oPyhxKKIo1CkGKTgpaymdKdAqAio1Kmgq" +
        "myrPKwIrNitpK50r0SwFLDksbiyiLNctDC1BLXYtqy3hLhYuTC6CLrcu7i8kL1ovkS/HL/4wNTBsMKQw2zESMUoxgjG6MfIyKjJj" +
        "Mpsy1DMNM0YzfzO4M/E0KzRlNJ402DUTNU01hzXCNf02NzZyNq426TckN2A3nDfXOBQ4UDiMOMg5BTlCOX85vDn5OjY6dDqyOu87" +
        "LTtrO6o76DwnPGU8pDzjPSI9YT2hPeA+ID5gPqA+4D8hP2E/oj/iQCNAZECmQOdBKUFqQaxB7kIwQnJCtUL3QzpDfUPARANER0SK" +
        "RM5FEkVVRZpF3kYiRmdGq0bwRzVHe0fASAVIS0iRSNdJHUljSalJ8Eo3Sn1KxEsMS1NLmkviTCpMcky6TQJNSk2TTdxOJU5uTrdP" +
        "AE9JT5NP3VAnUHFQu1EGUVBRm1HmUjFSfFLHUxNTX1OqU/ZUQlSPVNtVKFV1VcJWD1ZcVqlW91dEV5JX4FgvWH1Yy1kaWWlZuFoH" +
        "WlZaplr1W0VblVvlXDVchlzWXSddeF3JXhpebF69Xw9fYV+zYAVgV2CqYPxhT2GiYfViSWKcYvBjQ2OXY+tkQGSUZOllPWWSZedm" +
        "PWaSZuhnPWeTZ+loP2iWaOxpQ2maafFqSGqfavdrT2una/9sV2yvbQhtYG25bhJua27Ebx5veG/RcCtwhnDgcTpxlXHwcktypnMB" +
        "c11zuHQUdHB0zHUodYV14XY+dpt2+HdWd7N4EXhueMx5KnmJeed6RnqlewR7Y3vCfCF8gXzhfUF9oX4BfmJ+wn8jf4R/5YBHgKiB" +
        "CoFrgc2CMIKSgvSDV4O6hB2EgITjhUeFq4YOhnKG14c7h5+IBIhpiM6JM4mZif6KZIrKizCLlov8jGOMyo0xjZiN/45mjs6PNo+e" +
        "kAaQbpDWkT+RqJIRknqS45NNk7aUIJSKlPSVX5XJljSWn5cKl3WX4JhMmLiZJJmQmfyaaJrVm0Kbr5wcnImc951kndKeQJ6unx2f" +
        "i5/6oGmg2KFHobaiJqKWowajdqPmpFakx6U4pammGqaLpv2nbqfgqFKoxKk3qamqHKqPqwKrdavprFys0K1ErbiuLa6hrxavi7AA" +
        "sHWw6rFgsdayS7LCszizrrQltJy1E7WKtgG2ebbwt2i34LhZuNG5SrnCuju6tbsuu6e8IbybvRW9j74KvoS+/796v/XAcMDswWfB" +
        "48JfwtvDWMPUxFHEzsVLxcjGRsbDx0HHv8g9yLzJOsm5yjjKt8s2y7bMNcy1zTXNtc42zrbPN8+40DnQutE80b7SP9LB00TTxtRJ" +
        "1MvVTtXR1lXW2Ndc1+DYZNjo2WzZ8dp22vvbgNwF3IrdEN2W3hzeot8p36/gNuC94UThzOJT4tvjY+Pr5HPk/OWE5g3mlucf56no" +
        "Mui86Ubp0Opb6uXrcOv77IbtEe2c7ijutO9A78zwWPDl8XLx//KM8xnzp/Q09ML1UPXe9m32+/eK+Bn4qPk4+cf6V/rn+3f8B/yY" +
        "/Sn9uv5L/tz/bf//CmVuZHN0cmVhbQplbmRvYmoKOSAwIG9iago8PAovTGVuZ3RoIDg4Cj4+CnN0cmVhbQoKcQpCVAoxIDAgMCAx" +
        "IDcyIDc3MCBUbQovaGVsdiAxMSBUZiBbPDUyNjU2YzYxNzQ2ZjcyNjk2ZjIwNjM2ZjZkMjA2OTZkNjE2NzY1NmQ+XVRKCkVUClEK" +
        "CmVuZHN0cmVhbQplbmRvYmoKMTAgMCBvYmoKPDwKL0xlbmd0aCAzOAo+PgpzdHJlYW0KCnEKMTAwIDAgMCAxMDAgNzIgNjQyIGNt" +
        "Ci9mekltZzAgRG8KUQoKZW5kc3RyZWFtCmVuZG9iagoxMSAwIG9iago8PAovTGVuZ3RoIDY4Cj4+CnN0cmVhbQpxIDEwIDAgMCAx" +
        "MCAzMDAgMzAwIGNtIEJJIC9XIDEgL0ggMSAvQ1MgL0cgL0JQQyA4IC9GIC9STCBJRCAAgIAgRUkgUQplbmRzdHJlYW0KZW5kb2Jq" +
        "CnhyZWYKMCAxMgowMDAwMDAwMDAwIDY1NTM1IGYgCjAwMDAwMDAwMTUgMDAwMDAgbiAKMDAwMDAwMDEwNyAwMDAwMCBuIAowMDAw" +
        "MDAwMTY2IDAwMDAwIG4gCjAwMDAwMDAzMDAgMDAwMDAgbiAKMDAwMDAwMDM3NCAwMDAwMCBuIAowMDAwMDAwNDcxIDAwMDAwIG4g" +
        "CjAwMDAwMDExNjUgMDAwMDAgbiAKMDAwMDAwMTIwMCAwMDAwMCBuIAowMDAwMDAzODU1IDAwMDAwIG4gCjAwMDAwMDM5OTMgMDAw" +
        "MDAgbiAKMDAwMDAwNDA4MiAwMDAwMCBuIAp0cmFpbGVyCjw8Ci9TaXplIDEyCi9Sb290IDEgMCBSCi9JRCBbIDxjMjlhYzI4ZjE3" +
        "M2RjM2FjYzI5ZGMyODJjMmI2M2Q2Yj4gPGE4YmYzM2MzZGI2M2RmODIwYTg5YTMzYWY2MDQ5MjA1PiBdCj4+CnN0YXJ0eHJlZgo0" +
        "MjAxCiUlRU9GCg==";

    private const string RepeatedStreamBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA0IDAgUiBdCj4+CmVuZG9iagozIDAgb2JqCjw8Ci9UeXBlIC9DYXRhbG9nCi9QYWdlcyAyIDAg" +
        "Ugo+PgplbmRvYmoKNCAwIG9iago8PAovVHlwZSAvUGFnZQovUmVzb3VyY2VzIDw8Cj4+Ci9NZWRpYUJveCBbIDAuMCAwLjAgMjAw" +
        "IDIwMCBdCi9QYXJlbnQgMiAwIFIKL0NvbnRlbnRzIFsgNSAwIFIgNSAwIFIgNSAwIFIgXQo+PgplbmRvYmoKNSAwIG9iago8PAov" +
        "RmlsdGVyIC9GbGF0ZURlY29kZQovTGVuZ3RoIDIwNTYKPj4Kc3RyZWFtCnja7cExAQAAAMKgKuuf0hg+QAEAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB8DWMoPAEK" +
        "ZW5kc3RyZWFtCmVuZG9iagp4cmVmCjAgNgowMDAwMDAwMDAwIDY1NTM1IGYgCjAwMDAwMDAwMTUgMDAwMDAgbiAKMDAwMDAwMDA1" +
        "NCAwMDAwMCBuIAowMDAwMDAwMTEzIDAwMDAwIG4gCjAwMDAwMDAxNjIgMDAwMDAgbiAKMDAwMDAwMDI4OCAwMDAwMCBuIAp0cmFp" +
        "bGVyCjw8Ci9TaXplIDYKL1Jvb3QgMyAwIFIKL0luZm8gMSAwIFIKPj4Kc3RhcnR4cmVmCjI0MTcKJSVFT0YK";

    private const string LzwStreamBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA0IDAgUiBdCj4+CmVuZG9iagozIDAgb2JqCjw8Ci9UeXBlIC9DYXRhbG9nCi9QYWdlcyAyIDAg" +
        "Ugo+PgplbmRvYmoKNCAwIG9iago8PAovVHlwZSAvUGFnZQovUmVzb3VyY2VzIDw8Cj4+Ci9NZWRpYUJveCBbIDAuMCAwLjAgMjAw" +
        "IDIwMCBdCi9QYXJlbnQgMiAwIFIKL0NvbnRlbnRzIDUgMCBSCj4+CmVuZG9iago1IDAgb2JqCjw8Ci9GaWx0ZXIgL0xaV0RlY29k" +
        "ZQovTGVuZ3RoIDkKPj4Kc3RyZWFtCoALYFAiDAyFAQplbmRzdHJlYW0KZW5kb2JqCnhyZWYKMCA2CjAwMDAwMDAwMDAgNjU1MzUg" +
        "ZiAKMDAwMDAwMDAxNSAwMDAwMCBuIAowMDAwMDAwMDU0IDAwMDAwIG4gCjAwMDAwMDAxMTMgMDAwMDAgbiAKMDAwMDAwMDE2MiAw" +
        "MDAwMCBuIAowMDAwMDAwMjcyIDAwMDAwIG4gCnRyYWlsZXIKPDwKL1NpemUgNgovUm9vdCAzIDAgUgovSW5mbyAxIDAgUgo+Pgpz" +
        "dGFydHhyZWYKMzQ5CiUlRU9GCg==";

    private const string EncryptedBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgPDQzNDQxYTI3MzA+Cj4+CmVuZG9iagoyIDAgb2JqCjw8Ci9UeXBl" +
        "IC9QYWdlcwovQ291bnQgMQovS2lkcyBbIDQgMCBSIF0KPj4KZW5kb2JqCjMgMCBvYmoKPDwKL1R5cGUgL0NhdGFsb2cKL1BhZ2Vz" +
        "IDIgMCBSCj4+CmVuZG9iago0IDAgb2JqCjw8Ci9UeXBlIC9QYWdlCi9SZXNvdXJjZXMgPDwKPj4KL01lZGlhQm94IFsgMC4wIDAu" +
        "MCAyMDAgMjAwIF0KL1BhcmVudCAyIDAgUgo+PgplbmRvYmoKNSAwIG9iago8PAovViAyCi9SIDMKL0xlbmd0aCAxMjgKL1AgNDI5" +
        "NDk2NzI5MgovRmlsdGVyIC9TdGFuZGFyZAovTyA8ODlkZjMwZmRjNzYwOGJiYzg5ODFkYjkyNTkxYzFlNzZmODczNjY5ZjY3YWI2" +
        "M2EyZWZkOTlkYTY3NzMxYzJiZT4KL1UgPGRjNDRjMDdkODJjMGZhMDhmMjBhN2E4NGMxM2IwODE1MjhiZjRlNWU0ZTc1OGE0MTY0" +
        "MDA0ZTU2ZmZmYTAxMDg+Cj4+CmVuZG9iagp4cmVmCjAgNgowMDAwMDAwMDAwIDY1NTM1IGYgCjAwMDAwMDAwMTUgMDAwMDAgbiAK" +
        "MDAwMDAwMDA1OSAwMDAwMCBuIAowMDAwMDAwMTE4IDAwMDAwIG4gCjAwMDAwMDAxNjcgMDAwMDAgbiAKMDAwMDAwMDI2MSAwMDAw" +
        "MCBuIAp0cmFpbGVyCjw8Ci9TaXplIDYKL1Jvb3QgMyAwIFIKL0luZm8gMSAwIFIKL0lEIFsgPDM1Mzk2MzMyMzA2MjYyNjE2NTYz" +
        "MzgzMjY1MzE2MjM1NjMzNjMzNjM2MTYyNjU2NjM1NjE2NjYxNjU2NjMxMzE+IDwzNTM5NjMzMjMwNjI2MjYxNjU2MzM4MzI2NTMx" +
        "NjIzNTYzMzYzMzYzNjE2MjY1NjYzNTYxNjY2MTY1NjYzMTMxPiBdCi9FbmNyeXB0IDUgMCBSCj4+CnN0YXJ0eHJlZgo0NzYKJSVF" +
        "T0YK";

    private const string DecompressionBombBase64 =
        "JVBERi0xLjMKJeLjz9MKMSAwIG9iago8PAovUHJvZHVjZXIgKHB5cGRmKQo+PgplbmRvYmoKMiAwIG9iago8PAovVHlwZSAvUGFn" +
        "ZXMKL0NvdW50IDEKL0tpZHMgWyA0IDAgUiBdCj4+CmVuZG9iagozIDAgb2JqCjw8Ci9UeXBlIC9DYXRhbG9nCi9QYWdlcyAyIDAg" +
        "Ugo+PgplbmRvYmoKNCAwIG9iago8PAovVHlwZSAvUGFnZQovUmVzb3VyY2VzIDw8Cj4+Ci9NZWRpYUJveCBbIDAuMCAwLjAgMjAw" +
        "IDIwMCBdCi9QYXJlbnQgMiAwIFIKL0NvbnRlbnRzIDUgMCBSCj4+CmVuZG9iago1IDAgb2JqCjw8Ci9GaWx0ZXIgL0ZsYXRlRGVj" +
        "b2RlCi9MZW5ndGggMjA1Ngo+PgpzdHJlYW0KeNrtwTEBAAAAwqAq65/SGD5AAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHwNYyg8AQplbmRzdHJlYW0KZW5kb2Jq" +
        "CnhyZWYKMCA2CjAwMDAwMDAwMDAgNjU1MzUgZiAKMDAwMDAwMDAxNSAwMDAwMCBuIAowMDAwMDAwMDU0IDAwMDAwIG4gCjAwMDAw" +
        "MDAxMTMgMDAwMDAgbiAKMDAwMDAwMDE2MiAwMDAwMCBuIAowMDAwMDAwMjcyIDAwMDAwIG4gCnRyYWlsZXIKPDwKL1NpemUgNgov" +
        "Um9vdCAzIDAgUgovSW5mbyAxIDAgUgo+PgpzdGFydHhyZWYKMjQwMQolJUVPRgo=";
}
