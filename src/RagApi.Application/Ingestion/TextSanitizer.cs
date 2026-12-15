using System.Globalization;
using System.Text;
using RagApi.Application.Domain;

namespace RagApi.Application.Ingestion;

/// <summary>
/// Limpa texto vindo do atacante (conteúdo do PDF e nome do arquivo) antes de chegar ao banco e aos logs.
/// </summary>
public static class TextSanitizer
{
    public const string DefaultFileName = "documento.pdf";

    /// <summary>
    /// Remove caracteres de controle (categoria Cc, inclusive U+0000, que o Postgres recusa em <c>text</c>),
    /// mantendo <c>\t</c>, <c>\n</c> e <c>\r</c>, e troca surrogates isolados (UTF-16 inválido, recusado
    /// pelo Npgsql) por U+FFFD.
    /// </summary>
    public static string SanitizeText(string text) => Sanitize(text, keepWhitespaceControls: true);

    /// <summary>
    /// Mesma limpeza do texto, mas também sem tab, quebras e separadores de linha (evita log injection) e sem
    /// caracteres de formatação invisíveis (categoria Cf: RLO, zero-width), que disfarçam a extensão do nome.
    /// Truncado em <see cref="Document.MaxFileNameLength"/> sem partir um par de surrogates. Vazio → nome padrão.
    /// O nome é só metadado: nunca é usado como caminho (invariante I2).
    /// </summary>
    public static string SanitizeFileName(string? fileName)
    {
        var sanitized = Sanitize(fileName ?? string.Empty, keepWhitespaceControls: false).Trim();
        if (sanitized.Length > Document.MaxFileNameLength)
        {
            var length = char.IsHighSurrogate(sanitized[Document.MaxFileNameLength - 1])
                ? Document.MaxFileNameLength - 1
                : Document.MaxFileNameLength;
            sanitized = sanitized[..length].TrimEnd();
        }

        return sanitized.Length == 0 ? DefaultFileName : sanitized;
    }

    /// <summary>Corta em no máximo <paramref name="maxLength"/> unidades UTF-16 sem partir um par de surrogates.</summary>
    public static string Truncate(string value, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 1);
        if (value.Length <= maxLength)
        {
            return value;
        }

        var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return value[..length];
    }

    private static string Sanitize(string value, bool keepWhitespaceControls)
    {
        var builder = new StringBuilder(value.Length);

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];

            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                builder.Append(c).Append(value[i + 1]);
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                builder.Append('�');
            }
            else if (keepWhitespaceControls ? !char.IsControl(c) || c is '\t' or '\n' or '\r' : IsAllowedInFileName(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static bool IsAllowedInFileName(char c) =>
        CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
}
