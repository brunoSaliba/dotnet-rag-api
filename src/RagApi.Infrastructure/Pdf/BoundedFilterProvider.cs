using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace RagApi.Infrastructure.Pdf;

/// <summary>
/// Defesa contra bomba de descompressão, com um orçamento de bytes decodificados <b>por documento</b>
/// (uma instância por <c>Extract</c>). Soma todo stream decodificado, inclusive o mesmo stream referenciado
/// várias vezes: o PdfPig não guarda cache e decodifica de novo a cada uso.
/// <list type="bullet">
/// <item>Flate: mede o tamanho descomprimido em streaming (buffer fixo) <i>antes</i> de o PdfPig materializar o stream.</item>
/// <item>ASCIIHex/ASCII85: expansão limitada (no máximo 4:1); contados após decodificar.</item>
/// <item>Qualquer outro filtro (LZW e RunLength expandem sem teto prático; filtros de imagem não servem para texto) é recusado ao decodificar.</item>
/// </list>
/// Streams sem filtro não passam por aqui (o PdfPig nem chama o provider) e ficam fora do orçamento.
/// </summary>
internal sealed class BoundedFilterProvider(long maxDecodedBytes) : IFilterProvider
{
    private readonly IFilterProvider _inner = DefaultFilterProvider.Instance;
    private long _decodedBytes;

    private long RemainingBytes => maxDecodedBytes - Interlocked.Read(ref _decodedBytes);

    public IReadOnlyList<IFilter> GetFilters(DictionaryToken dictionary) => Wrap(_inner.GetFilters(dictionary));

    public IReadOnlyList<IFilter> GetNamedFilters(IReadOnlyList<NameToken> names) => Wrap(_inner.GetNamedFilters(names));

    public IReadOnlyList<IFilter> GetAllFilters() => Wrap(_inner.GetAllFilters());

    private IReadOnlyList<IFilter> Wrap(IReadOnlyList<IFilter> filters) =>
        filters.Select<IFilter, IFilter>(filter => filter switch
        {
            FlateFilter => new BoundedFlateFilter(filter, this),
            AsciiHexDecodeFilter or Ascii85Filter => new CountedFilter(filter, this),
            _ => new RefusedFilter(filter),
        }).ToList();

    private void Charge(long bytes)
    {
        if (Interlocked.Add(ref _decodedBytes, bytes) > maxDecodedBytes)
        {
            throw new DecodedStreamTooLargeException();
        }
    }

    private sealed class BoundedFlateFilter(IFilter inner, BoundedFilterProvider budget) : IFilter
    {
        public bool IsSupported => inner.IsSupported;

        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            // Para de inflar assim que passar do que resta do orçamento.
            budget.Charge(MeasureDecodedLength(input, budget.RemainingBytes));
            return inner.Decode(input, streamDictionary, filterProvider, filterIndex);
        }

        private static long MeasureDecodedLength(Memory<byte> input, long stopAfter)
        {
            // Mesmo formato que o FlateFilter lê: zlib = 2 bytes de cabeçalho + deflate.
            if (input.Length <= 2)
            {
                return 0;
            }

            // Lê direto do array de origem, sem copiar o stream comprimido.
            using var compressed = MemoryMarshal.TryGetArray<byte>(input[2..], out var segment)
                ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
                : new MemoryStream(input[2..].ToArray(), writable: false);
            using var deflate = new DeflateStream(compressed, CompressionMode.Decompress);

            var buffer = ArrayPool<byte>.Shared.Rent(81920);
            long total = 0;

            try
            {
                int read;
                while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > stopAfter)
                    {
                        // Sozinho já estoura o orçamento: para de inflar aqui.
                        break;
                    }
                }
            }
            catch (InvalidDataException)
            {
                // Stream corrompido: conta o que inflou; o próprio FlateFilter decide (tolera alguns defeitos).
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            return total;
        }
    }

    private sealed class CountedFilter(IFilter inner, BoundedFilterProvider budget) : IFilter
    {
        public bool IsSupported => inner.IsSupported;

        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            var output = inner.Decode(input, streamDictionary, filterProvider, filterIndex);
            budget.Charge(output.Length);
            return output;
        }
    }

    private sealed class RefusedFilter(IFilter inner) : IFilter
    {
        public bool IsSupported => inner.IsSupported;

        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex) =>
            throw new UnsupportedFilterException();
    }
}

internal sealed class DecodedStreamTooLargeException() : Exception("Orçamento de bytes descomprimidos excedido.");

internal sealed class UnsupportedFilterException() : Exception("Filtro de stream não suportado.");
