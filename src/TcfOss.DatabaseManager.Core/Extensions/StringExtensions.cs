using System.Diagnostics.CodeAnalysis;
using TcfOss.DatabaseManager.Core.BuiltIn;

namespace TcfOss.DatabaseManager.Core.Extensions;

public static class StringExtensions
{
    [return: NotNullIfNotNull(nameof(value))]
    public static string? EscapeQuotedString(this string? value, char quote)
    {
        return value?.Replace(quote.ToString(), new string(quote, 2), StringComparison.Ordinal);
    }

    [return: NotNullIfNotNull(nameof(value))]
    public static string? EscapeSingleQuotedString(this string? value)
    {
        return EscapeQuotedString(value, CharSymbols.SingleQuote);
    }

    public static string ToIdentifier(this IEnumerable<string?>? parts)
    {
        return string.Join(".", parts?.Where(p => !string.IsNullOrEmpty(p)) ?? []);
    }
}
