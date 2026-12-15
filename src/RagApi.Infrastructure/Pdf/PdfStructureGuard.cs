using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using RagApi.Application.Ingestion;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace RagApi.Infrastructure.Pdf;

/// <summary>
/// Varredura estrutural antes de qualquer <c>GetPage</c>: estima quantos bytes de conteúdo o PdfPig vai processar
/// e recusa o documento se passar do orçamento. Cobre o que o <see cref="BoundedFilterProvider"/> não vê:
/// <list type="bullet">
/// <item>streams sem filtro (o PdfPig não chama o provider para eles) referenciados muitas vezes no <c>/Contents</c>;</item>
/// <item>Form XObjects aninhados, em que cada <c>Do</c> reprocessa o form inteiro (expansão exponencial).</item>
/// <item>CharProcs de fontes Type3 sem filtro, reparseados a cada página.</item>
/// </list>
/// Cada <c>/Nome Do</c> custa o form que o nome aponta, resolvido na mesma pilha de recursos que o PdfPig monta
/// (ancestrais da página, página, forms invocados). Por excesso: um "Do" dentro de string também conta.
/// Ciclos e aninhamento acima de <see cref="MaxFormDepth"/> são recusados.
/// </summary>
internal sealed class PdfStructureGuard
{
    public const int MaxFormDepth = 3;

    private const int MaxPageTreeNodes = 20_000;
    private const int MaxReferenceChain = 32;

    private static readonly NameToken Pages = NameToken.Create("Pages");
    private static readonly NameToken Kids = NameToken.Create("Kids");
    private static readonly NameToken Contents = NameToken.Create("Contents");
    private static readonly NameToken Resources = NameToken.Create("Resources");
    private static readonly NameToken XObject = NameToken.Create("XObject");
    private static readonly NameToken Subtype = NameToken.Create("Subtype");
    private static readonly NameToken Form = NameToken.Create("Form");

    private static readonly NameToken Font = NameToken.Create("Font");
    private static readonly NameToken Type3 = NameToken.Create("Type3");
    private static readonly NameToken CharProcs = NameToken.Create("CharProcs");

    // Custo mínimo por invocação de form: um form vazio chamado milhões de vezes ainda é trabalho do parser.
    private const long InvocationOverhead = 64;

    private readonly IPdfTokenScanner _scanner;
    private readonly long _maxContentBytes;

    // Decodificação própria da varredura, com orçamento separado do parse real (cada passada fica limitada).
    private readonly BoundedFilterProvider _scanFilters;
    private readonly Dictionary<IndirectReference, ContentStats> _streamStats = [];
    private readonly Dictionary<(IndirectReference Form, ResourceFrame? Caller), long> _formCosts = [];
    private readonly Dictionary<(ResourceFrame? Parent, DictionaryToken Resources), ResourceFrame> _frames = new(FrameKeyComparer.Instance);
    private readonly HashSet<IndirectReference> _formsInProgress = [];
    private readonly HashSet<DictionaryToken> _fontDictionariesSeen = new(ReferenceEqualityComparer.Instance);
    private long _type3CostPerPage;

    private PdfStructureGuard(PdfDocument document, long maxContentBytes)
    {
        _scanner = document.Structure.TokenScanner;
        _maxContentBytes = maxContentBytes;
        _scanFilters = new BoundedFilterProvider(maxContentBytes);
    }

    /// <summary>Lança <see cref="PdfRejectedException"/> (<c>DecompressionLimit</c>) se a estimativa passar de <paramref name="maxContentBytes"/>.</summary>
    public static void EnsureWithinBudget(PdfDocument document, long maxContentBytes) =>
        new PdfStructureGuard(document, maxContentBytes).Check(document.Structure.Catalog.CatalogDictionary);

