using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Lexing.Tokens;
using TcfOss.DatabaseManager.Core.Parsing;

namespace TcfOss.DatabaseManager.Core.Tests.ParserTests;

// ReSharper disable once ClassNeverInstantiated.Global
public class ValueParserTests : ParserTestsBase<GenericLexer, Parser>
{
    [Theory]
    [InlineData("TRUE")]
    [InlineData("FALSE")]
    [InlineData("NULL")]
    [InlineData("3")]
    [InlineData("3.14")]
    [InlineData("3L")]
    [InlineData("'astring'")]
    [InlineData("N'anationalstring'")]
    [InlineData("X'4F2A'")]
    public static void ParseValue_TextMatch(string sql)
    {
        var (expected, actual) = GetExpectedActual(ValueParser.ParseValue, sql);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("$$a dollar quoted string$$", "a dollar quoted string")]
    [InlineData("$tag$a tagged dollar quoted string$tag$", "a tagged dollar quoted string")]
    [InlineData("'a quoted string'", "a quoted string")]
    [InlineData("'it''s'", "it''s")]
    [InlineData("E'it\\x27s'", "it''s")]
    [InlineData("U&'it\\0027s'", "it''s")]
    [InlineData("$$it's$$", "it''s")]
    public static void ParseLiteralString_Match(string sql, string expected)
    {
        var state = GetState(sql);

        Assert.Equal(expected, ValueParser.ParseLiteralString(state));
    }

    [Theory]
    [InlineData("3", null)]
    [InlineData("3.14", null)]
    [InlineData("SELECT", null)]
    [InlineData("  ", "end of input")]
    public static void ParseLiteralString_Fail(string sql, string? found)
    {
        var state = GetState(sql);

        var exception = Assert.Throws<ParseException.ExpectedButFound>(() => ValueParser.ParseLiteralString(state));
        var expectedTemplate = "Expected {0}. Found {1}.";
        found = found == null
            ? sql.Trim().Split(' ')[0]
            : found.Italic();
        var expectedMessage = string.Format(expectedTemplate, "literal_string".Italic(), found);
        Assert.Equal(expectedMessage, exception.Message);
    }

    [Theory]
    [InlineData("$$a dollar quoted string$$", "a dollar quoted string")]
    [InlineData("$tag$a tagged dollar quoted string$tag$", "a tagged dollar quoted string")]
    [InlineData("'a quoted string'", "a quoted string")]
    [InlineData("rawstring", "rawstring")]
    [InlineData("SELECT", "SELECT")]
    [InlineData("'a''''b'", "a''''b")]
    [InlineData("E'a\\x27\\x27b'", "a''''b")]
    [InlineData("U&'a\\0027\\0027b'", "a''''b")]
    [InlineData("$$a''b$$", "a''''b")]
    public static void ParseLiteralStringOptionalQuotes_Match(string sql, string expected)
    {
        var state = GetState(sql);

        Assert.Equal(expected, ValueParser.ParseLiteralStringOptionalQuotes(state));
    }

    [Theory]
    [InlineData("3", null)]
    [InlineData("3.14", null)]
    [InlineData("  ", "end of input")]
    public static void ParseLiteralStringOptionalQuotes_Fail(string sql, string? found)
    {
        var state = GetState(sql);

        var exception = Assert.Throws<ParseException.ExpectedButFound>(() => ValueParser.ParseLiteralStringOptionalQuotes(state));
        var expectedTemplate = "Expected {0}. Found {1}.";
        found = found == null
            ? sql.Trim().Split(' ')[0]
            : found.Italic();
        var expectedMessage = string.Format(expectedTemplate, "literal_string".Italic(), found);
        Assert.Equal(expectedMessage, exception.Message);
    }

    [Theory]
    [InlineData("2", 2)]
    [InlineData("9", 9)]
    [InlineData("0", 0)]
    [InlineData("4294967295", uint.MaxValue)]
    public static void ParseLiteralUInt_Match(string sql, uint expected)
    {
        var state = GetState(sql);

        Assert.Equal(expected, ValueParser.ParseLiteralUInt(state));
    }

