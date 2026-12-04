using System.Globalization;
using System.Numerics;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Lexing.Tokens;

namespace TcfOss.DatabaseManager.Core.Parsing;

public class ValueParser
{
    public static Value ParseValue(ParserState state)
    {
        if (state.Peek() is Plus or Minus)
        {
            return ParseNumericValue(state);
        }
        Token token = state.Next();

        return token switch
        {
            Word w => w.Keyword switch
            {
                Keyword.TRUE => new Value.Boolean(true),
                Keyword.FALSE => new Value.Boolean(false),
                Keyword.NULL => new Value.Null(),
                _ => throw ParserState.ExpectedCategoryException("literal_value", token)
            },
            NumericLiteral n => new Value.Number(n.Value, n.IsLong),
            StringLiteral sl => new Value.SingleQuotedString(sl.Value),
            EscapeStringLiteral sl => ParseEscapeString(sl),
            UnicodeStringLiteral sl => ParseUnicodeString(sl),
            DollarQuotedStringLiteral sl => new Value.DollarQuotedString(sl.Value) { Tag = sl.Tag },
            NationalStringLiteral nsl => new Value.NationalStringLiteral(nsl.Value),
            HexStringLiteral hsl => new Value.HexString(hsl.Value),
            BitStringLiteral bit => ParseBitString(bit),
            _ => throw ParserState.ExpectedCategoryException("literal_value", token),
        };
    }

    public static Value ParseNumericValue(ParserState state)
    {
        Token token = state.Next();
        switch (token)
        {
            case NumericLiteral nLit:
                return new Value.Number(nLit.Value, nLit.IsLong);
            case Plus:
                if (state.Peek() is NumericLiteral nPlus)
                {
                    state.Next();
                    return new Value.Number(nPlus.Value, nPlus.IsLong);
                }
                break;
            case Minus:
                if (state.Peek() is NumericLiteral nMinus)
                {
                    state.Next();
                    return new Value.Number($"-{nMinus.Value}", nMinus.IsLong);
                }
                break;
        }
        throw ParserState.ExpectedCategoryException("numeric_value", token);
    }

    public static Value.StringBasedValue ParseStringValue(ParserState state)
    {
        Token token = state.Peek();
        return ParseValue(state) switch
        {
            Value.SingleQuotedString value => value,
            Value.EscapeString value => value,
            Value.UnicodeString value => value,
            Value.DollarQuotedString value => value,
            _ => throw ParserState.ExpectedCategoryException("literal_string", token)
        };
    }

    public static Value.StringBasedValue ParseStringValueOptionalQuotes(ParserState state)
    {
        if (state.Peek() is Word { QuoteStyle: QuoteStyle.None, Sigil: SigilKind.None } word)
        {
            state.Next();
            return new Value.SingleQuotedString(word.Value);
        }
        return ParseStringValue(state);
    }

    /// <summary>Returns encoded contents suitable for an ordinary single-quoted SQL literal.</summary>
    public static string ParseLiteralString(ParserState state)
    {
        Token token = state.Next();

        return token switch
        {
            StringLiteral s => s.Value,
            EscapeStringLiteral s => Value.SingleQuotedString.FromDecoded(ParseEscapeString(s).DecodedValue).Value,
            UnicodeStringLiteral s => Value.SingleQuotedString.FromDecoded(ParseUnicodeString(s).DecodedValue).Value,
            DollarQuotedStringLiteral s => Value.SingleQuotedString.FromDecoded(s.Value).Value,
            _ => throw ParserState.ExpectedCategoryException("literal_string", token)
        };
    }

    /// <inheritdoc cref="ParseLiteralString"/>
    public static string ParseLiteralStringOptionalQuotes(ParserState state)
    {
        Token token = state.Next();

        return token switch
        {
            Word { QuoteStyle: QuoteStyle.None, Sigil: SigilKind.None } word => word.Value,
            StringLiteral s => s.Value,
            EscapeStringLiteral s => Value.SingleQuotedString.FromDecoded(ParseEscapeString(s).DecodedValue).Value,
            UnicodeStringLiteral s => Value.SingleQuotedString.FromDecoded(ParseUnicodeString(s).DecodedValue).Value,
            DollarQuotedStringLiteral s => Value.SingleQuotedString.FromDecoded(s.Value).Value,
            _ => throw ParserState.ExpectedCategoryException("literal_string", token)
        };
    }

    private static Value.EscapeString ParseEscapeString(EscapeStringLiteral token)
    {
        var value = new Value.EscapeString(token.Value);
        try
        {
            _ = value.DecodedValue;
        }
        catch (FormatException)
        {
            throw ParserState.ExpectedCategoryException("escape_string", token);
        }
        return value;
    }

    private static Value.UnicodeString ParseUnicodeString(UnicodeStringLiteral token)
    {
        var value = new Value.UnicodeString(token.Value) { EscapeCharacter = token.EscapeCharacter };
        try
        {
            _ = value.DecodedValue;
        }
        catch (FormatException)
        {
            throw ParserState.ExpectedCategoryException("unicode_string", token);
        }
        return value;
    }