    private void Check(DictionaryToken catalog)
    {
        if (!catalog.TryGet(Pages, out var root))
        {
            return;
        }

        long total = 0;
        var pageCount = 0;
        var visitedNodes = new HashSet<IndirectReference>();
        var pending = new Stack<(IToken Node, ResourceFrame? Frame)>();
        pending.Push((root, null));

        while (pending.Count > 0)
        {
            var (nodeToken, parentFrame) = pending.Pop();
            var (resolved, reference) = Resolve(nodeToken);

            // Árvore de páginas com ciclo ou gigante: o PdfPig já contou as páginas, mas não confiamos na forma da árvore.
            if (resolved is not DictionaryToken node
                || (reference is { } r && !visitedNodes.Add(r))
                || visitedNodes.Count > MaxPageTreeNodes)
            {
                Reject();
                return;
            }

            // Como o PdfPig: os /Resources de todos os ancestrais ficam empilhados, não só o mais próximo.
            var frame = Push(parentFrame, ResolveDictionary(node, Resources));

            if (node.TryGet(Kids, out var kidsToken))
            {
                if (Resolve(kidsToken).Token is ArrayToken kids)
                {
                    foreach (var kid in kids.Data)
                    {
                        pending.Push((kid, frame));
                    }
                }

                continue;
            }

            pageCount++;
            total = Add(total, PageCost(node, frame));
        }

        // CharProcs de Type3 são reparseados a cada página (o cache do PdfPig é por página): por excesso, toda
        // fonte Type3 vista em qualquer recurso conta em toda página.
        Add(total, Multiply(pageCount, _type3CostPerPage));
    }

    private long PageCost(DictionaryToken page, ResourceFrame? frame)
    {
        if (!page.TryGet(Contents, out var contentsToken))
        {
            return 0;
        }

        // /Contents é um stream ou um array de streams; cada referência conta, inclusive repetidas.
        var items = Resolve(contentsToken).Token is ArrayToken array ? array.Data : [contentsToken];

        long cost = 0;
        foreach (var item in items)
        {
            var stats = StreamStats(item);
            cost = Add(cost, stats.DecodedBytes);
            cost = Add(cost, CallsCost(stats.DoCalls, frame, depth: 1));
        }

        return cost;
    }

    /// <summary>
    /// Soma, para cada <c>/Nome Do</c>, o custo do form que o nome aponta, procurando na pilha de recursos do topo
    /// para a base, como o <c>ResourceStore</c> do PdfPig. Imagens custam zero aqui (decodificação preguiçosa).
    /// </summary>
    private long CallsCost(IReadOnlyDictionary<string, long> doCalls, ResourceFrame? frame, int depth)
    {
        long total = 0;
        foreach (var (name, calls) in doCalls)
        {
            if (!TryFindXObject(frame, name, out var entry))
            {
                // Nome ASCII ausente: o PdfPig também não acha, nada executa. Nome não ASCII ausente pode ser
                // divergência entre o nosso decode e o do PdfPig: recusa em vez de cobrar zero.
                if (!Ascii.IsValid(name))
                {
                    Reject();
                }

                continue;
            }

            total = Add(total, Multiply(calls, EntryCost(entry, frame, depth)));
        }

        return total;
    }

    private bool TryFindXObject(ResourceFrame? frame, string name, [NotNullWhen(true)] out IToken? entry)
    {
        var key = NameToken.Create(name);
        for (var current = frame; current is not null; current = current.Parent)
        {
            if (ResolveDictionary(current.Resources, XObject) is { } xObjects && xObjects.TryGet(key, out entry))
            {
                return true;
            }
        }

        entry = null;
        return false;
    }

    private long EntryCost(IToken entry, ResourceFrame? callerFrame, int depth)
    {
        var (token, reference) = Resolve(entry);
        return token is StreamToken stream && reference is { } formRef && IsForm(stream)
            ? FormCost(formRef, stream, callerFrame, depth)
            : 0;
    }