    [Theory]
    [InlineData("3.24")]
    [InlineData("SELECT")]
    [InlineData("'string'")]
    public static void ParseLiteralUInt_Fail(string sql)
    {
        var state = GetState(sql);

        var exception = Assert.Throws<ParseException.ExpectedButFound>(() => ValueParser.ParseLiteralUInt(state));
        var expectedTemplate = "Expected {0}. Found {1}.";
        var found = sql.StartsWith('-') ? "-" : sql;
        var expectedMessage = string.Format(expectedTemplate, "literal_int".Italic(), found);
        Assert.Equal(expectedMessage, exception.Message);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("-3", -3)]
    [InlineData("+3", 3)]
    [InlineData("- 3", -3)]
    [InlineData("-2147483648", int.MinValue)]
    [InlineData("2147483647", int.MaxValue)]
    public void ParseLiteralInt_Match(string sql, int expected)
    {
        Assert.Equal(expected, ValueParser.ParseLiteralInt(GetState(sql)));
    }

    [Theory]
    [InlineData("0", 0L)]
    [InlineData("-3", -3L)]
    [InlineData("+3", 3L)]
    [InlineData("-9223372036854775808", long.MinValue)]
    [InlineData("9223372036854775807", long.MaxValue)]
    public void ParseLiteralLong_Match(string sql, long expected)
    {
        Assert.Equal(expected, ValueParser.ParseLiteralLong(GetState(sql)));
    }

    [Theory]
    [InlineData("0", 0UL)]
    [InlineData("18446744073709551615", ulong.MaxValue)]
    public void ParseLiteralULong_Match(string sql, ulong expected)
    {
        Assert.Equal(expected, ValueParser.ParseLiteralULong(GetState(sql)));
    }

    [Theory]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    [InlineData("999999999999999999999999")]
    public void ParseLiteralInt_Overflow(string sql)
    {
        var exception = Assert.Throws<ParseException.ValueOutOfRange>(() => ValueParser.ParseLiteralInt(GetState(sql)));

        Assert.Equal(sql, exception.Value);
        Assert.Equal(int.MinValue, exception.Minimum);
        Assert.Equal(int.MaxValue, exception.Maximum);
    }

    [Theory]
    [InlineData("4294967296")]
    public void ParseLiteralUInt_OutOfRange(string sql)
    {
        var exception = Assert.Throws<ParseException.ValueOutOfRange>(() => ValueParser.ParseLiteralUInt(GetState(sql)));

        Assert.Equal(sql, exception.Value);
        Assert.Equal(0, exception.Minimum);
        Assert.Equal(uint.MaxValue, exception.Maximum);
    }

    [Theory]
    [InlineData("+3")]
    [InlineData("-3")]
    [InlineData("+ 3")]
    [InlineData("- 3")]
    public void UnsignedIntegerLiterals_RejectSeparateSignTokens(string sql)
    {
        var uintState = GetState(sql);
        var ulongState = GetState(sql);

        Assert.Throws<ParseException.ExpectedButFound>(() => ValueParser.ParseLiteralUInt(uintState));
        Assert.Throws<ParseException.ExpectedButFound>(() => ValueParser.ParseLiteralULong(ulongState));
        Assert.IsType<NumericLiteral>(uintState.Peek());
        Assert.IsType<NumericLiteral>(ulongState.Peek());
    }

    [Theory]
    [InlineData("9223372036854775808")]
    [InlineData("-9223372036854775809")]
    public void ParseLiteralLong_Overflow(string sql)
    {
        var exception = Assert.Throws<ParseException.ValueOutOfRange>(() => ValueParser.ParseLiteralLong(GetState(sql)));

        Assert.Equal(sql, exception.Value);
        Assert.Equal(long.MinValue, exception.Minimum);
        Assert.Equal(long.MaxValue, exception.Maximum);
    }

    [Theory]
    [InlineData("3.24")]
    [InlineData("SELECT")]
    [InlineData("'string'")]
    [InlineData("+")]
    [InlineData("-")]
    [InlineData("-+3")]
    public void SignedIntegerLiterals_RejectInvalidSyntax(string sql)
    {
        Assert.Throws<ParseException.ExpectedButFound>(() => ValueParser.ParseLiteralInt(GetState(sql)));
        Assert.Throws<ParseException.ExpectedButFound>(() => ValueParser.ParseLiteralLong(GetState(sql)));
    }