    private static Value.BitString ParseBitString(BitStringLiteral token)
    {
        foreach (char digit in token.Value)
        {
            if (token.IsHexadecimal ? !char.IsAsciiHexDigit(digit) : digit is not ('0' or '1'))
            {
                throw ParserState.ExpectedCategoryException("bit_string", token);
            }
        }
        return new Value.BitString(token.Value, token.IsHexadecimal);
    }

    private static (string Text, Token Start) ParseIntegerText(ParserState state, string category)
    {
        Token token = state.Next();
        Token start = token;
        string sign = "";
        if (token is Plus or Minus)
        {
            sign = token.ToString()!;
            token = state.Next();
        }
        if (token is not NumericLiteral number)
        {
            throw ParserState.ExpectedCategoryException(category, token);
        }
        string text = number.GetDecimalText();
        return (sign.Length == 0 ? text : string.Concat(sign, text), start);
    }

    public static int ParseLiteralInt(ParserState state)
    {
        (string text, Token token) = ParseIntegerText(state, "literal_int");
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            return value;
        }
        throw IntegerParseFailure(text, token, "literal_int", int.MinValue, int.MaxValue);
    }

    public static uint ParseLiteralUInt(ParserState state, bool allowUnaryPlus)
    {
        Token token = state.Next();
        if (allowUnaryPlus && token is Plus)
        {
            token = state.Next();
        }
        if (token is not NumericLiteral number)
        {
            throw ParserState.ExpectedCategoryException("literal_int", token);
        }
        string text = number.GetDecimalText();
        if (uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value))
        {
            return value;
        }
        throw IntegerParseFailure(text, token, "literal_int", uint.MinValue, uint.MaxValue);
    }

    public static uint ParseLiteralUInt(ParserState state)
    {
        return ParseLiteralUInt(state, false);
    }

    public static long ParseLiteralLong(ParserState state)
    {
        (string text, Token token) = ParseIntegerText(state, "literal_long");
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
        {
            return value;
        }
        throw IntegerParseFailure(text, token, "literal_long", long.MinValue, long.MaxValue);
    }

    public static ulong ParseLiteralULong(ParserState state)
    {
        Token token = state.Next();
        if (token is NumericLiteral number && ulong.TryParse(number.GetDecimalText(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong value))
        {
            return value;
        }
        throw ParserState.ExpectedCategoryException("literal_long", token);
    }

    public static int ParseBoundedInt(ParserState state, int min = 0, int max = int.MaxValue, string label = "precision")
    {
        return ParseBoundedInteger(state, ParseLiteralInt, min, max, label);
    }

    public static uint ParseBoundedUInt(ParserState state, uint min = 0, uint max = uint.MaxValue, bool allowUnaryPlus = false, string label = "precision")
    {
        return ParseBoundedInteger(state, inner => ParseLiteralUInt(inner, allowUnaryPlus), min, max, label);
    }

    public static long ParseBoundedLong(ParserState state, long min = 0, long max = long.MaxValue, string label = "precision")
    {
        return ParseBoundedInteger(state, ParseLiteralLong, min, max, label);
    }

    private static T ParseBoundedInteger<T>(ParserState state, Func<ParserState, T> parse, T min, T max, string label)
        where T : struct, IBinaryInteger<T>
    {
        Token first = state.Peek();
        T value;
        try
        {
            value = parse(state);
        }
        catch (ParseException.ValueOutOfRange exception)
        {
            throw new ParseException.ValueOutOfRange(label, exception.Value, long.CreateChecked(min), long.CreateChecked(max), first.Location);
        }
        if (value < min || value > max)
        {
            throw new ParseException.ValueOutOfRange(label, value.ToString(null, CultureInfo.InvariantCulture), long.CreateChecked(min), long.CreateChecked(max), first.Location);
        }
        return value;
    }

    /// <summary>
    /// <code><![CDATA[
    /// TRUE | YES | 1 | ON |
    ///     FALSE | NO | 0 | OFF
    /// ]]>
    /// </summary>
    /// <remarks>Accepts the literals case-insensitively, with or without quotation marks</remarks>
    public static bool ParseLiteralBooleanExtended(ParserState state, out Token token)
    {
        token = state.Peek();
        string text;

        if (token is NumericLiteral number)
        {
            state.Next();
            text = number.GetDecimalText();
        }
        else
        {
            text = ParseLiteralStringOptionalQuotes(state);
        }

        bool result = text.ToUpperInvariant() switch
        {
            "TRUE" or "YES" or "1" or "ON" => true,
            "FALSE" or "NO" or "0" or "OFF" => false,
            _ => throw ParserState.ExpectedCategoryException("literal_boolean", token)
        };

        return result;
    }

    private static ParseException IntegerParseFailure(string text, Token token, string category, long minimum, long maximum)
    {
        return BigInteger.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            ? new ParseException.ValueOutOfRange("integer", text, minimum, maximum, token.Location)
            : ParserState.ExpectedCategoryException(category, token);
    }


}
