using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Tests.ParserTests;

namespace TcfOss.DatabaseManager.Core.Tests.BuiltIn;

public class DataTypeTests : ParserTestsBase<GenericLexer, Parser>
{
    [Theory]
    [InlineData("BOOLEAN", "BOOLEAN")]
    [InlineData("bool", "BOOLEAN")]
    [InlineData("INT", "INT")]
    [InlineData("INTEGER", "INT")]
    [InlineData("bigint", "BIGINT")]
    [InlineData("BigInt", "BIGINT")]
    [InlineData("tinyint", "TINYINT")]
    [InlineData("TinyInt", "TINYINT")]
    [InlineData("NUMERIC", "DECIMAL")]
    [InlineData("Decimal", "DECIMAL")]
    [InlineData("DECIMAL(3)", "DECIMAL(3)")]
    [InlineData("NUMERIC(10,2)", "DECIMAL(10,2)")]
    [InlineData("char(4)", "CHAR(4)")]
    [InlineData("char(0)", "CHAR(0)")]
    [InlineData("varchar(0)", "VARCHAR(0)")]
    [InlineData("character(4)", "CHAR(4)")]
    [InlineData("character varying(4)", "VARCHAR(4)")]
    [InlineData("VarChar(3)", "VARCHAR(3)")]
    [InlineData("NVarchar(12)", "NVARCHAR(12)")]
    [InlineData("text", "TEXT")]
    public static void Simple_Data_Types_To_Canonical(string given, string canonical)
    {
        var parser = new Parser();

        var (expected, actual) = GetExpectedActual(s => parser.DataTypeParser.ParseDataType(s), given, canonical);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void TestEnum()
    {
        var text = "ENUM('a', 'b', 'c')";

        var enumDataType = GetDataType(text) as DataType.Enum;

        Assert.NotNull(enumDataType);

        Assert.Equal(DataTypeClass.Enum, enumDataType.Class);

        Assert.Equal(3, enumDataType.Values.Count);
        Assert.Equal("a", enumDataType.Values[0]);
        Assert.Equal("b", enumDataType.Values[1]);
        Assert.Equal("c", enumDataType.Values[2]);

        Assert.Equal(text, enumDataType.ToSql());
    }

    [Fact]
    public void TestSet()
    {
        var text = "SET('x', 'y', 'z')";
        var setDataType = GetDataType(text) as DataType.Set;

        Assert.NotNull(setDataType);

        Assert.Equal(DataTypeClass.Set, setDataType.Class);

        Assert.Equal(3, setDataType.Values.Count);
        Assert.Equal("x", setDataType.Values[0]);
        Assert.Equal("y", setDataType.Values[1]);
        Assert.Equal("z", setDataType.Values[2]);

        Assert.Equal(text, setDataType.ToSql());
    }

    [Theory]
    [InlineData("BOOLEAN")]
    [InlineData("bool")]
    public void TestBoolean(string givenText)
    {
        var boolDataType = GetDataType(givenText);

        Assert.NotNull(boolDataType);

        Assert.Equal(DataTypeClass.Boolean, boolDataType.Class);
        Assert.Equal("BOOLEAN", boolDataType.ToSql());
    }

    [Theory]
    [InlineData("INT")]
    [InlineData("INTEGER")]
    public void TestIntegerTypes(string givenText)
    {
        var intDataType = GetDataType(givenText);

        Assert.NotNull(intDataType);

        Assert.Equal(DataTypeClass.Integral, intDataType.Class);
        Assert.Equal("INT", intDataType.ToSql());
    }

    [Theory]
    [InlineData("DECIMAL", "DECIMAL")]
    [InlineData("Decimal(3)", "DECIMAL(3)")]
    [InlineData("NUMERIC(10,2)", "DECIMAL(10,2)")]
    public void TestDecimalTypes(string givenText, string expectedSql)
    {
        var dec = GetDataType(givenText);

        Assert.NotNull(dec);
        Assert.Equal(DataTypeClass.ExactDecimal, dec.Class);
        Assert.Equal(expectedSql, dec.ToSql());
    }

    [Theory]
    [InlineData("DOUBLE", "DOUBLE")]
    [InlineData("double(4)", "DOUBLE(4)")]
    [InlineData("Double(5,2)", "DOUBLE(5,2)")]
    [InlineData("FLOAT", "FLOAT")]
    [InlineData("float(7)", "FLOAT(7)")]
    [InlineData("Float(6,3)", "FLOAT(6,3)")]
    public void TestApproximateDecimalTypes(string givenText, string expectedSql)
    {
        var dt = GetDataType(givenText);

        Assert.NotNull(dt);
        Assert.Equal(DataTypeClass.ApproximateDecimal, dt.Class);
        Assert.Equal(expectedSql, dt.ToSql());
    }

    [Theory]
    [InlineData("Char(4)", "CHAR(4)")]
    [InlineData("nchar(4)", "NCHAR(4)")]
    [InlineData("nchar", "NCHAR")]
    [InlineData("Varchar(3)", "VARCHAR(3)")]
    [InlineData("varchar", "VARCHAR")]
    [InlineData("NVarchar(12)", "NVARCHAR(12)")]
    [InlineData("nVaRcHaR", "NVARCHAR")]
    [InlineData("Text", "TEXT")]
    public void TestStringTypes(string givenText, string expectedSql)
    {
        var dt = GetDataType(givenText);

        Assert.NotNull(dt);
        Assert.Equal(DataTypeClass.String, dt.Class);
        Assert.Equal(expectedSql, dt.ToSql());
    }

    [Fact]
    public void TestIsDataTypeKeyword()
    {
        // Avoid cluttering the test explorer: only assert on failure.
        foreach (var row in new IsDataTypeKeywordTests())
        {
            var expectedIsKeyword = row.Data.Item2;
            var actual = new Parser().DataTypeParser.IsDataTypeKeyword(row.Data.Item1);
            if (actual != expectedIsKeyword)
            {
                Assert.Equal(expectedIsKeyword, actual);
            }
        }
    }

    public class IsDataTypeKeywordTests : ExhaustiveKeywordTestData<bool>
    {
        protected override IEnumerable<TheoryDataRow<Keyword, bool>> GetSupportedData()
        {
            foreach (var keyword in DataTypeKeywords.All)
            {
                yield return new TheoryDataRow<Keyword, bool>(keyword, true);
            }
        }

        protected override bool GetDefaultValue()
        {
            return false;
        }
    }

    // [Theory]
    // [InlineData("1", 1, 10, 1)]
    // [InlineData("10", 1, 10, 10)]
    // [InlineData("-10", -10, 10, -10)]
    // [InlineData("+10", -10, 10, 10)]
    // [InlineData("0", 0, uint.MaxValue, 0)]
    // [InlineData("4294967295", 0, uint.MaxValue, uint.MaxValue)]
    // [InlineData("-9223372036854775808", long.MinValue, long.MaxValue, long.MinValue)]
    // [InlineData("9223372036854775807", long.MinValue, long.MaxValue, long.MaxValue)]
    // public void BoundedModifiers_AcceptInclusiveBounds(string sql, long minimum, long maximum, long expected)
    // {
    //     Assert.Equal(expected, ModifierParser.Parse(GetState(sql), minimum, maximum));
    // }

    // [Theory]
    // [InlineData("0", 1, 10)]
    // [InlineData("11", 1, 10)]
    // [InlineData("-11", -10, 10)]
    // [InlineData("4294967296", 0, uint.MaxValue)]
    // [InlineData("999999999999999999999999", 0, uint.MaxValue)]
    // public void BoundedModifiers_RejectOutOfRangeValues(string sql, long minimum, long maximum)
    // {
    //     var exception = Assert.Throws<ParseException.ValueOutOfRange>(() => ModifierParser.Parse(GetState(sql), minimum, maximum));

    //     Assert.Equal(sql, exception.Value);
    //     Assert.Equal("length", exception.Label);
    //     Assert.Equal(minimum, exception.Minimum);
    //     Assert.Equal(maximum, exception.Maximum);
    //     Assert.Contains("^", new ParseException.WithText(exception, null, sql).Message);
    // }

    // [Theory]
    // [InlineData("1.5")]
    // [InlineData("MAX")]
    // [InlineData("-")]
    // public void BoundedModifiers_RejectInvalidSyntax(string sql)
    // {
    //     Assert.Throws<ParseException.ExpectedButFound>(() => ModifierParser.Parse(GetState(sql), 0, 10));
    // }

    // [Fact]
    // public void TypedBoundedModifiers_ReturnRequestedTypes()
    // {
    //     int signed = ModifierParser.ParseInt(GetState("-2147483648"), int.MinValue, int.MaxValue);
    //     uint unsigned = ModifierParser.ParseUInt(GetState("4294967295"), uint.MinValue, uint.MaxValue);

    //     Assert.Equal(int.MinValue, signed);
    //     Assert.Equal(uint.MaxValue, unsigned);
    // }

    // [Theory]
    // [InlineData("2147483648")]
    // [InlineData("-2147483649")]
    // public void BoundedInt_OverflowPreservesModifierContext(string sql)
    // {
    //     var exception = Assert.Throws<ParseException.ValueOutOfRange>(() => ModifierParser.ParseInt(GetState(sql), -1000, 1000));

    //     Assert.Equal("scale", exception.Label);
    //     Assert.Equal(sql, exception.Value);
    //     Assert.Equal(-1000, exception.Minimum);
    //     Assert.Equal(1000, exception.Maximum);
    // }

    // [Theory]
    // [InlineData("4294967296")]
    // public void BoundedUInt_OverflowPreservesModifierContext(string sql)
    // {
    //     var exception = Assert.Throws<ParseException.ValueOutOfRange>(() => ModifierParser.ParseUInt(GetState(sql), 1, 1000));

    //     Assert.Equal("length", exception.Label);
    //     Assert.Equal(sql, exception.Value);
    //     Assert.Equal(1, exception.Minimum);
    //     Assert.Equal(1000, exception.Maximum);
    // }

    [Fact]
    public void DataTypeReferences_PreserveBuiltInAndNamedTypes()
    {
        DataTypeReference builtIn = new DataType.Int();
        Assert.IsType<DataType.Int>(Assert.IsType<DataTypeReference.BuiltIn>(builtIn).DataType);
        Assert.Equal("INT", builtIn.ToSql());

        var named = new DataTypeReference.Named(new ObjectName([new Identifier("app"), new Identifier("mood")]));
        Assert.Equal("app.mood", named.ToSql());
    }

    private static DataType GetDataType(string sql)
    {
        var parser = new Parser();
        var state = GetState(sql);
        return parser.DataTypeParser.ParseDataType(state);
    }

    [Fact]
    public void ParseDataType_NonWordToken_Throws()
    {
        Assert.Throws<ParseException.ExpectedButFound>(() => GetDataType("*"));
    }


    [Theory]
    [InlineData("mood")]
    [InlineData("app.mood")]
    [InlineData("\"Mood\"")]
    [InlineData("app.integer")]
    [InlineData("\"integer\"")]
    public void CoreTypeReferences_AcceptNamedTypes(string sql)
    {
        var parser = new Parser();
        var reference = Assert.IsType<DataTypeReference.Named>(parser.DataTypeParser.ParseDataTypeReference(GetState(sql)));
        var converted = Assert.IsType<DataTypeReference.Named>(parser.DataTypeParser.ParseDataTypeReferenceForConvert(GetState(sql)));

        Assert.Equal(sql, reference.Name.ToSql());
        Assert.Equal(sql, converted.Name.ToSql());
        Assert.NotNull(reference.Name.Source);
        Assert.ThrowsAny<ParseException>(() => parser.DataTypeParser.ParseDataType(GetState(sql)));
    }

    [Theory]
    [InlineData("VARCHAR(MAX)")]
    [InlineData("NUMERIC(10,)")]
    public void InvalidBuiltInReferences_DoNotFallBackToNamed(string sql)
    {
        var parser = new Parser();

        Assert.ThrowsAny<ParseException>(() => parser.DataTypeParser.ParseDataTypeReference(GetState(sql)));
    }

    // private sealed class ModifierParser() : DataTypeParser(new Parser())
    // {
    //     public static long Parse(ParserState state, long minimum, long maximum)
    //     {
    //         return ParseBoundedLong(state, minimum, maximum, "length");
    //     }

    //     public static int ParseInt(ParserState state, int minimum, int maximum)
    //     {
    //         return ParseBoundedInt(state, minimum, maximum, "scale");
    //     }

    //     public static uint ParseUInt(ParserState state, uint minimum, uint maximum)
    //     {
    //         return ParseBoundedUInt(state, minimum, maximum, "length");
    //     }
    // }
}