    private long FormCost(IndirectReference formRef, StreamToken form, ResourceFrame? callerFrame, int depth)
    {
        if (depth > MaxFormDepth || !_formsInProgress.Add(formRef))
        {
            // Aninhamento além do limite, ou um form que chama a si mesmo (direta ou indiretamente).
            Reject();
        }

        try
        {
            if (_formCosts.TryGetValue((formRef, callerFrame), out var cached))
            {
                return cached;
            }

            // O PdfPig empilha os /Resources do form sobre os de quem o chamou.
            var frame = Push(callerFrame, ResolveDictionary(form.StreamDictionary, Resources));
            var stats = StreamStats(new IndirectReferenceToken(formRef));
            var cost = Add(Add(InvocationOverhead, stats.DecodedBytes), CallsCost(stats.DoCalls, frame, depth + 1));
            _formCosts[(formRef, callerFrame)] = cost;
            return cost;
        }
        finally
        {
            _formsInProgress.Remove(formRef);
        }
    }

    /// <summary>Empilha recursos (frames canônicos, para o memo funcionar) e registra as fontes Type3 que aparecem.</summary>
    private ResourceFrame? Push(ResourceFrame? parent, DictionaryToken? resources)
    {
        if (resources is null)
        {
            return parent;
        }

        if (!_frames.TryGetValue((parent, resources), out var frame))
        {
            frame = new ResourceFrame(resources, parent);
            _frames[(parent, resources)] = frame;
            RegisterType3Fonts(resources);
        }

        return frame;
    }

    private void RegisterType3Fonts(DictionaryToken resources)
    {
        if (ResolveDictionary(resources, Font) is not { } fonts || !_fontDictionariesSeen.Add(fonts))
        {
            return;
        }

        // Cada entrada conta, mesmo apontando para a mesma fonte: o cache do PdfPig é por (fonte, código).
        foreach (var fontToken in fonts.Data.Values)
        {
            if (Resolve(fontToken).Token is not DictionaryToken font
                || !font.TryGet(Subtype, out var subtype) || subtype is not NameToken name || !name.Equals(Type3)
                || ResolveDictionary(font, CharProcs) is not { } charProcs)
            {
                continue;
            }

            foreach (var charProc in charProcs.Data.Values)
            {
                _type3CostPerPage = Add(_type3CostPerPage, Add(InvocationOverhead, StreamStats(charProc).DecodedBytes));
            }
        }
    }

    private ContentStats StreamStats(IToken token)
    {
        var (resolved, reference) = Resolve(token);
        if (resolved is not StreamToken stream)
        {
            return ContentStats.Empty;
        }

        if (reference is { } r && _streamStats.TryGetValue(r, out var cached))
        {
            return cached;
        }

        var decoded = stream.Decode(_scanFilters);
        var stats = new ContentStats(decoded.Length, CountDoCalls(decoded.Span));

        if (reference is { } key)
        {
            _streamStats[key] = stats;
        }

        return stats;
    }

    /// <summary>
    /// Conta <c>/Nome Do</c> por nome (operador isolado, precedido do operando nome). Por excesso: não distingue
    /// string de operador. Escapes <c>#xx</c> do nome são decodificados, como o PdfPig faz.
    /// </summary>
    private static Dictionary<string, long> CountDoCalls(ReadOnlySpan<byte> content)
    {
        var calls = new Dictionary<string, long>(StringComparer.Ordinal);
        var index = 0;
        while (true)
        {
            var found = content[index..].IndexOf("Do"u8);
            if (found < 0)
            {
                return calls;
            }

            var start = index + found;
            var end = start + 2;
            index = end;
            if ((start > 0 && !IsDelimiter(content[start - 1])) || (end < content.Length && !IsDelimiter(content[end])))
            {
                continue;
            }

            var nameEnd = start;
            while (nameEnd > 0 && IsWhitespace(content[nameEnd - 1]))
            {
                nameEnd--;
            }

            var nameStart = nameEnd;
            while (nameStart > 0 && !IsDelimiter(content[nameStart - 1]))
            {
                nameStart--;
            }

            if (nameStart == 0 || content[nameStart - 1] != (byte)'/' || nameStart == nameEnd)
            {
                continue;
            }

            var name = DecodeName(content[nameStart..nameEnd]);
            calls[name] = calls.GetValueOrDefault(name) + 1;
        }
    }

