using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Tests.ParserTests;
using TcfOss.DatabaseManager.MsSql.Lexing;
using TcfOss.DatabaseManager.MsSql.Parsing;

namespace TcfOss.DatabaseManager.MsSql.Tests.ParserTests;

public class MsControlFlowParserTests : ParserTestsBase<MsLexer, MsParser>
{
    [Theory]
    [InlineData("DECLARE @i INT", Label = "Single, no default")]
    [InlineData("DECLARE @i INT = 0", Label = "Single, with default")]
    [InlineData("DECLARE @a INT, @b INT", Label = "Two, no defaults")]
    [InlineData("DECLARE @a INT = 1, @b VARCHAR(10) = 'x'", Label = "Two, mixed types and defaults")]
    public void Declare_TextMatch(string text)
    {
        var (expected, actual) = GetExpectedActual(text, expectedSql: text, normalizeExpectedWhitespace: true, normalizeActualWhitespace: true);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Declare_NonVarName_Throws()
    {
        var ex = Assert.Throws<ParseException.ExpectedButFound>(() => ParseStatements("DECLARE nonvar INT"));
        Assert.Contains("local variable", ex.Message);
    }

    [Theory]
    [InlineData("SET @x = 1", Label = "Numeric literal")]
    [InlineData("SET @x = @y + 1", Label = "Expression with variable")]
    [InlineData("SET @x = 'hello'", Label = "String literal")]
    public void Set_TextMatch(string text)
    {
        var (expected, actual) = GetExpectedActual(text, expectedSql: text, normalizeExpectedWhitespace: true, normalizeActualWhitespace: true);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("IF @x = 1 SET @y = 2", Label = "Simple IF, single statement")]
    [InlineData("IF @x = 1 SET @y = 2 ELSE SET @y = 3", Label = "IF / ELSE")]
    [InlineData("IF @x = 1 BEGIN SET @y = 2; SET @z = 3; END", Label = "IF with BEGIN/END block")]
    [InlineData("IF @x = 1 BEGIN SET @y = 2; END ELSE BEGIN SET @y = 3; END", Label = "IF/ELSE with BEGIN/END")]
    public void If_TextMatch(string text)
    {
        var (expected, actual) = GetExpectedActual(text, expectedSql: text, normalizeExpectedWhitespace: true, normalizeActualWhitespace: true);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("WHILE @i < 10 SET @i = @i + 1", Label = "Simple WHILE")]
    [InlineData("WHILE @i < 10 BEGIN SET @i = @i + 1; END", Label = "WHILE with BEGIN/END")]
    [InlineData("WHILE @i < 10 BEGIN IF @i = 5 BREAK; SET @i = @i + 1; END", Label = "WHILE with BREAK")]
    [InlineData("WHILE @i < 10 BEGIN IF @i = 5 CONTINUE; SET @i = @i + 1; END", Label = "WHILE with CONTINUE")]
    public void While_TextMatch(string text)
    {
        var (expected, actual) = GetExpectedActual(text, expectedSql: text, normalizeExpectedWhitespace: true, normalizeActualWhitespace: true);
        Assert.Equal(expected, actual);
        var statement = Assert.IsType<While.Ms>(ParseStatement(text));
        Statement[] statements = [statement];
        Assert.Equal(statements, Serialization.FromJson<Statement[]>(Serialization.ToJson(statements)));
    }

    [Theory]
    [InlineData("WHILE @condition < 10 SET @target = @source")]
    [InlineData("WHILE @condition < 10 BEGIN SET @target = @source; END")]
    public void While_ReferencesIncludeConditionAndBody(string text)
    {
        var statement = Assert.IsType<While.Ms>(ParseStatement(text));

        var references = statement.GetReferencedItems(new ReferencedItemsManager
        { Filters = ObjectNameFilters.Variable, BlockScopedVariables = false })
            .SelectMany(item => item.Identifiers)
            .Select(identifier => identifier.Name)
            .ToArray();

        Assert.Equal(["condition", "source"], references);
    }

    [Fact]
    public void Continue_RemainsTheUnlabeledUnconditionalMsSqlVariant()
    {
        Assert.IsType<Continue>(ParseStatement("CONTINUE"));
        Assert.ThrowsAny<ParseException>(() => ParseStatements("CONTINUE label"));
        Assert.ThrowsAny<ParseException>(() => ParseStatements("CONTINUE WHEN 1 = 1"));
    }

    [Theory]
    [InlineData("RETURN", Label = "Bare RETURN")]
    [InlineData("RETURN 0", Label = "RETURN literal")]
    [InlineData("RETURN @x", Label = "RETURN variable")]
    [InlineData("RETURN @x + 1", Label = "RETURN expression")]
    public void Return_TextMatch(string text)
    {
        var (expected, actual) = GetExpectedActual(text, expectedSql: text, normalizeExpectedWhitespace: true, normalizeActualWhitespace: true);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ProcedureBody_FullRoundTrip()
    {
        var text = """
        BEGIN
            DECLARE @i INT = 0, @sum INT = 0;
            WHILE @i < 10
            BEGIN
                IF @i = 5 BREAK;
                IF @i = 3
                BEGIN
                    SET @i = @i + 1; CONTINUE;
                END;

                SET @sum = @sum + @i;
                SET @i = @i + 1;
            END;
            IF @sum > 0 SET @sum = @sum * 2 ELSE SET @sum = -1;
            RETURN @sum;
        END
        """;
        var (expected, actual) = GetExpectedActual(text, expectedSql: text, normalizeExpectedWhitespace: true, normalizeActualWhitespace: true);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("WHILE 1 = 1 PRINT 1")]
    [InlineData("WHILE 1 = 1 BEGIN PRINT 1; BREAK; END")]
    public void While_InlineVariantRoundTripsJson(string sql)
    {
        var statement = Assert.IsType<While.Ms>(ParseStatement(sql));
        Statement[] statements = [statement];
        Assert.Equal(statements, Serialization.FromJson<Statement[]>(Serialization.ToJson(statements)));
    }

    [Theory]
    [InlineData("WHILE 1 = 1 LOOP SELECT 1; END LOOP")]
    [InlineData("WHILE 1 = 1 DO SELECT 1; END WHILE")]
    public void While_RejectsBlockedDialectSyntax(string sql)
    {
        Assert.ThrowsAny<ParseException>(() => ParseStatements(sql));
    }

    [Theory]
    [InlineData("FETCH cursor_one")]
    [InlineData("FETCH FROM cursor_one INTO @target")]
    [InlineData("FETCH NEXT FROM cursor_one INTO @target")]
    [InlineData("FETCH PRIOR FROM cursor_one")]
    [InlineData("FETCH FIRST FROM cursor_one")]
    [InlineData("FETCH LAST FROM cursor_one")]
    [InlineData("FETCH ABSOLUTE @offset FROM cursor_one INTO @target")]
    [InlineData("FETCH RELATIVE -2 FROM GLOBAL cursor_one")]
    [InlineData("CLOSE GLOBAL cursor_one")]
    public void CursorStatements_PreserveDirectionScopeAndOptionalTargets(string sql)
    {
        var statement = Assert.IsType<Statement>(ParseStatement(sql), exactMatch: false);

        Assert.Equal(sql, statement.ToSql());
        Assert.Equal(statement, ParseStatement(Format(statement)));
        Statement[] statements = [statement];
        Assert.Equal(statements, Serialization.FromJson<Statement[]>(Serialization.ToJson(statements)));
    }

    [Theory]
    [InlineData("FETCH NEXT cursor_one")]
    [InlineData("FETCH ABSOLUTE FROM cursor_one")]
    [InlineData("FETCH FORWARD 2 FROM cursor_one")]
    [InlineData("CLOSE 1")]
    public void CursorStatements_RejectUnsupportedDirectionsAndMissingCountsOrConnectors(string sql)
    {
        Assert.ThrowsAny<ParseException>(() => ParseStatements(sql));
    }
}
