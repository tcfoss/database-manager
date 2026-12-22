using System.Globalization;
using System.Text;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Tests;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Tests.IO.Formatting;

public class FormatComponentsTests
{
    [Theory]
    [InlineData("SELECT result.value FROM LATERAL app.expand($1) WITH ORDINALITY AS result (value, ordinal)", "\"result\"")]
    [InlineData("SELECT result.value FROM LATERAL ROWS FROM (app.records() AS (value INT), app.other()) WITH ORDINALITY AS result (value, other, ordinal)", "\"result\"")]
    [InlineData("SELECT result.value FROM LATERAL (SELECT $1 AS original) AS result (value)", "\"result\"")]
    public void FromRelations_FormatAliasColumnsAndRetainFunctionStructure(string sql, string expectedAlias)
    {
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(sql)]);
        Select statement = Assert.IsType<Select>(new PgParser().ParseStatement(state));
        using var writer = new SqlTextWriter(new StringBuilder());

        statement.FormatSql(writer, Helpers.CreateFormatManager());
        string formatted = writer.ToString();

        Assert.Contains("LATERAL ", formatted);
        Assert.Contains($"AS {expectedAlias} (\"value\"", formatted);
        if (sql.Contains("WITH ORDINALITY", StringComparison.Ordinal))
        {
            Assert.Contains("WITH ORDINALITY", formatted);
        }
        Assert.Contains("\"result\".\"value\"", formatted);
        var formattedState = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        Assert.IsType<Select>(new PgParser().ParseStatement(formattedState));
        Assert.True(formattedState.PeekIs<Core.Lexing.Tokens.Eof>());
    }

    [Fact]
    public void RoutineSettingFormatting_DelegatesToSqlForBothVariants()
    {
        var name = new ObjectName([new Identifier("app"), new Identifier("mode")]);
        PgRoutineSetting[] settings =
        [
            new PgRoutineSetting.FromCurrent(name),
            new PgRoutineSetting.ToValues(name, [Value.SingleQuotedString.FromDecoded("it's"), new Value.Number("2", false)])
        ];
        string[] expected = ["SET app.mode FROM CURRENT", "SET app.mode TO 'it''s', 2"];
        for (int index = 0; index < settings.Length; index++)
        {
            using var writer = new SqlTextWriter(new StringBuilder());
            settings[index].FormatSql(writer, Helpers.CreateFormatManager());

            Assert.Equal(expected[index], writer.ToString());
        }
    }

    [Fact]
    public void TriggerArguments_PreserveIdentifierAndLiteralSpelling()
    {
        PgStatementTriggerArgument[] arguments =
        [
            new PgStatementTriggerArgument.Named(new Identifier("plain")),
            new PgStatementTriggerArgument.Named(new Identifier("Quoted", QuoteStyle.Ansi)),
            new PgStatementTriggerArgument.Literal(new Value.Number("1", false)),
            new PgStatementTriggerArgument.Literal(new Value.SingleQuotedString("1")),
            new PgStatementTriggerArgument.Literal(Value.SingleQuotedString.FromDecoded("it's"))
        ];
        string[] expected = ["plain", "\"Quoted\"", "1", "'1'", "'it''s'"];
        for (int index = 0; index < arguments.Length; index++)
        {
            using var writer = new SqlTextWriter(new StringBuilder());
            arguments[index].FormatSql(writer, Helpers.CreateFormatManager());

            Assert.Equal(expected[index], writer.ToString());
            Assert.Equal(expected[index], arguments[index].ToSql());
        }
        var execute = new PgTriggerExecute(new ObjectName(new Identifier("fire")), [.. arguments], false);
        Assert.Equal("EXECUTE FUNCTION fire(plain, \"Quoted\", 1, '1', 'it''s')", execute.ToSql());
    }

    [Theory]
    [InlineData("INSERT")]
    [InlineData("UPDATE")]
    [InlineData("DELETE")]
    [InlineData("TRUNCATE")]
    public void TriggerEventFormatting_DelegatesToSql(string text)
    {
        using var writer = new SqlTextWriter(new StringBuilder());

        TriggerEvent.Parse(text).FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal(text, writer.ToString());
    }

    [Theory]
    [InlineData(false, false, "OLD TABLE rows")]
    [InlineData(false, true, "OLD TABLE AS rows")]
    [InlineData(true, false, "NEW TABLE rows")]
    [InlineData(true, true, "NEW TABLE AS rows")]
    public void TriggerTransitionFormatting_PreservesRowKindAndAs(bool isNew, bool useAs, string expected)
    {
        var relation = new PgTriggerTransitionRelation(isNew, new Identifier("rows"), useAs);
        using var writer = new SqlTextWriter(new StringBuilder());

        relation.FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal(expected, writer.ToString());
    }

    [Fact]
    public void SequenceOptionFormatting_DelegatesToSqlAndUsesInvariantNumbers()
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = culture;
            PgStatementSequenceOption[] options =
            [
                new PgStatementSequenceOption.Start(-1),
                new PgStatementSequenceOption.Start(-1) { UseWith = true },
                new PgStatementSequenceOption.Increment(-2),
                new PgStatementSequenceOption.Increment(-2) { UseBy = true },
                new PgStatementSequenceOption.MinValue(long.MinValue),
                new PgStatementSequenceOption.MinValue(null),
                new PgStatementSequenceOption.MaxValue(-1),
                new PgStatementSequenceOption.MaxValue(null),
                new PgStatementSequenceOption.Cache(2),
                new PgStatementSequenceOption.Cycle(true),
                new PgStatementSequenceOption.Cycle(false)
            ];
            string[] expected =
            [
                "START -1", "START WITH -1", "INCREMENT -2", "INCREMENT BY -2",
                "MINVALUE -9223372036854775808", "NO MINVALUE", "MAXVALUE -1",
                "NO MAXVALUE", "CACHE 2", "CYCLE", "NO CYCLE"
            ];
            for (int index = 0; index < options.Length; index++)
            {
                using var writer = new SqlTextWriter(new StringBuilder());
                options[index].FormatSql(writer, Helpers.CreateFormatManager());
                Assert.Equal(expected[index], writer.ToString());
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Theory]
    [InlineData("app.locale", "\"app\".\"locale\"")]
    [InlineData("\"App\".\"Locale\"", "\"App\".\"Locale\"")]
    [InlineData("\"C\"", "\"C\"")]
    public void ColumnCollations_FormatNamesUsingIdentifierSettings(string collation, string expected)
    {
        using var formatter = Helpers.CreateFormatter();

        string actual = formatter.GetFormatted($"CREATE TABLE items (label TEXT COLLATE {collation} NOT NULL)");

        Assert.Contains("COLLATE " + expected, actual);
    }

    [Theory]
    [InlineData("app.locale", "\"app\".\"locale\"")]
    [InlineData("\"C\"", "\"C\"")]
    [InlineData("\"App\".\"Locale\"", "\"App\".\"Locale\"")]
    public void ExpressionCollations_FormatOperandAndCollationNames(string collation, string expected)
    {
        using var formatter = Helpers.CreateFormatter();

        string actual = formatter.GetFormatted($"SELECT (items.label || 'suffix') COLLATE {collation} FROM items");

        Assert.Contains("(\"items\".\"label\" || 'suffix') COLLATE " + expected, actual);
    }

    [Theory]
    [InlineData("E'it\\'s\\n\\\\'")]
    [InlineData("E'\\u00e9'")]
    public void EscapeStrings_FormattingPreservesRawLiteral(string literal)
    {
        using var formatter = Helpers.CreateFormatter();

        string actual = formatter.GetFormatted("SELECT " + literal);

        Assert.Contains(literal, actual);
    }

    [Theory]
    [InlineData("it''s\\00e9\\\\", null, "U&'it''s\\00e9\\\\'")]
    [InlineData("it''s!00e9!!", '!', "U&'it''s!00e9!!' UESCAPE '!'")]
    public void UnicodeStrings_FormatWithoutRewritingEscapes(string raw, char? escape, string expected)
    {
        var value = new Value.UnicodeString(raw) { EscapeCharacter = escape };
        using var writer = new SqlTextWriter(new StringBuilder());

        ((IWriteSql)value).FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal(expected, writer.ToString());
        Assert.Equal(expected, value.ToSql());
    }

    [Theory]
    [InlineData("B'00101'")]
    [InlineData("X'0aF'")]
    public void BitStrings_FormattingPreservesRadixAndRawDigits(string literal)
    {
        using var formatter = Helpers.CreateFormatter();

        string actual = formatter.GetFormatted("SELECT " + literal);

        Assert.Contains(literal, actual);
    }

    [Theory]
    [InlineData("SELECT $1", "$1")]
    [InlineData("SELECT $001::INT", "$1::INT")]
    [InlineData("SELECT $1 + $2", "$1 + $2")]
    public void PositionalParameters_FormattingKeepsDollarNotation(string sql, string expected)
    {
        using var formatter = Helpers.CreateFormatter();

        string actual = formatter.GetFormatted(sql);

        Assert.Contains(expected, actual);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AtomicRoutineBody_SeparatesHeaderWithoutDuplicatingPreservedNewline(int triviaKind)
    {
        var body = new BeginAtomic([]);
        body.Meta.PreNonSql = triviaKind switch
        {
            0 => null,
            1 => [],
            2 => [new NonSql.Spaces(1)],
            3 => [new NonSql.Newlines()],
            _ => throw new ArgumentOutOfRangeException(nameof(triviaKind))
        };
        var procedure = new CreateProcedure(new ObjectName(new Identifier("routine")), [], body);
        using var writer = new SqlTextWriter(new StringBuilder());

        procedure.FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal("CREATE\nPROCEDURE \"routine\" ()\nBEGIN ATOMIC\nEND", writer.ToString().ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("0x_Ff_01")]
    [InlineData("0O_7_5_5")]
    [InlineData("0B_1_0_1")]
    [InlineData("1_000.2_5")]
    [InlineData(".2_5")]
    [InlineData("1_0e+1_2")]
    public void ExtendedNumbers_FormattingPreservesPrefixAndSeparatorSpelling(string literal)
    {
        using var formatter = Helpers.CreateFormatter();
        string actual = formatter.GetFormatted("SELECT " + literal);
        Assert.Contains(literal, actual);
    }

    [Theory]
    [InlineData("ARRAY[]", "ARRAY[]")]
    [InlineData("ARRAY[[value], [other]]", "ARRAY[[\"value\"], [\"other\"]]")]
    [InlineData("ARRAY[ARRAY[value]]", "ARRAY[ARRAY[\"value\"]]")]
    [InlineData("ARRAY(VALUES (1), (2))", "ARRAY(VALUES (1), (2))")]
    [InlineData("arr[lower:upper][index]", "\"arr\"[\"lower\":\"upper\"][\"index\"]")]
    [InlineData("arr[:][1:][:2]", "\"arr\"[:][1:][:2]")]
    [InlineData("(item).field[1].name", "(\"item\").\"field\"[1].\"name\"")]
    [InlineData("arr[(item).lo:hi]", "\"arr\"[(\"item\").\"lo\":\"hi\"]")]
    [InlineData("ROW(value, 1)", "ROW(\"value\", 1)")]
    [InlineData("ROW(items.*, (item).*)", "ROW(items.*, (\"item\").*)")]
    public void ArrayRowAndCompositeExpressions_FormatRecursively(string sql, string expected)
    {
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(sql)]);
        var expression = new PgParser().ExpressionParser.ParseExpr(state);
        using var writer = new SqlTextWriter(new StringBuilder());

        expression.FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal(expected, writer.ToString().NormalizeWhitespace());
    }

    [Theory]
    [InlineData("doc ->> 'name'", "\"doc\" ->> 'name'")]
    [InlineData("doc ?| ARRAY[key]", "\"doc\" ?| ARRAY[\"key\"]")]
    [InlineData("doc OPERATOR(app.@>) other", "\"doc\" OPERATOR(\"app\".@>) \"other\"")]
    [InlineData("doc OPERATOR(@>) other", "\"doc\" OPERATOR(@>) \"other\"")]
    [InlineData("doc @> ANY(ARRAY[other])", "\"doc\" @> ANY(ARRAY[\"other\"])")]
    [InlineData("@ value", "@ \"value\"")]
    [InlineData("OPERATOR(app.@) value", "OPERATOR(\"app\".@) \"value\"")]
    public void PostgresOperators_FormatOperandsAndSchemaNames(string sql, string expected)
    {
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(sql)]);
        var expression = new PgParser().ExpressionParser.ParseExpr(state);
        using var writer = new SqlTextWriter(new StringBuilder());

        expression.FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal(expected, writer.ToString());
    }

    [Theory]
    [InlineData("INTERVAL '1 day'")]
    [InlineData("INTERVAL(3) '1.234 seconds'")]
    [InlineData("INTERVAL '1-2' YEAR TO MONTH")]
    [InlineData("INTERVAL '2 03:04:05.678' DAY TO SECOND(3)")]
    [InlineData("INTERVAL E'1\\x20day'")]
    [InlineData("INTERVAL $duration$1 day$duration$")]
    public void IntervalLiterals_FormatWithoutLosingModifiersOrLiteralSpelling(string sql)
    {
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(sql)]);
        var expression = new PgParser().ExpressionParser.ParseExpr(state);
        using var writer = new SqlTextWriter(new StringBuilder());

        expression.FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal(sql, writer.ToString());
    }

    [Theory]
    [InlineData("items.left IS DISTINCT FROM items.right", "\"items\".\"left\" IS DISTINCT FROM \"items\".\"right\"")]
    [InlineData("items.left IS NOT DISTINCT FROM items.right", "\"items\".\"left\" IS NOT DISTINCT FROM \"items\".\"right\"")]
    [InlineData("items.value = ANY(ARRAY[items.other])", "\"items\".\"value\" = ANY (ARRAY[\"items\".\"other\"])")]
    [InlineData("items.value <> ALL(ARRAY[items.other])", "\"items\".\"value\" <> ALL (ARRAY[\"items\".\"other\"])")]
    [InlineData("items.value > SOME(ARRAY[items.other])", "\"items\".\"value\" > SOME (ARRAY[\"items\".\"other\"])")]
    public void RemainingComparisons_FormatOperandsRecursively(string sql, string expected)
    {
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(sql)]);
        var expression = new PgParser().ExpressionParser.ParseExpr(state);
        using var writer = new SqlTextWriter(new StringBuilder());

        expression.FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal(expected, writer.ToString());
    }

    [Theory]
    [InlineData(
        "SELECT items.value = ANY(SELECT items.other FROM items)",
        """
        SELECT
            "items"."value" = ANY (
                SELECT
                    "items"."other"
                FROM "items");
        """)]
    [InlineData(
        "SELECT value LIKE ANY(SELECT pattern FROM items)",
        """
        SELECT
            "value" LIKE ANY (
                SELECT
                    "pattern"
                FROM "items");
        """)]
    [InlineData(
        "SELECT value ILIKE SOME((SELECT pattern FROM items))",
        """
        SELECT
            "value" ILIKE SOME (
                (
                    SELECT
                        "pattern"
                    FROM "items"));
        """)]
    public void QuantifiedSubqueries_FormatOperandsRecursively(string sql, string expected)
    {
        using var formatter = Helpers.CreateFormatter();
        var actual = formatter.GetFormatted(sql);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("!", " ESCAPE '!'")]
    [InlineData("''", " ESCAPE ''''")]
    public void PatternEscapeCharacter_FormatsLiteral(string value, string expected)
    {
        var escape = new PatternEscape.Character(value);
        using var writer = new SqlTextWriter(new StringBuilder());

        escape.FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal(expected, writer.ToString());
    }

    [Theory]
    [InlineData("items.stamp AT LOCAL", "\"items\".\"stamp\" AT LOCAL")]
    [InlineData("value BETWEEN SYMMETRIC lower AND upper", "\"value\" BETWEEN SYMMETRIC \"lower\" AND \"upper\"")]
    [InlineData("value NOT BETWEEN ASYMMETRIC lower AND upper", "\"value\" NOT BETWEEN ASYMMETRIC \"lower\" AND \"upper\"")]
    [InlineData("value BETWEEN lower AND upper", "\"value\" BETWEEN \"lower\" AND \"upper\"")]
    [InlineData("items.a ^ items.b", "\"items\".\"a\" ^ \"items\".\"b\"")]
    [InlineData("value LIKE ALL(ARRAY[pattern])", "\"value\" LIKE ALL (ARRAY[\"pattern\"])")]
    [InlineData("value ILIKE SOME(ARRAY[pattern])", "\"value\" ILIKE SOME (ARRAY[\"pattern\"])")]
    [InlineData("value LIKE pattern ESCAPE escape_value", "\"value\" LIKE \"pattern\" ESCAPE \"escape_value\"")]
    [InlineData("value ILIKE pattern ESCAPE '!' || suffix", "\"value\" ILIKE \"pattern\" ESCAPE '!' || \"suffix\"")]
    [InlineData("value SIMILAR TO pattern ESCAPE escape_value", "\"value\" SIMILAR TO \"pattern\" ESCAPE \"escape_value\"")]
    [InlineData("value SIMILAR TO pattern", "\"value\" SIMILAR TO \"pattern\"")]
    [InlineData("value NOT SIMILAR TO pattern", "\"value\" NOT SIMILAR TO \"pattern\"")]
    public void Predicates_FormatOperandsAndModifiers(string sql, string expected)
    {
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(sql)]);
        var expression = new PgParser().ExpressionParser.ParseExpr(state);
        using var writer = new SqlTextWriter(new StringBuilder());

        expression.FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal(expected, writer.ToString());
    }

    [Theory]
    [InlineData("INSERT INTO app.items DEFAULT VALUES RETURNING *", "DEFAULT VALUES RETURNING *")]
    [InlineData("INSERT INTO app.items DEFAULT VALUES ON CONFLICT DO NOTHING", "ON CONFLICT DO NOTHING")]
    [InlineData("INSERT INTO app.items VALUES (1) ON CONFLICT ON CONSTRAINT items_pkey DO NOTHING", "ON CONFLICT ON CONSTRAINT \"items_pkey\" DO NOTHING")]
    [InlineData("INSERT INTO app.items VALUES (1) ON CONFLICT ON CONSTRAINT items_pkey DO UPDATE SET id = excluded.id", "ON CONFLICT ON CONSTRAINT \"items_pkey\" DO UPDATE SET")]
    [InlineData("INSERT INTO app.items AS target (id) OVERRIDING SYSTEM VALUE VALUES (1) ON CONFLICT (id) DO UPDATE SET id = excluded.id WHERE target.id <> excluded.id RETURNING target.*", "OVERRIDING SYSTEM VALUE")]
    [InlineData("INSERT INTO app.items VALUES (1) ON CONFLICT ((app.key(name)) COLLATE app.locale app.text_ops (option = 1)) WHERE app.active(id) DO NOTHING", "COLLATE \"app\".\"locale\" \"app\".\"text_ops\" (\"option\" = 1)")]
    [InlineData("UPDATE app.items SET id = source.id FROM app.source AS source, app.other WHERE items.id = source.id RETURNING items.*", "RETURNING \"items\".*")]
    [InlineData("DELETE FROM app.items USING app.source, app.other WHERE items.id = source.id RETURNING *", "USING \"app\".\"source\", \"app\".\"other\"")]
    public void DmlComponents_FormatAndReparseWithoutLosingClauses(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains("\"app\".\"items\"", formatted);
        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        Assert.IsType<Statement>(new PgParser().ParseStatement(state), exactMatch: false);
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("WITH result AS MATERIALIZED (SELECT id FROM app.items) SELECT id FROM result", "AS MATERIALIZED (")]
    [InlineData("WITH result AS NOT MATERIALIZED (SELECT id FROM app.items) SELECT id FROM result", "AS NOT MATERIALIZED (")]
    [InlineData("WITH result AS MATERIALIZED (VALUES (1)) SELECT column1 FROM result", "AS MATERIALIZED (")]
    [InlineData("WITH changed AS (INSERT INTO app.items DEFAULT VALUES RETURNING id) SELECT id FROM changed", "DEFAULT VALUES RETURNING")]
    [InlineData("WITH changed AS (UPDATE app.items SET id = 1 RETURNING id) SELECT id FROM changed", "UPDATE \"app\".\"items\"")]
    [InlineData("WITH changed AS (DELETE FROM app.items RETURNING id) INSERT INTO app.archive SELECT id FROM changed", "DELETE FROM \"app\".\"items\"")]
    [InlineData("WITH changed AS ( /* lead */ DELETE FROM app.items RETURNING id /* tail */ ) SELECT id FROM changed", "/* tail */")]
    [InlineData("WITH RECURSIVE tree (id) AS (VALUES (1) UNION ALL SELECT id + 1 FROM tree WHERE id < 3) SEARCH DEPTH FIRST BY id SET position CYCLE id SET is_cycle TO 'yes' DEFAULT 'no' USING path SELECT id, position, is_cycle, path FROM tree", "SEARCH DEPTH FIRST BY \"id\" SET \"position\" CYCLE \"id\" SET \"is_cycle\" TO 'yes' DEFAULT 'no' USING \"path\"")]
    public void CteComponents_FormatAndReparseWithoutLosingClauses(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        Assert.IsType<Statement>(new PgParser().ParseStatement(state), exactMatch: false);
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("SELECT COUNT(*) FILTER (WHERE active) FROM items", "FILTER (WHERE \"active\")", Label = "Format aggregate filter")]
    [InlineData("SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY value DESC NULLS LAST) FROM items", "WITHIN GROUP (ORDER BY \"value\" DESC NULLS LAST)", Label = "Format within group")]
    [InlineData("SELECT SUM(value) OVER result FROM items WINDOW result AS (PARTITION BY category ORDER BY id NULLS FIRST)", "WINDOW \"result\" AS (PARTITION BY \"category\" ORDER BY \"id\" NULLS FIRST)", Label = "Format named window")]
    [InlineData("SELECT SUM(value) OVER (base ROWS BETWEEN (offset_value + 1) PRECEDING AND 1 FOLLOWING EXCLUDE TIES) FROM items WINDOW base AS (ORDER BY id)", "OVER (\"base\" ROWS BETWEEN (\"offset_value\" + 1) PRECEDING AND 1 FOLLOWING EXCLUDE TIES)", Label = "Format inherited frame")]
    [InlineData("SELECT SUM(value) OVER (ROWS CURRENT ROW EXCLUDE NO OTHERS) FROM items", "ROWS CURRENT ROW EXCLUDE NO OTHERS", Label = "Format single frame bound")]
    [InlineData("SELECT SUM(value) OVER (ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING) FROM items", "ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING", Label = "Format unbounded bounds")]
    public void AggregateWindows_FormatAndReparseWithoutLosingClauses(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        Assert.IsType<Select>(new PgParser().ParseStatement(state));
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("SELECT 1 FROM app.items AS i LIMIT ALL FOR UPDATE OF i NOWAIT", "LIMIT ALL FOR UPDATE OF \"i\" NOWAIT", Label = "Format unlimited count and lock target")]
    [InlineData("SELECT 1 OFFSET (app.skip_rows())", "OFFSET (\"app\".\"skip_rows\"())", Label = "Format offset expression recursively")]
    [InlineData("SELECT 1 LIMIT (app.count_rows()) OFFSET (app.skip_rows())", "LIMIT (\"app\".\"count_rows\"()) OFFSET (\"app\".\"skip_rows\"())", Label = "Format count and offset recursively")]
    [InlineData("SELECT 1 FETCH NEXT ROW ONLY", "FETCH FIRST ROWS ONLY", Label = "Format implicit fetch count")]
    [InlineData("SELECT id FROM items ORDER BY id OFFSET 2 ROWS FETCH NEXT 3 ROWS WITH TIES", "OFFSET 2 FETCH FIRST 3 ROWS WITH TIES", Label = "Format fetch with ties")]
    [InlineData("SELECT 1 FROM items AS a FOR NO KEY UPDATE OF a NOWAIT FOR KEY SHARE OF a SKIP LOCKED", "FOR NO KEY UPDATE OF \"a\" NOWAIT FOR KEY SHARE OF \"a\" SKIP LOCKED", Label = "Format multiple locks")]
    public void SelectTails_FormatAndReparseWithoutLosingClauses(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        Assert.IsType<Select>(new PgParser().ParseStatement(state));
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("CALL app.run(1, app.compute($1))", "CALL \"app\".\"run\"(1, \"app\".\"compute\"($1))", Label = "Format qualified procedure and argument function")]
    [InlineData("CALL lower('text')", "CALL \"lower\"('text')", Label = "Do not format procedure as built-in function")]
    [InlineData("CALL app.run(value => (1 + 2))", "CALL \"app\".\"run\"(\"value\" => (1 + 2))", Label = "Format named procedure argument")]
    [InlineData("CALL app.run(VARIADIC values_arg => ARRAY[1, 2])", "VARIADIC \"values_arg\" => ARRAY[1, 2]", Label = "Format variadic procedure argument")]
    [InlineData("CREATE PROCEDURE app.run() LANGUAGE SQL BEGIN ATOMIC /* lead */ CALL app.first(1) /* tail */; CALL app.second(NULL); END", "CALL \"app\".\"first\"(1) /* tail */", Label = "Format atomic calls and comments")]
    public void Call_FormatAndReparseIdempotently(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        Assert.IsType<Statement>(new PgParser().ParseStatement(state), exactMatch: false);
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("CREATE TEMP VIEW visible AS SELECT 1", "CREATE TEMP VIEW", false, "TEMP")]
    [InlineData("CREATE TEMPORARY VIEW visible AS SELECT 1 WITH CHECK OPTION", "CREATE TEMPORARY VIEW", false, "TEMPORARY")]
    [InlineData("CREATE RECURSIVE VIEW walk (id) AS SELECT 1 UNION ALL SELECT id FROM walk", "CREATE RECURSIVE VIEW", true, null)]
    [InlineData("CREATE OR REPLACE TEMP RECURSIVE VIEW app.walk (id) WITH (security_invoker = TRUE) AS SELECT 1 UNION ALL SELECT id FROM walk", "CREATE OR REPLACE TEMP RECURSIVE VIEW", true, "TEMP")]
    [InlineData("/* lead */ CREATE TEMPORARY RECURSIVE VIEW \"Walk; --\" (id) AS /* body */ SELECT 1 UNION ALL SELECT id FROM \"Walk; --\"", "CREATE TEMPORARY RECURSIVE VIEW", true, "TEMPORARY")]
    public void OrdinaryViewModifiers_FormatAndReparseIdempotently(string sql, string expectedPrefix, bool recursive, string? temporary)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedPrefix, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var statement = Assert.IsType<CreateView>(new PgParser().ParseStatement(state));
        Assert.Equal(recursive, statement.Recursive);
        Assert.Equal(temporary, statement.TemporaryLabel?.ToSql());
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("CREATE VIEW visible AS SELECT 1")]
    [InlineData("CREATE VIEW visible (id) AS VALUES (1)")]
    [InlineData("CREATE VIEW visible AS WITH seed AS (SELECT 1 AS id) SELECT id FROM seed")]
    [InlineData("CREATE VIEW visible AS (SELECT 1)")]
    public void OrdinaryViewSyntax_QueryBodiesFormatIdempotently(string sql)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        var statement = Assert.IsType<CreateView>(Assert.Single(new PgParser().Parse([.. new PgLexer().Tokenize(formatted)])));
        Assert.False(statement.IfNotExists);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("TEMP")]
    [InlineData("TEMPORARY")]
    public void OrdinaryViewModifiers_FormatTemporaryTablesIdempotently(string modifier)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted($"CREATE {modifier} TABLE items (id INT)");

        Assert.Contains($"CREATE {modifier} TABLE", formatted.NormalizeWhitespace());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Fact]
    public void OrdinaryViewModifiers_FormatAtomicBodyIdempotently()
    {
        const string sql = "CREATE PROCEDURE app.run() LANGUAGE SQL BEGIN ATOMIC CREATE TEMP VIEW visible AS SELECT 1; CREATE TEMP RECURSIVE VIEW walk (id) AS SELECT 1 UNION ALL SELECT id FROM walk; SELECT 2; END";
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains("CREATE TEMP RECURSIVE", formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("CREATE VIEW app.visible AS SELECT id FROM app.items WITH CHECK OPTION")]
    [InlineData("CREATE OR REPLACE VIEW app.visible (id) WITH (security_barrier) AS SELECT id FROM app.items WITH CHECK OPTION")]
    [InlineData("/* lead */ CREATE VIEW v AS /* body */ SELECT 1 WITH CHECK OPTION /* tail */")]
    [InlineData("CREATE VIEW \"v; DROP TABLE items; --\" AS SELECT 1 WITH CHECK OPTION")]
    public void OrdinaryViewCheckOptions_FormatAndReparseIdempotently(string sql)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains("WITH CHECK OPTION", formatted.NormalizeWhitespace());
        Assert.DoesNotContain("WITH CASCADED CHECK OPTION", formatted);
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var statement = Assert.IsType<CreateView>(new PgParser().ParseStatement(state));
        Assert.IsType<Core.Statements.Components.ViewCheckOption.Unspecified>(statement.ViewCheckOption);
        Assert.Equal("WITH CHECK OPTION", statement.ViewCheckOption.ToSql());
        Assert.Contains("\nWITH CHECK OPTION", formatted.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("CREATE VIEW app.visible WITH (security_barrier = TRUE, security_invoker) AS SELECT * FROM app.items", "WITH (\"security_barrier\" = TRUE, \"security_invoker\")")]
    [InlineData("CREATE OR REPLACE VIEW app.visible (id) WITH (check_option = 'local') AS SELECT id FROM app.items WITH LOCAL CHECK OPTION", "WITH LOCAL CHECK OPTION")]
    [InlineData("CREATE VIEW \"v; DROP TABLE items; --\" WITH (\"setting; --\" = 'it''s; opaque') AS SELECT 1", "WITH (\"setting; --\" = 'it''s; opaque')")]
    [InlineData("/* lead */ CREATE VIEW v WITH (security_barrier) AS /* body */ SELECT 1 WITH LOCAL CHECK OPTION /* tail */", "/* tail */")]
    public void OrdinaryViewOptions_FormatAndReparseIdempotently(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var statement = Assert.IsType<CreateView>(new PgParser().ParseStatement(state));
        Assert.NotEmpty(statement.PgOptions!);
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("CREATE MATERIALIZED VIEW summary AS SELECT 1", "CREATE MATERIALIZED VIEW \"summary\"")]
    [InlineData("CREATE MATERIALIZED VIEW IF NOT EXISTS summary (id) AS VALUES (1) WITH NO DATA", "IF NOT EXISTS \"summary\" (\"id\")")]
    [InlineData("CREATE MATERIALIZED VIEW app.summary USING heap WITH (fillfactor = 70, autovacuum_enabled) TABLESPACE fast AS SELECT id FROM app.items WITH DATA", "USING \"heap\" WITH (\"fillfactor\" = 70, \"autovacuum_enabled\") TABLESPACE \"fast\"")]
    [InlineData("CREATE MATERIALIZED VIEW summary WITH (toast.autovacuum_enabled = false) AS SELECT 1", "WITH (\"toast\".\"autovacuum_enabled\" = FALSE)")]
    [InlineData("CREATE MATERIALIZED VIEW summary AS WITH seed (id) AS (SELECT 1) SELECT id FROM seed WITH NO DATA", "WITH NO DATA")]
    [InlineData("CREATE MATERIALIZED VIEW summary AS /* body */ SELECT 1 /* tail */ WITH NO DATA", "/* tail */")]
    [InlineData("CREATE MATERIALIZED VIEW \"summary; DROP TABLE items; --\" WITH (setting = 'it''s; opaque') AS SELECT 1", "\"summary; DROP TABLE items; --\"")]
    public void MaterializedViews_FormatAndReparseIdempotently(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var statement = Assert.IsType<CreateMaterializedView>(new PgParser().ParseStatement(state));
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(statement.ToSql(), new PgParser().ParseStatement(new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(statement.ToSql())])).ToSql());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("REFRESH MATERIALIZED VIEW summary", "REFRESH MATERIALIZED VIEW \"summary\"")]
    [InlineData("REFRESH MATERIALIZED VIEW CONCURRENTLY app.summary", "CONCURRENTLY \"app\".\"summary\"")]
    [InlineData("REFRESH MATERIALIZED VIEW summary WITH DATA", "\"summary\" WITH DATA")]
    [InlineData("REFRESH MATERIALIZED VIEW summary WITH NO DATA", "\"summary\" WITH NO DATA")]
    [InlineData("REFRESH MATERIALIZED VIEW CONCURRENTLY \"App\".\"Summary\" WITH DATA", "CONCURRENTLY \"App\".\"Summary\" WITH DATA")]
    [InlineData("/* lead */ REFRESH MATERIALIZED VIEW summary WITH NO DATA /* tail */", "/* tail */")]
    [InlineData("REFRESH MATERIALIZED VIEW \"summary; DROP TABLE items; --\"", "\"summary; DROP TABLE items; --\"")]
    public void RefreshMaterializedViews_FormatAndReparseIdempotently(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var statement = Assert.IsType<RefreshMaterializedView>(new PgParser().ParseStatement(state));
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(statement, new PgParser().ParseStatement(new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(statement.ToSql())])));
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Fact]
    public void RefreshMaterializedViews_FormatAtomicBodyIdempotently()
    {
        const string sql = "CREATE PROCEDURE app.run() LANGUAGE SQL BEGIN ATOMIC /* lead */ REFRESH MATERIALIZED VIEW app.summary WITH NO DATA /* tail */; SELECT 2; END";
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains("REFRESH MATERIALIZED VIEW \"app\".\"summary\" WITH NO DATA", formatted);
        Assert.Contains("/* lead */", formatted);
        Assert.Contains("/* tail */", formatted);
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var procedure = Assert.IsType<CreateProcedure>(new PgParser().ParseStatement(state));
        Assert.Single(Assert.IsType<BeginAtomic>(procedure.Body).Statements.OfType<RefreshMaterializedView>());
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("DROP MATERIALIZED VIEW summary", "DROP MATERIALIZED VIEW \"summary\"")]
    [InlineData("DROP MATERIALIZED VIEW IF EXISTS app.summary, app.other CASCADE", "IF EXISTS \"app\".\"summary\", \"app\".\"other\" CASCADE")]
    [InlineData("DROP MATERIALIZED VIEW \"App\".\"Summary\" RESTRICT", "\"App\".\"Summary\" RESTRICT")]
    [InlineData("/* lead */ DROP MATERIALIZED VIEW summary CASCADE /* tail */", "/* tail */")]
    [InlineData("DROP MATERIALIZED VIEW \"summary; DROP TABLE items; --\"", "\"summary; DROP TABLE items; --\"")]
    public void DropMaterializedViews_FormatAndReparseIdempotently(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var statement = Assert.IsType<DropObject>(new PgParser().ParseStatement(state));
        Assert.Equal(DroppableObject.MaterializedView, statement.ObjectType);
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(statement, new PgParser().ParseStatement(new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(statement.ToSql())])));
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Fact]
    public void DropMaterializedViews_FormatAtomicBodyIdempotently()
    {
        const string sql = "CREATE PROCEDURE app.run() LANGUAGE SQL BEGIN ATOMIC /* lead */ DROP MATERIALIZED VIEW app.summary, app.other CASCADE /* tail */; SELECT 2; END";
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains("DROP MATERIALIZED VIEW \"app\".\"summary\", \"app\".\"other\" CASCADE", formatted);
        Assert.Contains("/* lead */", formatted);
        Assert.Contains("/* tail */", formatted);
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var procedure = Assert.IsType<CreateProcedure>(new PgParser().ParseStatement(state));
        Assert.Single(Assert.IsType<BeginAtomic>(procedure.Body).Statements.OfType<DropObject>());
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("ALTER MATERIALIZED VIEW app.summary RENAME TO summary_next", "\"app\".\"summary\" RENAME TO \"summary_next\"")]
    [InlineData("ALTER MATERIALIZED VIEW IF EXISTS summary RENAME COLUMN id TO item_id", "IF EXISTS \"summary\" RENAME COLUMN \"id\" TO \"item_id\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary RENAME id TO item_id", "RENAME \"id\" TO \"item_id\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET SCHEMA archive", "SET SCHEMA \"archive\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET TABLESPACE fast", "SET TABLESPACE \"fast\"")]
    [InlineData("ALTER MATERIALIZED VIEW \"App\".\"Summary\" RENAME COLUMN \"Id\" TO \"ItemId\"", "RENAME COLUMN \"Id\" TO \"ItemId\"")]
    [InlineData("/* lead */ ALTER MATERIALIZED VIEW summary RENAME TO summary_next /* tail */", "/* tail */")]
    [InlineData("ALTER MATERIALIZED VIEW summary RENAME TO \"next; DROP TABLE items; --\"", "RENAME TO \"next; DROP TABLE items; --\"")]
    [InlineData("ALTER MATERIALIZED VIEW IF EXISTS app.summary SET (fillfactor = 70, autovacuum_enabled)", "SET (\"fillfactor\" = 70, \"autovacuum_enabled\")")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET (toast.autovacuum_enabled = false)", "SET (\"toast\".\"autovacuum_enabled\" = FALSE)")]
    [InlineData("ALTER MATERIALIZED VIEW summary RESET (fillfactor, toast.autovacuum_enabled)", "RESET (\"fillfactor\", \"toast\".\"autovacuum_enabled\")")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET (\"setting; DROP TABLE items; --\" = 'it''s; opaque')", "SET (\"setting; DROP TABLE items; --\" = 'it''s; opaque')")]
    [InlineData("ALTER MATERIALIZED VIEW summary RESET (\"setting; DROP TABLE items; --\")", "RESET (\"setting; DROP TABLE items; --\")")]
    [InlineData("ALTER MATERIALIZED VIEW IF EXISTS app.summary OWNER TO owner_name", "OWNER TO \"owner_name\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary OWNER TO \"MixedCase\"", "OWNER TO \"MixedCase\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary OWNER TO CURRENT_ROLE", "OWNER TO CURRENT_ROLE")]
    [InlineData("ALTER MATERIALIZED VIEW summary OWNER TO CURRENT_USER", "OWNER TO CURRENT_USER")]
    [InlineData("ALTER MATERIALIZED VIEW summary OWNER TO SESSION_USER", "OWNER TO SESSION_USER")]
    [InlineData("ALTER MATERIALIZED VIEW summary OWNER TO \"CURRENT_USER\"", "OWNER TO \"CURRENT_USER\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary OWNER TO \"role; DROP TABLE items; --\"", "OWNER TO \"role; DROP TABLE items; --\"")]
    [InlineData("ALTER MATERIALIZED VIEW IF EXISTS app.summary SET ACCESS METHOD heap", "SET ACCESS METHOD \"heap\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET ACCESS METHOD \"MixedCase\"", "SET ACCESS METHOD \"MixedCase\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET ACCESS METHOD DEFAULT", "SET ACCESS METHOD DEFAULT")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET ACCESS METHOD \"default\"", "SET ACCESS METHOD \"default\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary CLUSTER ON summary_idx", "CLUSTER ON \"summary_idx\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary CLUSTER ON \"index; DROP TABLE items; --\"", "CLUSTER ON \"index; DROP TABLE items; --\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET WITHOUT CLUSTER", "SET WITHOUT CLUSTER")]
    [InlineData("ALTER MATERIALIZED VIEW summary DEPENDS ON EXTENSION ext", "DEPENDS ON EXTENSION \"ext\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary NO DEPENDS ON EXTENSION \"MixedCase\"", "NO DEPENDS ON EXTENSION \"MixedCase\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER COLUMN id SET STATISTICS 100", "ALTER COLUMN \"id\" SET STATISTICS 100")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER id SET STATISTICS DEFAULT", "ALTER \"id\" SET STATISTICS DEFAULT")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER body SET STORAGE EXTENDED", "ALTER \"body\" SET STORAGE EXTENDED")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER body SET COMPRESSION lz4", "ALTER \"body\" SET COMPRESSION \"lz4\"")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER body SET COMPRESSION DEFAULT", "ALTER \"body\" SET COMPRESSION DEFAULT")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER id SET (n_distinct = -0.5), ALTER id RESET (n_distinct)", "SET (\"n_distinct\" = -0.5), ALTER \"id\" RESET (\"n_distinct\")")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER \"column; DROP TABLE items; --\" SET STATISTICS 100", "ALTER \"column; DROP TABLE items; --\" SET STATISTICS 100")]
    public void AlterMaterializedViews_FormatAndReparseIdempotently(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var statement = Assert.IsType<AlterMaterializedView>(new PgParser().ParseStatement(state));
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(statement, new PgParser().ParseStatement(new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(statement.ToSql())])));
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("SET SCHEMA archive", "SET SCHEMA \"archive\"")]
    [InlineData("SET (fillfactor = 70)", "SET (\"fillfactor\" = 70)")]
    [InlineData("RESET (fillfactor)", "RESET (\"fillfactor\")")]
    [InlineData("OWNER TO owner_name", "OWNER TO \"owner_name\"")]
    [InlineData("OWNER TO CURRENT_ROLE", "OWNER TO CURRENT_ROLE")]
    [InlineData("OWNER TO \"CURRENT_USER\"", "OWNER TO \"CURRENT_USER\"")]
    [InlineData("SET ACCESS METHOD heap", "SET ACCESS METHOD \"heap\"")]
    [InlineData("SET ACCESS METHOD DEFAULT", "SET ACCESS METHOD DEFAULT")]
    [InlineData("CLUSTER ON summary_idx", "CLUSTER ON \"summary_idx\"")]
    [InlineData("SET WITHOUT CLUSTER", "SET WITHOUT CLUSTER")]
    [InlineData("ALTER id SET STATISTICS 100, SET (fillfactor = 70)", "ALTER \"id\" SET STATISTICS 100, SET (\"fillfactor\" = 70)")]
    [InlineData("NO DEPENDS ON EXTENSION ext", "NO DEPENDS ON EXTENSION \"ext\"")]
    public void AlterMaterializedViews_FormatAtomicBodyIdempotently(string clause, string expectedClause)
    {
        string sql = $"CREATE PROCEDURE app.run() LANGUAGE SQL BEGIN ATOMIC /* lead */ ALTER MATERIALIZED VIEW app.summary {clause} /* tail */; SELECT 2; END";
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains($"ALTER MATERIALIZED VIEW \"app\".\"summary\" {expectedClause}", formatted);
        Assert.Contains("/* lead */", formatted);
        Assert.Contains("/* tail */", formatted);
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var procedure = Assert.IsType<CreateProcedure>(new PgParser().ParseStatement(state));
        Assert.Single(Assert.IsType<BeginAtomic>(procedure.Body).Statements.OfType<AlterMaterializedView>());
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("ALTER MATERIALIZED VIEW ALL IN TABLESPACE fast SET TABLESPACE slow", "TABLESPACE \"fast\" SET TABLESPACE \"slow\"")]
    [InlineData("/* lead */ ALTER MATERIALIZED VIEW ALL IN TABLESPACE fast OWNED BY owner_name, CURRENT_USER SET TABLESPACE slow NOWAIT /* tail */", "OWNED BY \"owner_name\", CURRENT_USER SET TABLESPACE \"slow\" NOWAIT")]
    [InlineData("ALTER MATERIALIZED VIEW ALL IN TABLESPACE \"old; space\" OWNED BY \"CURRENT_USER\" SET TABLESPACE \"NewSpace\"", "OWNED BY \"CURRENT_USER\" SET TABLESPACE \"NewSpace\"")]
    public void BulkMaterializedViews_FormatAndReparseIdempotently(string sql, string expectedClause)
    {
        using var formatter = Helpers.CreateFormatter();
        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedClause, formatted.NormalizeWhitespace());
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(formatted)]);
        var statement = Assert.IsType<AlterMaterializedViewsInTablespace>(new PgParser().ParseStatement(state));
        Assert.True(state.ConsumeTokenIs<Core.Lexing.Tokens.Semicolon>());
        Assert.IsType<Core.Lexing.Tokens.Eof>(state.Peek());
        Assert.Equal(statement, new PgParser().ParseStatement(new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg | Core.Parsing.Grammar.PgPl, [.. new PgLexer().Tokenize(statement.ToSql())])));
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("CASE value WHEN pattern, other THEN NULL; ELSE NULL; END CASE", "CASE \"value\"", "WHEN \"pattern\", \"other\" THEN")]
    [InlineData("CASE WHEN value = pattern THEN NULL; ELSE NULL; END CASE", "CASE", "WHEN \"value\" = \"pattern\" THEN")]
    [InlineData("IF value = pattern THEN NULL; ELSIF other = pattern THEN NULL; END IF", "IF \"value\" = \"pattern\" THEN", "ELSIF \"other\" = \"pattern\" THEN")]
    public void ProceduralConditionals_FormatExpressionsRecursively(string conditional, string expectedHeader, string expectedBranch)
    {
        using var formatter = Helpers.CreateFormatter();
        string formatted = formatter.GetFormatted($"BEGIN {conditional}; END");

        Assert.Contains(expectedHeader, formatted);
        Assert.Contains(expectedBranch, formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("<<label>> WHILE source.value > 0 LOOP CALL app.work(); /* closing */ END LOOP label", "label")]
    [InlineData("<<Outer_Label>> WHILE source.value > 0 LOOP CALL app.work(); /* closing */ END LOOP outer_label", "outer_label")]
    public void ProceduralWhile_FormatsConditionAndLoopLabelsRecursively(string sql, string expectedLabel)
    {
        using var formatter = Helpers.CreateFormatter();
        string formatted = formatter.GetFormatted(sql);

        Assert.Contains($"<<\"{expectedLabel}\">>", formatted);
        Assert.Contains("WHILE \"source\".\"value\" > 0 LOOP", formatted);
        Assert.Contains($"END LOOP \"{expectedLabel}\";", formatted);
        Assert.Equal(1, formatted.Split("/* closing */", StringSplitOptions.None).Length - 1);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("SELECT MixedCase FROM App.Items", "\"mixedcase\"", "FROM \"app\".\"items\"")]
    [InlineData("SELECT \"MixedCase\" FROM \"App\".\"Items\"", "\"MixedCase\"", "FROM \"App\".\"Items\"")]
    public void Identifiers_PreserveCaseSemanticsWhenQuoted(string sql, string expectedColumn, string expectedFrom)
    {
        using var formatter = Helpers.CreateFormatter();
        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedColumn, formatted);
        Assert.Contains(expectedFrom, formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("<<Outer_Label>> LOOP CALL app.work(); END LOOP OUTER_LABEL")]
    [InlineData("<<Outer_Label>> BEGIN NULL; END OUTER_LABEL")]
    public void ProceduralLabels_PreserveCaseFoldingWhenQuoted(string sql)
    {
        using var formatter = Helpers.CreateFormatter();
        string formatted = formatter.GetFormatted(sql);

        Assert.Contains("<<\"outer_label\">>", formatted);
        Assert.Contains(" \"outer_label\";", formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("<<Outer_Label>> FOR i IN app.start_value() .. app.end_value() BY app.step() LOOP CALL app.work(i); END LOOP OUTER_LABEL", "FOR \"i\" IN \"app\".\"start_value\"() .. \"app\".\"end_value\"() BY \"app\".\"step\"()")]
    [InlineData("<<Outer_Label>> FOR row_value IN SELECT value FROM app.items LOOP CALL app.work(); END LOOP OUTER_LABEL", "FROM \"app\".\"items\"")]
    [InlineData("<<Outer_Label>> FOR row_value IN EXECUTE app.query_text() USING source.value LOOP CALL app.work(); END LOOP OUTER_LABEL", "EXECUTE \"app\".\"query_text\"() USING \"source\".\"value\"")]
    public void ProceduralFor_FormatsSourceExpressionsAndLabelsRecursively(string sql, string expectedSource)
    {
        using var formatter = Helpers.CreateFormatter();
        string formatted = formatter.GetFormatted(sql);

        Assert.Contains("<<\"outer_label\">>", formatted);
        Assert.Contains(expectedSource, formatted);
        Assert.Contains($"LOOP{Environment.NewLine}", formatted);
        Assert.Contains("END LOOP \"outer_label\";", formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Fact]
    public void ProceduralForeachAndJumps_FormatExpressionsAndLabelsRecursively()
    {
        const string sql = "<<Outer_Label>> FOREACH item SLICE 0 IN ARRAY app.values(source.value) LOOP CONTINUE outer_label WHEN app.ready(); EXIT OUTER_LABEL WHEN app.done(); END LOOP outer_label";
        using var formatter = Helpers.CreateFormatter();
        string formatted = formatter.GetFormatted(sql);

        Assert.Contains("<<\"outer_label\">>", formatted);
        Assert.Contains("FOREACH \"item\" SLICE 0 IN ARRAY \"app\".\"values\"(\"source\".\"value\") LOOP", formatted);
        Assert.Contains("CONTINUE \"outer_label\" WHEN \"app\".\"ready\"()", formatted);
        Assert.Contains("EXIT \"outer_label\" WHEN \"app\".\"done\"()", formatted);
        Assert.Contains("END LOOP \"outer_label\";", formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("PERFORM app.inspect(NEW.id, OLD.id, TG_OP)", "PERFORM", "\"app\".\"inspect\"(\"new\".\"id\", \"old\".\"id\", \"tg_op\")")]
    [InlineData("SELECT source.value INTO STRICT row_value.field FROM app.items AS source", "INTO STRICT \"row_value\".\"field\"", "FROM \"app\".\"items\"")]
    [InlineData("RETURN NEXT NEW.id", "RETURN NEXT", "\"new\".\"id\"")]
    [InlineData("RETURN QUERY SELECT source.value FROM app.items AS source", "RETURN QUERY", "FROM \"app\".\"items\"")]
    public void ProceduralQueriesAndReturns_FormatExpressionsRecursively(string sql, string expectedCommand, string expectedExpression)
    {
        using var formatter = Helpers.CreateFormatter();
        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedCommand, formatted);
        Assert.Contains(expectedExpression, formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("CLOSE ALL", "CLOSE ALL;")]
    [InlineData("CLOSE \"ALL\"", "CLOSE \"ALL\";")]
    [InlineData("CLOSE cursor_name", "CLOSE \"cursor_name\";")]
    public void Close_FormattingDistinguishesAllFromQuotedCursorNames(string sql, string expected)
    {
        static Close ParseSqlClose(string text)
        {
            var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg, [.. new PgLexer().Tokenize(text)]);
            return Assert.IsType<Close>(Assert.Single(new PgParser().Parse(state, null)), exactMatch: false);
        }

        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(ParseSqlClose(sql));

        Assert.Equal(expected, formatted.Trim());
        Assert.Equal(formatted, formatter.GetFormatted(ParseSqlClose(formatted)));
    }

    [Theory]
    [InlineData("UPDATE app.items AS target SET id = 1 WHERE CURRENT OF cursor_name", "\"cursor_name\"")]
    [InlineData("DELETE FROM app.items AS target WHERE CURRENT OF \"ALL\"", "\"ALL\"")]
    public void PositionedDml_FormatsCursorNamesAsIdentifiers(string sql, string expectedCursor)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains($"CURRENT OF {expectedCursor}", formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("BEGIN WORK READ ONLY", "BEGIN WORK READ ONLY;")]
    [InlineData("START TRANSACTION ISOLATION LEVEL SERIALIZABLE READ ONLY DEFERRABLE", "START TRANSACTION ISOLATION LEVEL SERIALIZABLE, READ ONLY, DEFERRABLE;")]
    [InlineData("END WORK AND NO CHAIN", "END WORK AND NO CHAIN;")]
    [InlineData("ABORT TRANSACTION", "ABORT TRANSACTION;")]
    public void SqlTransactionLifecycle_FormatsStartsAndAliases(string sql, string expected)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Equal(expected, formatted.Trim());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("SAVEPOINT checkpoint", "SAVEPOINT \"checkpoint\";")]
    [InlineData("RELEASE checkpoint", "RELEASE \"checkpoint\";")]
    [InlineData("RELEASE SAVEPOINT \"Checkpoint\"", "RELEASE SAVEPOINT \"Checkpoint\";")]
    [InlineData("ROLLBACK WORK TO SAVEPOINT checkpoint", "ROLLBACK WORK TO SAVEPOINT \"checkpoint\";")]
    [InlineData("ROLLBACK TO \"SAVEPOINT\"", "ROLLBACK TO \"SAVEPOINT\";")]
    public void SqlSavepoints_FormatNamesAsIdentifiers(string sql, string expected)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Equal(expected, formatted.Trim());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE READ ONLY DEFERRABLE", "SET TRANSACTION ISOLATION LEVEL SERIALIZABLE, READ ONLY, DEFERRABLE;")]
    [InlineData("SET SESSION CHARACTERISTICS AS TRANSACTION READ WRITE NOT DEFERRABLE", "SET SESSION CHARACTERISTICS AS TRANSACTION READ WRITE, NOT DEFERRABLE;")]
    [InlineData("SET TRANSACTION SNAPSHOT 'snapshot''id'", "SET TRANSACTION SNAPSHOT 'snapshot''id';")]
    public void SqlTransactionCharacteristics_FormatModesAndSnapshotLiterals(string sql, string expected)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Equal(expected, formatted.Trim());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("SET CONSTRAINTS ALL DEFERRED", "SET CONSTRAINTS ALL DEFERRED;")]
    [InlineData("SET CONSTRAINTS \"ALL\" IMMEDIATE", "SET CONSTRAINTS \"ALL\" IMMEDIATE;")]
    [InlineData("SET CONSTRAINTS app.fk_orders, fk_items DEFERRED", "SET CONSTRAINTS \"app\".\"fk_orders\", \"fk_items\" DEFERRED;")]
    public void SqlConstraintTiming_FormatsNamesWithoutTreatingAllAsAnIdentifier(string sql, string expected)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Equal(expected, formatted.Trim());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("PREPARE TRANSACTION 'Work.Tx'", "PREPARE TRANSACTION 'Work.Tx';")]
    [InlineData("COMMIT PREPARED 'transaction''id'", "COMMIT PREPARED 'transaction''id';")]
    [InlineData("ROLLBACK PREPARED $id$transaction'id$id$", "ROLLBACK PREPARED $id$transaction'id$id$;")]
    public void SqlTwoPhaseTransactions_FormatIdsAsStringLiterals(string sql, string expected)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Equal(expected, formatted.Trim());
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("DECLARE copied app.items.id%TYPE; BEGIN NULL; END", "\"app\".\"items\".\"id\"%TYPE")]
    [InlineData("DECLARE rows app.items%rowtype[]; BEGIN NULL; END", "\"app\".\"items\"%ROWTYPE[]")]
    [InlineData("DECLARE copied $1%TYPE; BEGIN NULL; END", "$1%TYPE")]
    public void ProceduralAnchoredDeclarations_FormatNamesButNotParameterPlaceholders(string sql, string expectedType)
    {
        using var formatter = Helpers.CreateFormatter();

        string formatted = formatter.GetFormatted(sql);

        Assert.Contains(expectedType, formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("CURRENT_DATE", "CURRENT_DATE")]
    [InlineData("CURRENT_TIME", "CURRENT_TIME")]
    [InlineData("CURRENT_TIMESTAMP", "CURRENT_TIMESTAMP")]
    [InlineData("LOCALTIME", "LOCALTIME")]
    [InlineData("LOCALTIMESTAMP", "LOCALTIMESTAMP")]
    [InlineData("CURRENT_ROLE", "CURRENT_ROLE")]
    [InlineData("CURRENT_USER", "CURRENT_USER")]
    [InlineData("SESSION_USER", "SESSION_USER")]
    [InlineData("SYSTEM_USER", "SYSTEM_USER")]
    [InlineData("USER", "USER")]
    [InlineData("CURRENT_CATALOG", "CURRENT_CATALOG")]
    [InlineData("CURRENT_SCHEMA", "CURRENT_SCHEMA")]
    [InlineData("current_role", "current_role")]
    [InlineData("LOCALTIME(3)", "LOCALTIME(3)")]
    [InlineData("LOCALTIMESTAMP(3)", "LOCALTIMESTAMP(3)")]
    [InlineData("GREATEST(1, 2)", "GREATEST(1, 2)")]
    [InlineData("LEAST(1, 2)", "LEAST(1, 2)")]
    [InlineData("\"current_role\"", "\"current_role\"")]
    [InlineData("\"current_role\"()", "\"current_role\"()")]
    [InlineData("app.current_role", "\"app\".\"current_role\"")]
    [InlineData("app.current_role()", "\"app\".\"current_role\"()")]
    public void KeywordFunctions_FormatWithoutChangingTheirSyntax(string sql, string expected)
    {
        var state = new Core.Parsing.ParserState(Core.Parsing.Grammar.Pg, [.. new PgLexer().Tokenize(sql)]);
        var expression = new PgParser().ExpressionParser.ParseExpr(state);
        using var writer = new SqlTextWriter(new StringBuilder());

        expression.FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal(expected, writer.ToString());
        using var formatter = Helpers.CreateFormatter();
        string formatted = formatter.GetFormatted($"SELECT {sql}");
        Assert.Contains(expected, formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("\"current_role\"", "\"current_role\"")]
    [InlineData("\"current_role\"()", "\"current_role\"()")]
    [InlineData("\"coalesce\"(1, 2)", "\"coalesce\"(1, 2)")]
    [InlineData("\"ordinary\"()", "ordinary()")]
    public void KeywordNames_RemainQuotedWhenRemovingOptionalIdentifierQuotes(string sql, string expected)
    {
        using var formatter = Helpers.CreateFormatter(
            formatSettings: new FormattingSettings { Quoting = IdentifierQuotationHandling.OnlyIfSpecial });

        string formatted = formatter.GetFormatted($"SELECT {sql}");

        Assert.Contains(expected, formatted);
        Assert.Equal(formatted, formatter.GetFormatted(formatted));
    }

    [Theory]
    [InlineData("LIKE")]
    [InlineData("ELEMENT")]
    public void BaseTypeReferences_FormattingPreservesSuppliedOriginalSql(string optionName)
    {
        var type = new DataTypeReference.Named(new ObjectName([new Identifier("app"), new Identifier("widget")]));
        const string originalSql = "app /* original spelling */ . widget";
        PgStatementBaseTypeOption.TypeReference option = optionName == "LIKE"
            ? new PgStatementBaseTypeOption.Like(type)
            : new PgStatementBaseTypeOption.Element(type);
        option = option with { OriginalValueSql = originalSql };
        using var writer = new SqlTextWriter(new StringBuilder());

        option.FormatSql(writer, Helpers.CreateFormatManager());

        Assert.Equal($"{optionName} = {originalSql}", writer.ToString());
    }
}