    [Theory]
    [InlineData("+3", 3)]
    [InlineData("-3", -3)]
    public void SignedNumericTokens_AreInterpretedByTryParse(string text, int expected)
    {
        var token = new NumericLiteral(text) { Location = default };

        Assert.Equal(expected, ValueParser.ParseLiteralInt(new ParserState(Grammar.All, [token])));
        Assert.Equal(expected, ValueParser.ParseLiteralLong(new ParserState(Grammar.All, [token])));
    }

    [Theory]
    [InlineData("3", false, 3)]
    [InlineData("3L", true, 3)]
    [InlineData("1234789123", false, 1234789123)]
    [InlineData("1234789123L", true, 1234789123)]
    public static void ParseLiteralNumbers(string sql, bool isLong, int number)
    {
        var state = GetState(sql);

        var actual = ValueParser.ParseValue(state);
        var expected = new Value.Number(sql.EndsWith('L') ? sql[..^1] : sql, isLong);
        Assert.Equal(expected, actual);

        var actualAsNumber = actual as Value.Number;
        Assert.NotNull(actualAsNumber);

        Assert.Equal(number, actualAsNumber.AsInt());
    }

    [Fact]
    public static void Parse_LiteralNumber_TooBig_ReturnNull()
    {
        var state = GetState("9223372036854775808L");

        var actual = ValueParser.ParseValue(state);
        var expected = new Value.Number("9223372036854775808", true);

        Assert.Equal(expected, actual);

        var actualAsNumber = actual as Value.Number;
        Assert.NotNull(actualAsNumber);

        Assert.Null(actualAsNumber.AsInt());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Number_CachesDecimalTextWithoutChangingEqualityHashOrJson(bool isLong)
    {
        var number = new Value.Number("0x_Ff_01", isLong);
        var uncached = new Value.Number(number.Value, isLong);
        string json = Serialization.ToJson(number);
        string systemJson = System.Text.Json.JsonSerializer.Serialize(number);
        string sql = number.ToSql();
        int hash = number.GetHashCode();
        HashSet<Value> values = [number];

        string decimalText = number.DecimalText;

        Assert.Equal("65281", decimalText);
        Assert.Same(decimalText, number.DecimalText);
        Assert.Equal(65281, number.AsInt());
        Assert.Equal(uncached, number);
        Assert.Equal((Value)uncached, number);
        Assert.Equal(hash, number.GetHashCode());
        Assert.Contains(uncached, values);
        Assert.NotEqual(number, new Value.Number("65281", isLong));
        Assert.NotEqual(number, new Value.Number(number.Value, !isLong));
        Assert.False(number.Equals((Value.Number?)null));
        Assert.Equal(sql, number.ToSql());
        Assert.Equal(json, Serialization.ToJson(number));
        Assert.Equal(systemJson, System.Text.Json.JsonSerializer.Serialize(number));
        Assert.DoesNotContain("DecimalText", json, StringComparison.Ordinal);
        Assert.DoesNotContain("DecimalText", systemJson, StringComparison.Ordinal);

        var restored = Serialization.FromJson<Value.Number>(json);
        Assert.Equal(number, restored);
        Assert.Equal(decimalText, restored.DecimalText);
        var systemRestored = System.Text.Json.JsonSerializer.Deserialize<Value.Number>(systemJson);
        Assert.NotNull(systemRestored);
        Assert.Equal(number, systemRestored);
        Assert.Equal(decimalText, systemRestored.DecimalText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Number_RecordCopiesPreserveLongFlagAndRecomputeChangedText(bool isLong)
    {
        var original = new Value.Number("0x10", isLong);
        Assert.Equal("16", original.DecimalText);

        var unchanged = original with { };
        var changedText = original with { Value = "0b1_00000" };
        var changedFlag = original with { IsLong = !isLong };

        Assert.Equal(original, unchanged);
        Assert.Equal(isLong, unchanged.IsLong);
        Assert.Equal(original.ToSql(), unchanged.ToSql());
        Assert.Equal("16", unchanged.DecimalText);
        Assert.Equal(isLong, changedText.IsLong);
        Assert.Equal("32", changedText.DecimalText);
        Assert.Equal(32, changedText.AsInt());
        Assert.Equal(isLong ? "0b1_00000L" : "0b1_00000", changedText.ToSql());
        Assert.Equal(!isLong, changedFlag.IsLong);
        Assert.NotEqual(original, changedFlag);
        Assert.Equal("16", changedFlag.DecimalText);
        Assert.Equal("16", original.DecimalText);
        Assert.Equal(isLong, original.IsLong);
    }

    [Fact]
    public void Number_EqualityPreservesRuntimeTypeContract()
    {
        var number = new Value.Number("0x10", true);
        Value.Number derived = new DerivedNumber("0x10", true);
        Value.Number otherDerived = new DerivedNumber("0x10", true);
        int hash = derived.GetHashCode();

        Assert.Equal("16", derived.DecimalText);
        Assert.False(number.Equals(derived));
        Assert.False(derived.Equals(number));
        Assert.False(((Value)number).Equals(derived));
        Assert.False(((Value)derived).Equals(number));
        Assert.Equal(otherDerived, derived);
        Assert.Equal(hash, derived.GetHashCode());
        Assert.Equal(otherDerived.GetHashCode(), derived.GetHashCode());
    }

    [Theory]
    [InlineData("+0xAf", "175", 175)]
    [InlineData("-0XAF", "-175", -175)]
    [InlineData("+0o17", "15", 15)]
    [InlineData("-0O17", "-15", -15)]
    [InlineData("+0b11", "3", 3)]
    [InlineData("-0B11", "-3", -3)]
    public void Number_SignedRadixTextIsConvertedWithoutChangingSql(string text, string expectedDecimal, int expected)
    {
        var number = new Value.Number(text, false);

        Assert.Equal(expectedDecimal, number.DecimalText);
        Assert.Equal(expected, number.AsInt());
        Assert.Equal(text, number.ToSql());
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("0x")]
    [InlineData("-0x")]
    [InlineData("0q12")]
    [InlineData("0.5")]
    [InlineData("0xg")]
    [InlineData("0xG")]
    [InlineData("0x:")]
    [InlineData("0x/")]
    [InlineData("0o8")]
    [InlineData("0b2")]
    public void Number_UnrecognizedNumericTextIsPreservedAndCannotBeConvertedToInt(string text)
    {
        var number = new Value.Number(text, false);

        Assert.Equal(text, number.DecimalText);
        Assert.Null(number.AsInt());
        Assert.Equal(text, number.ToSql());
    }

    [Theory]
    [InlineData("1", 1, 10, 1)]
    [InlineData("10", 1, 10, 10)]
    [InlineData("-10", -10, 10, -10)]
    [InlineData("+10", -10, 10, 10)]
    [InlineData("0", 0, uint.MaxValue, 0)]
    [InlineData("4294967295", 0, uint.MaxValue, uint.MaxValue)]
    [InlineData("-9223372036854775808", long.MinValue, long.MaxValue, long.MinValue)]
    [InlineData("9223372036854775807", long.MinValue, long.MaxValue, long.MaxValue)]
    public void BoundedModifiers_AcceptInclusiveBounds(string sql, long minimum, long maximum, long expected)
    {
        Assert.Equal(expected, ValueParser.ParseBoundedLong(GetState(sql), minimum, maximum));
    }

    [Theory]
    [InlineData("0", 1, 10)]
    [InlineData("11", 1, 10)]
    [InlineData("-11", -10, 10)]
    [InlineData("4294967296", 0, uint.MaxValue)]
    [InlineData("999999999999999999999999", 0, uint.MaxValue)]
    public void BoundedModifiers_RejectOutOfRangeValues(string sql, long minimum, long maximum)
    {
        var exception = Assert.Throws<ParseException.ValueOutOfRange>(() => ValueParser.ParseBoundedLong(GetState(sql), minimum, maximum, "length"));

        Assert.Equal(sql, exception.Value);
        Assert.Equal("length", exception.Label);
        Assert.Equal(minimum, exception.Minimum);
        Assert.Equal(maximum, exception.Maximum);
        Assert.Contains("^", new ParseException.WithText(exception, null, sql).Message);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("MAX")]
    [InlineData("-")]
    public void BoundedModifiers_RejectInvalidSyntax(string sql)
    {
        Assert.Throws<ParseException.ExpectedButFound>(() => ValueParser.ParseBoundedLong(GetState(sql), 0, 10));
    }

    [Fact]
    public void TypedBoundedModifiers_ReturnRequestedTypes()
    {
        int signed = ValueParser.ParseBoundedInt(GetState("-2147483648"), int.MinValue, int.MaxValue);
        uint unsigned = ValueParser.ParseBoundedUInt(GetState("4294967295"), uint.MinValue, uint.MaxValue);

        Assert.Equal(int.MinValue, signed);
        Assert.Equal(uint.MaxValue, unsigned);
    }

    [Theory]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    public void BoundedInt_OverflowPreservesModifierContext(string sql)
    {
        var exception = Assert.Throws<ParseException.ValueOutOfRange>(() => ValueParser.ParseBoundedInt(GetState(sql), -1000, 1000, "scale"));

        Assert.Equal("scale", exception.Label);
        Assert.Equal(sql, exception.Value);
        Assert.Equal(-1000, exception.Minimum);
        Assert.Equal(1000, exception.Maximum);
    }

    [Theory]
    [InlineData("4294967296")]
    public void BoundedUInt_OverflowPreservesModifierContext(string sql)
    {
        var exception = Assert.Throws<ParseException.ValueOutOfRange>(() => ValueParser.ParseBoundedUInt(GetState(sql), 1, 1000, false, "length"));

        Assert.Equal("length", exception.Label);
        Assert.Equal(sql, exception.Value);
        Assert.Equal(1, exception.Minimum);
        Assert.Equal(1000, exception.Maximum);
    }

    [Theory]
    [InlineData("TRUE", true)]
    [InlineData("yes", true)]
    [InlineData("ON", true)]
    [InlineData("1", true)]
    [InlineData("'true'", true)]
    [InlineData("'1'", true)]
    [InlineData("E'Y\\x45S'", true)]
    [InlineData("FALSE", false)]
    [InlineData("no", false)]
    [InlineData("OFF", false)]
    [InlineData("0", false)]
    [InlineData("'false'", false)]
    [InlineData("'0'", false)]
    public void ParseLiteralBooleanExtended_Match(string sql, bool expected)
    {
        var state = GetState(sql);

        bool value = ValueParser.ParseLiteralBooleanExtended(state, out Token textToken);

        Assert.Equal(expected, value);
        Assert.Equal(sql, textToken.ToString());
        Assert.IsType<Eof>(state.Peek());
    }

    [Theory]
    [InlineData("2")]
    [InlineData("1.0")]
    [InlineData("perhaps")]
    [InlineData("NULL")]
    [InlineData("''")]
    [InlineData("")]
    public void ParseLiteralBooleanExtended_RejectsInvalidValues(string sql)
    {
        Assert.ThrowsAny<ParseException>(() => ValueParser.ParseLiteralBooleanExtended(GetState(sql), out _));
    }

    [Theory]
    [InlineData("++1")]
    [InlineData("+-1")]
    [InlineData("-+1")]
    [InlineData("--1")]
    public void BoundedIntegers_RejectMultipleSigns(string sql)
    {
        Assert.ThrowsAny<ParseException>(() => ValueParser.ParseBoundedInt(GetState(sql), -10, 10));
        Assert.ThrowsAny<ParseException>(() => ValueParser.ParseBoundedLong(GetState(sql), -10, 10));
        Assert.ThrowsAny<ParseException>(() => ValueParser.ParseBoundedUInt(GetState(sql), 0, 10, true));
    }

    [Fact]
    public void BoundedUInt_UnaryPlusIsOptionalAndRetainsOverflowLocation()
    {
        Assert.Equal(10u, ValueParser.ParseBoundedUInt(GetState("+10"), 1, 10, true));
        Assert.Throws<ParseException.ExpectedButFound>(() => ValueParser.ParseBoundedUInt(GetState("+10"), 1, 10));
        const string sql = "+4294967296";
        var error = Assert.Throws<ParseException.ValueOutOfRange>(() =>
            ValueParser.ParseBoundedUInt(GetState(sql), 1, 10, true, "length"));
        Assert.Equal("length", error.Label);
        Assert.Contains("\n^", new ParseException.WithText(error, null, sql).Message);
    }

    [Theory]
    [InlineData("+8", "8")]
    [InlineData("-16", "-16")]
    [InlineData("-3.50", "-3.50")]
    public void ParseValue_AcceptsSignedNumbers(string sql, string expected)
    {
        var state = GetState(sql);

        var value = Assert.IsType<Value.Number>(ValueParser.ParseValue(state));

        Assert.Equal(expected, value.GetDecodedText());
        Assert.IsType<Eof>(state.Peek());
    }

    [Theory]
    [InlineData("+TRUE")]
    [InlineData("-'text'")]
    [InlineData("++1")]
    [InlineData("+-1")]
    public void ParseValue_RejectsSignedNonNumbersAndMultipleSigns(string sql)
    {
        Assert.ThrowsAny<ParseException>(() => ValueParser.ParseValue(GetState(sql)));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("'it''s'", "it's")]
    [InlineData("E'\\x55'", "U")]
    [InlineData("U&'\\0055'", "U")]
    [InlineData("$$it's$$", "it's")]
    public void ParseStringValueOptionalQuotes_RetainsLiteralAndDecodesText(string sql, string expected)
    {
        var state = GetState(sql);

        Value.StringBasedValue value = ValueParser.ParseStringValueOptionalQuotes(state);

        Assert.Equal(expected, value.GetDecodedText());
        Assert.IsType<Eof>(state.Peek());
        if (sql.StartsWith("E'", StringComparison.Ordinal))
        {
            Assert.IsType<Value.EscapeString>(value);
        }
        if (sql.StartsWith("U&'", StringComparison.Ordinal))
        {
            Assert.IsType<Value.UnicodeString>(value);
        }
    }

    [Theory]
    [InlineData("'it''s'", "it's")]
    [InlineData("N'it''s'", "it's")]
    [InlineData("'a''''b'", "a''b")]
    [InlineData("N'a''''b'", "a''b")]
    [InlineData("12", "12")]
    [InlineData("E'\\x55'", "U")]
    [InlineData("U&'\\0055'", "U")]
    [InlineData("$$a''b$$", "a''b")]
    public void ParsedStringBasedValues_DecodeThroughBaseContract(string sql, string expected)
    {
        var value = Assert.IsType<Value.StringBasedValue>(ValueParser.ParseValue(GetState(sql)), exactMatch: false);

        Assert.Equal(expected, value.GetDecodedText());
    }

    [Theory]
    [InlineData("'it''s'", "it''s")]
    [InlineData("N'a''''b'", "a''''b")]
    [InlineData(@"'a\\b'", @"a\\b")]
    [InlineData(@"N'a\\b'", @"a\\b")]
    [InlineData(@"'it\'s'", @"it\'s")]
    public void ParseValue_RetainsEncodedContentsAndEmitsThemVerbatim(string sql, string encoded)
    {
        var value = Assert.IsType<Value.StringBasedValue>(ValueParser.ParseValue(GetState(sql)), exactMatch: false);

        Assert.Equal(encoded, value.Value);
        Assert.Equal(sql, value.ToSql());
        Assert.Equal($"'{encoded}'", new Value.SingleQuotedString(encoded).ToSql());
        Assert.Equal($"N'{encoded}'", new Value.NationalStringLiteral(encoded).ToSql());
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("it's", "it''s")]
    [InlineData("a''b", "a''''b")]
    [InlineData(@"a\'b", @"a\''b")]
    public void StringFactories_EncodeDecodedTextExplicitly(string decoded, string encoded)
    {
        Value.SingleQuotedString ordinary = Value.SingleQuotedString.FromDecoded(decoded);
        Value.NationalStringLiteral national = Value.NationalStringLiteral.FromDecoded(decoded);

        Assert.Equal(encoded, ordinary.Value);
        Assert.Equal(encoded, national.Value);
        Assert.Equal($"'{encoded}'", ordinary.ToSql());
        Assert.Equal($"N'{encoded}'", national.ToSql());
        Assert.Equal(decoded, ordinary.GetDecodedText());
        Assert.Equal(decoded, national.GetDecodedText());
    }

    private record DerivedNumber(string Value, bool IsLong) : Value.Number(Value, IsLong);
}
