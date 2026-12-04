using System.Text;
using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.MySql.DatabaseObjects;

internal static class StringLiteralEncodingHelpers
{
    public static Value.SingleQuotedString FromDecoded(string text)
    {
        return new Value.SingleQuotedString(Encode(text));
    }

    public static string Normalize(string text)
    {
        return Encode(Decode(text));
    }

    public static string Decode(string text)
    {
        var result = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char current = text[i];
            if (current == '\'' && i + 1 < text.Length && text[i + 1] == '\'')
            {
                i++;
                result.Append('\'');
            }
            else if (current == '\\' && i + 1 < text.Length)
            {
                char escaped = text[++i];
                if (escaped is '%' or '_')
                {
                    result.Append('\\');
                }
                result.Append(escaped switch
                {
                    '0' => '\0',
                    'b' => '\b',
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    'Z' => '\u001a',
                    _ => escaped
                });
            }
            else
            {
                result.Append(current);
            }
        }
        return result.ToString();
    }

    public static string Encode(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            result.Append(character switch
            {
                '\0' => "\\0",
                '\b' => "\\b",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\u001a' => "\\Z",
                '\\' => "\\\\",
                '\'' => "\\'",
                _ => character.ToString()
            });
        }
        return result.ToString();
    }
}