    private static string DecodeName(ReadOnlySpan<byte> raw)
    {
        var bytes = new List<byte>(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == (byte)'#' && i + 2 < raw.Length
                && byte.TryParse(raw.Slice(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var value))
            {
                bytes.Add(value);
                i += 2;
            }
            else
            {
                bytes.Add(raw[i]);
            }
        }

        return System.Text.Encoding.Latin1.GetString(bytes.ToArray());
    }

    private static bool IsWhitespace(byte b) => b is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t' or (byte)'\f' or 0;

    private static bool IsDelimiter(byte b) =>
        b is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t' or (byte)'\f' or 0
            or (byte)'/' or (byte)'[' or (byte)']' or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>';

    private static bool IsForm(StreamToken stream) =>
        stream.StreamDictionary.TryGet(Subtype, out var subtype) && subtype is NameToken name && name.Equals(Form);

    private DictionaryToken? ResolveDictionary(DictionaryToken dictionary, NameToken key) =>
        dictionary.TryGet(key, out var token) ? Resolve(token).Token as DictionaryToken : null;

    /// <summary>Segue referências indiretas (com limite de cadeia) e devolve a última referência vista.</summary>
    private (IToken? Token, IndirectReference? Reference) Resolve(IToken token)
    {
        IndirectReference? reference = null;
        for (var hops = 0; token is IndirectReferenceToken indirect; hops++)
        {
            if (hops >= MaxReferenceChain)
            {
                Reject();
            }

            reference = indirect.Data;
            var obj = _scanner.Get(indirect.Data);
            if (obj is null)
            {
                return (null, reference);
            }

            token = obj.Data;
        }

        return (token, reference);
    }

    private long Add(long a, long b)
    {
        var sum = a + b;
        if (sum > _maxContentBytes || sum < 0)
        {
            Reject();
        }

        return sum;
    }

    private long Multiply(long a, long b)
    {
        if (a == 0 || b == 0)
        {
            return 0;
        }

        if (a > _maxContentBytes / b)
        {
            Reject();
        }

        return a * b;
    }

    [DoesNotReturn]
    private static void Reject() => throw new PdfRejectedException(PdfRejectionReason.DecompressionLimit);

    private readonly record struct ContentStats(long DecodedBytes, IReadOnlyDictionary<string, long> DoCalls)
    {
        public static readonly ContentStats Empty = new(0, new Dictionary<string, long>());
    }

    /// <summary>Um nível da pilha de recursos do PdfPig (ancestrais da página, página, forms invocados).</summary>
    private sealed class ResourceFrame(DictionaryToken resources, ResourceFrame? parent)
    {
        public DictionaryToken Resources { get; } = resources;

        public ResourceFrame? Parent { get; } = parent;
    }

    private sealed class FrameKeyComparer : IEqualityComparer<(ResourceFrame? Parent, DictionaryToken Resources)>
    {
        public static readonly FrameKeyComparer Instance = new();

        // Por identidade: o mesmo dicionário em pilhas diferentes resolve nomes de forma diferente.
        public bool Equals((ResourceFrame? Parent, DictionaryToken Resources) x, (ResourceFrame? Parent, DictionaryToken Resources) y) =>
            ReferenceEquals(x.Parent, y.Parent) && ReferenceEquals(x.Resources, y.Resources);

        public int GetHashCode((ResourceFrame? Parent, DictionaryToken Resources) key) =>
            HashCode.Combine(
                key.Parent is null ? 0 : RuntimeHelpers.GetHashCode(key.Parent),
                RuntimeHelpers.GetHashCode(key.Resources));
    }
}
