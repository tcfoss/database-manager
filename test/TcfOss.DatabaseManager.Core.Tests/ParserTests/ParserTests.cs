using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Core.Tests.ParserTests;

// ReSharper disable once ClassNeverInstantiated.Global
public class ParserTests : ParserTestsBase<GenericLexer, Parser>
{
    /* Select - Joins */
    [Theory]
    [InlineData("SELECT * FROM mytable", Label = "SELECT from table")]
    [InlineData("SELECT * FROM table1", Label = "SELECT single table")]
    [InlineData("SELECT a + b, a - b, a * b, a / b FROM table1 AS t1 INNER JOIN table2 AS t2 ON t1.a = t2.id LEFT OUTER JOIN table3 AS t3 ON t2.b = t3.id", Label = "SELECT left outer join")]
    [InlineData("SELECT a + b, a - b, a * b, a / b FROM table1 AS t1 INNER JOIN table2 AS t2 ON t1.a = t2.id RIGHT OUTER JOIN table3 AS t3 ON t2.b = t3.id", Label = "SELECT right outer join")]
    [InlineData("SELECT a + b, a - b, a * b, a / b FROM table1 AS t1 INNER JOIN table2 AS t2 ON t1.a = t2.id FULL OUTER JOIN table3 AS t3 ON t2.b = t3.id", Label = "SELECT full outer join")]
    [InlineData("SELECT a.*, b.* FROM table1 AS a INNER JOIN table2 AS b ON a.id = b.id WHERE a.name >= 'Jones' OR b.category IN (1, 2, 5) AND b.name <= 'Smith'", Label = "SELECT joins and filters")]
    [InlineData("SELECT a.*, b.* FROM table1 AS a INNER JOIN table2 AS b ON a.id = b.id WHERE (a.name >= 'Jones' OR b.category IN (1, 2, 5)) AND b.name <= 'Smith'", Label = "SELECT grouped join filters")]
    [InlineData("SELECT a.*, b.* FROM table1 AS a CROSS JOIN table2 AS b", Label = "SELECT cross join")]
    [InlineData("SELECT a.*, b.* FROM table1 AS a CROSS APPLY table2 AS b", Label = "SELECT cross apply")]
    [InlineData("SELECT a.*, b.* FROM table1 AS a OUTER APPLY table2 AS b", Label = "SELECT outer apply")]
    [InlineData("SELECT a.*, b.* FROM table1 AS a CROSS APPLY (SELECT col1, col2 FROM table_2) AS b", Label = "SELECT apply subquery")]
    [InlineData("SELECT a.*, b.* FROM table1 AS a NATURAL INNER JOIN table2 AS b", Label = "SELECT natural join")]
    [InlineData("SELECT a.*, b.* FROM table1 AS a INNER JOIN table2 AS b USING (id, name)", Label = "SELECT join using columns")]
    [InlineData("SELECT a, b FROM (SELECT a, b FROM mytable)", Label = "SELECT subquery from")]
    public static void Statement_SelectJoins_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    /* Select - Into */
    [Theory]
    [InlineData("SELECT a INTO myvar FROM old_table", Label = "SELECT into variable")]
    [InlineData("SELECT a, b INTO var1, var2 FROM old_table", Label = "SELECT into variables")]
    [InlineData("SELECT a, b INTO new_table FROM old_table", Label = "SELECT into table")]
    [InlineData("SELECT a, b INTO new_table FROM old_table WHERE a > 10", Label = "SELECT into table with where")]
    [InlineData("SELECT a, b INTO new_table FROM old_table WHERE a > 10 ORDER BY b DESC", Label = "SELECT into table with order")]
    [InlineData("SELECT a, b INTO new_schema.new_table FROM old_table", Label = "SELECT into qualified table")]
    [InlineData("SELECT a, b INTO new_schema.new_table FROM old_table WHERE a > 10", Label = "SELECT qualified into with where")]
    [InlineData("SELECT a, b INTO new_schema.new_table FROM old_table WHERE a > 10 ORDER BY b DESC", Label = "SELECT qualified into with order")]
    [InlineData("SELECT a, b INTO OUTFILE 'output.txt' FROM old_table", Label = "SELECT into outfile before from")]
    [InlineData("SELECT a FROM old_table INTO myvar", Label = "SELECT into trailing variable")]
    [InlineData("SELECT a, b FROM old_table INTO var1, var2", Label = "SELECT into trailing variables")]
    [InlineData("SELECT a, b FROM old_table INTO new_table", Label = "SELECT into trailing table")]
    [InlineData("SELECT a, b FROM old_table INTO new_schema.new_table", Label = "SELECT into trailing qualified table")]
    [InlineData("SELECT a, b FROM old_table INTO OUTFILE 'output.txt'", Label = "SELECT into trailing outfile")]
    [InlineData("SELECT DISTINCT a, b FROM mytable", Label = "SELECT distinct")]
    [InlineData("SELECT t.name, COUNT(*) FROM table1 AS t GROUP BY t.name HAVING COUNT(*) > 5", Label = "SELECT group and having")]
    public static void Statement_SelectInto_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    /* Select - Sets */
    [Theory]
    [InlineData("SELECT a, b FROM table1 UNION SELECT c, d FROM table2", Label = "SELECT union")]
    [InlineData("SELECT a, b FROM table1 UNION ALL SELECT c, d FROM table2", Label = "SELECT union all")]
    [InlineData("SELECT a, b FROM table1 INTERSECT DISTINCT SELECT c, d FROM table2", Label = "SELECT intersect distinct")]
    [InlineData("SELECT a, b FROM table1 INTERSECT ALL SELECT c, d FROM table2", Label = "SELECT intersect all")]
    [InlineData("SELECT a, b FROM table1 EXCEPT SELECT c, d FROM table2", Label = "SELECT except")]
    [InlineData("SELECT a, b FROM table1 EXCEPT ALL SELECT c, d FROM table2", Label = "SELECT except all")]
    public static void Statement_SelectSets_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    /* Select - CTE */
    [Theory]
    [InlineData("WITH book_authors AS (SELECT person_id, name FROM authors) SELECT * FROM book_authors", Label = "SELECT with cte")]
    [InlineData("WITH RECURSIVE expanded_genres AS (SELECT * FROM genres AS g WHERE g.parent_id IS NULL UNION ALL SELECT * FROM genres AS gsub INNER JOIN expanded_genres AS eg ON gsub.parent_id = eg.id) SELECT * FROM expanded_genres", Label = "WITH RECURSIVE expanded_genres")]
    public static void Statement_SelectCte_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("SELECT 1 LIMIT ALL", Label = "Unlimited count")]
    [InlineData("SELECT 1 OFFSET 2 FETCH FIRST ROWS ONLY", Label = "Implicit fetch")]
    [InlineData("SELECT 1 FOR NO KEY UPDATE NOWAIT", Label = "No key update")]
    [InlineData("SELECT 1 FOR KEY SHARE SKIP LOCKED", Label = "Key share")]
    public void Statement_SelectWithLimitAndLock(string sql)
    {
        var state = GetState(sql);
        var statement = Assert.IsType<Select>(ParseStatement(state));

        Assert.Equal(sql, statement.ToSql());
    }

    /* Values */
    [Theory]
    [InlineData("VALUES (1, 2, 3)", Label = "VALUES numeric row")]
    [InlineData("VALUES ('a', 'b', 'c')", Label = "VALUES string row")]
    [InlineData("VALUES (1, 2, 3), (4, 5, 6)", Label = "VALUES multiple rows")]
    [InlineData("VALUES ROW (1, 2, 3)", Label = "VALUES row keyword")]
    [InlineData("VALUES ROW ('a', 'b', 'c')", Label = "VALUES string row keyword")]
    [InlineData("VALUES ROW (1, 2, 3), ROW (4, 5, 6)", Label = "VALUES multiple row keywords")]
    public static void Statement_Values_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    /* INSERT */
    [Theory]
    [InlineData("INSERT INTO mytable (col1, col2, col3) VALUES ('v1', 'v2', 'v3'), ('v4', 'v5', 'v6'), ('v7', 'v8', 'v9')", Label = "INSERT multiple rows")]
    public static void Statement_Insert_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    /* INSERT - CTE */
    [Theory]
    [InlineData("WITH mycte AS (SELECT * FROM mytable) INSERT INTO mytable SELECT t.a, t.b, t.c FROM mycte AS t", Label = "INSERT with cte")]
    public static void Statement_InsertCte_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    /* UPDATE - CTE */
    [Theory]
    [InlineData("WITH mycte AS (SELECT * FROM mytable) UPDATE othertable AS ot SET ot.val = mycte.val WHERE mycte.id = ot.id", Label = "UPDATE with cte")]
    public static void Statement_UpdateCte_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    /* DELETE - CTE */
    [Theory]
    [InlineData("WITH mycte AS (SELECT * FROM mytable) DELETE FROM othertable AS ot WHERE mycte.id = ot.id", Label = "DELETE with cte")]
    public static void Statement_DeleteCte_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    /* DECLARE */
    [Theory]
    [InlineData("DECLARE mycon CONDITION FOR SQLSTATE 'ABCDE'", Label = "DECLARE condition by sqlstate")]
    [InlineData("DECLARE mycon CONDITION FOR 1234", Label = "DECLARE condition by code")]
    [InlineData("DECLARE CONTINUE HANDLER FOR 1234 SELECT 1", Label = "DECLARE continue handler")]
    [InlineData("DECLARE CONTINUE HANDLER FOR SQLSTATE '42S02', SQLWARNING SELECT 1", Label = "DECLARE handler conditions")]
    [InlineData("DECLARE EXIT HANDLER FOR SQLEXCEPTION, NOT FOUND, 1234 BEGIN SELECT 1; END", Label = "DECLARE exit handler block")]
    [InlineData("DECLARE UNDO HANDLER FOR mycon BEGIN SELECT 1; SELECT 2; END", Label = "DECLARE undo handler block")]
    [InlineData("DECLARE mycur CURSOR FOR SELECT col1, col2, col3 FROM mytable", Label = "DECLARE cursor")]
    public static void Statement_Declare_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    /* SET VARIABLE */
    [Theory]
    [InlineData("SET myvar = 3", Label = "SET numeric variable")]
    [InlineData("SET myvar = a + b", Label = "SET expression variable")]
    [InlineData("SET qual.myvar = 'string'", Label = "SET qualified variable")]
    [InlineData("SET myvar = (SELECT col1 FROM mytable WHERE col2 > 4 LIMIT 1)", Label = "SET subquery variable")]
    [InlineData("SET myvar1 = 3, myvar2 = 'string', myvar3 = a + b, myvar4 = (SELECT col1 FROM mytable WHERE col2 > 4 LIMIT 1)", Label = "SET multiple variables")]
    public static void Statement_SetVariable_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    /* USE */
    [Theory]
    [InlineData("USE mydatabase", Label = "USE database")]
    [InlineData("USE DATABASE mydatabase", Label = "USE database keyword")]
    [InlineData("USE SCHEMA myschema", Label = "USE schema")]
    [InlineData("USE CATALOG mycatalog", Label = "USE catalog")]
    [InlineData("USE mycatalog.myschema", Label = "USE qualified namespace")]
    public static void Statement_Use_TextMatch(string sql)
    {
        var parser = new Parser();
        var (expected, actual) = GetExpectedActual(parser.Parse, sql);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("SELECT a UNION SELECT b LIMIT 1 INTO result")]
    [InlineData("(SELECT a) LIMIT 1 INTO result")]
    [InlineData("(SELECT a) UNION SELECT b LIMIT 1 INTO result")]
    [InlineData("SELECT a UNION SELECT b UNION SELECT c LIMIT 1 INTO result")]
    [InlineData("SELECT a INTO result FROM source")]
    [InlineData("SELECT a, b INTO result FROM source")]
    [InlineData("SELECT a FROM source INTO result")]
    [InlineData("SELECT a, b FROM source INTO result")]
    public void SelectInto_SingleName_UsesTableTargetWithoutProceduralGrammar(string sql)
    {
        var state = new ParserState(Grammar.All & ~Grammar.PgPl, GetTokens(sql));
        var select = Assert.IsType<Select>(ParseStatement(state));
        SelectInto? target = select.SelectInto ?? (select.Body as SelectBody.SimpleSelectQuery)?.Query.SelectInto;

        var into = Assert.IsType<SelectInto.SelectIntoTable>(target);
        Assert.Equal(new ObjectName([new Identifier("result")]), into.Name);
    }

    [Theory]
    [InlineData("SELECT 1 INTO first_result FROM source INTO second_result")]
    [InlineData("(SELECT 1 INTO first_result) ORDER BY 1 INTO second_result")]
    [InlineData("SELECT 1 INTO first_result UNION SELECT 2 ORDER BY 1 INTO second_result")]
    public void SelectInto_RejectsDuplicateClausesWithoutProceduralGrammar(string sql)
    {
        foreach (Grammar grammar in new[] { Grammar.My, Grammar.Ms, Grammar.Pg })
        {
            var state = new ParserState(grammar, GetTokens(sql));
            Assert.Throws<ParseException.Duplicate>(() => ParseStatements(state));
            Assert.Equal(sql.LastIndexOf("INTO", StringComparison.Ordinal), state.Peek().Location.Position);
        }
    }

    [Fact]
    public void Cte_OptionalFrom_IsPreserved()
    {
        var select = Assert.IsType<Select>(ParseStatement("WITH recent AS (SELECT book_id FROM book) FROM previous SELECT book_id FROM recent"));

        CommonTableExpressionBody body = Assert.Single(select.CommonTableExpression!.Tables);
        Assert.Equal("previous", body.From!.Name);
    }

    [Fact]
    public void MultiplyNestedJoin_IsParsed()
    {
        var select = Assert.IsType<Select>(ParseStatement("SELECT a.id FROM ((table1 AS a INNER JOIN table2 AS b ON a.id = b.id))"));

        var body = Assert.IsType<SelectBody.SimpleSelectQuery>(select.Body);
        TableWithJoins from = Assert.Single(body.Query.From!);
        var nested = Assert.IsType<TableFactor.NestedJoin>(from.Relation);
        Assert.Null(nested.TableWithJoins.Joins);
        var inner = Assert.IsType<TableFactor.NestedJoin>(nested.TableWithJoins.Relation);
        Assert.Single(inner.TableWithJoins.Joins!);
    }

    [Theory]
    [InlineData("SELECT * FROM table1 CROSS invalid_join table2")]
    [InlineData("SELECT * FROM table1 OUTER JOIN table2")]
    [InlineData("SELECT * FROM table1 NATURAL OUTER JOIN table2")]
    [InlineData("SELECT * FROM table1 NATURAL invalid_join table2")]
    public void InvalidJoinType_ThrowsParseException(string sql)
    {
        Assert.ThrowsAny<ParseException>(() => ParseStatement(sql));
    }

    [Fact]
    public void DerivedTable_WithCte_PreservesCteAndAlias()
    {
        var select = Assert.IsType<Select>(ParseStatement("SELECT derived.id FROM (WITH recent AS (SELECT id FROM source) SELECT id FROM recent) AS derived"));

        var body = Assert.IsType<SelectBody.SimpleSelectQuery>(select.Body);
        var derived = Assert.IsType<TableFactor.Derived>(Assert.Single(body.Query.From!).Relation);
        Assert.Equal("derived", derived.Alias!.Name);
        CommonTableExpressionBody cte = Assert.Single(derived.SubQuery.CommonTableExpression!.Tables);
        Assert.Equal("recent", cte.Name.Name);
    }

    [Fact]
    public void ParenthesizedTableWithoutJoin_Throws()
    {
        var exception = Assert.Throws<ParseException.ExpectedButFound>(() => ParseStatement("SELECT id FROM (source)"));

        Assert.Contains("JOIN", exception.Message);
    }

    [Theory]
    [InlineData("label")]
    [InlineData("\"my label\"")]
    [InlineData("`my label`")]
    [InlineData("[my label]")]
    public void StatementLabels_PreserveNamesAndSource(string labelSql)
    {
        string sql = labelSql + " /* gap */ : SELECT 1";
        var statement = Assert.IsType<LabeledStatement.My>(Assert.Single(new Parser().Parse(GetTokens(sql), sourceId: 7)));

        Assert.IsType<Select>(statement.SubStatement);
        Assert.Equal(labelSql, statement.Label.ToSql());
        Assert.Equal(7, statement.Label.Source!.Value.SourceId);
        Assert.Equal(0, statement.Label.Source.Value.Start);
        Assert.Equal(labelSql.Length, statement.Label.Source.Value.End);
        Assert.Equal(0, statement.Meta.Start);
        Assert.Equal(sql.Length, statement.Meta.End);
        Assert.Equal(sql.Length, statement.Meta.EndPlusTerminatorLength);
    }

    [Fact]
    public void StatementLabels_PreserveLeadingTrivia()
    {
        var statement = Assert.IsType<LabeledStatement.My>(ParseStatement("/* leading */ label: SELECT 1"));

        Assert.Equal(0, statement.Meta.Start);
        Assert.NotEmpty(statement.Meta.PreNonSql!);
    }

    [Theory]
    [InlineData("label: SELECT 1", "label: SELECT 1", false)]
    [InlineData("label: SELECT 1; SELECT 2", "label: SELECT 1", true)]
    [InlineData("/* leading */ label: SELECT 1 /* trailing */;", "/* leading */ label: SELECT 1 /* trailing */", true)]
    public void StatementLabels_PreserveCompleteSourceSpans(string sql, string expectedSource, bool hasTerminator)
    {
        var statement = Assert.IsType<LabeledStatement.My>(new Parser().Parse(GetTokens(sql))[0]);

        Assert.Equal(0, statement.Meta.Start);
        Assert.Equal(expectedSource.Length, statement.Meta.End);
        Assert.Equal(expectedSource.Length + (hasTerminator ? 1 : 0), statement.Meta.EndPlusTerminatorLength);
        Assert.Equal(statement.SubStatement.Meta.End, statement.Meta.End);
        Assert.Equal(statement.SubStatement.Meta.EndPlusTerminatorLength, statement.Meta.EndPlusTerminatorLength);
        Assert.NotSame(statement.SubStatement.Meta, statement.Meta);
        Assert.Equal(expectedSource, Core.DefinitionBuilding.SourceManager.GetText(sql, statement.Meta));
    }

    [Fact]
    public void StatementLabels_RejectSigilPrefixedWords()
    {
        Assert.ThrowsAny<ParseException>(() => ParseStatement("@label: SELECT 1"));
    }

    [Theory]
    [InlineData("CREATE POLICY p ON app.items FOR SELECT USING (id > 0)", typeof(CreatePolicy))]
    [InlineData("ALTER INDEX app.parent_idx ATTACH PARTITION app.child_idx", typeof(AlterIndexAttachPartition))]
    [InlineData("ALTER DOMAIN app.amount OWNER TO writer", typeof(PgAlterObjectOwner))]
    [InlineData("ALTER COLLATION app.german OWNER TO writer", typeof(PgAlterObjectOwner))]
    public void Statement_PostgresDeclarativeDdl_RoundTripsInGenericParser(string sql, Type statementType)
    {
        IWriteSql statement = ParseStatement(sql);

        Assert.IsType(statementType, statement);
        Assert.Equal(sql, statement.ToSql());
    }

    private static Select GetStatementWithNonSqlTestStatement()
    {
        //       = "0    5   10    15   20   25   30   35    40   45   50   55    60   65";
        //       = "|    |    |     |    |    |    |    |     |    |    |    |     |    |";
        var text = "/* get data */\nSELECT a, b FROM mytable;\n --done getting data\n";

        var tokens = GetTokens(text);
        var actualStatements = new Parser().Parse(tokens);

        Assert.Equal(2, actualStatements.Count);
        var select = Assert.IsType<Select>(actualStatements[0]);
        Assert.IsType<InertOnly>(actualStatements[1]);

        return select;
    }

    [Fact]
    public static void Select_With_Non_Sql_Statement()
    {
        var actualSelect = GetStatementWithNonSqlTestStatement();

        var expectedSelect = new Select(
            new SelectBody.SimpleSelectQuery(
                new SimpleSelect(
                [
                    new SimpleSelectItem.UnnamedExpression(new SingleIdentifier(new Identifier("a"))),
                    new SimpleSelectItem.UnnamedExpression(new SingleIdentifier(new Identifier("b")))
                ])
                {
                    From = [new TableWithJoins(new TableFactor.Table(new ObjectName([new Identifier("mytable")])))]
                }
            )
        );

        Assert.Equal(expectedSelect, actualSelect);
    }

    [Fact]
    public static void Select_With_Non_Sql_Pre_Sql()
    {
        var actualSelect = GetStatementWithNonSqlTestStatement();

        var actualPreSql = actualSelect.Meta.PreNonSql;
        var expectedPreSql = new List<NonSql>()
        {
            new NonSql.BlockComment(" get data "),
            new NonSql.Newlines()
        };

        Assert.Equal(expectedPreSql, actualPreSql);
    }

    [Fact]
    public static void Select_With_Non_Sql_Post_Sql()
    {
        var actualSelect = GetStatementWithNonSqlTestStatement();

        // Trailing non-SQL after the semicolon now lives in an InertOnly statement's
        // PreNonSql rather than in the preceding statement's PostNonSql.
        Assert.Null(actualSelect.Meta.PostNonSql);
    }

    [Fact]
    public static void InertOnly_Has_Trailing_NonSql()
    {
        var text = "/* get data */\nSELECT a, b FROM mytable;\n --done getting data\n";
        var tokens = GetTokens(text);
        var actualStatements = new Parser().Parse(tokens);

        var inertOnly = (InertOnly)actualStatements[1];

        var expectedPreSql = new List<NonSql>()
        {
            new NonSql.Newlines(),
            new NonSql.Spaces(1),
            new NonSql.LineComment("done getting data\n")
        };

        Assert.Equal(expectedPreSql, inertOnly.Meta.PreNonSql);
    }

    [Fact]
    public static void Create_Unknown_Throws()
    {
        var lexer = new GenericLexer();
        var parser = new Parser();
        var tokens = lexer.Tokenize("CREATE UNKNOWN OBJECT");
        var exception = Assert.Throws<ParseException.ExpectedOneOfButFound>(() => parser.Parse([.. tokens]));
        var expectedMessage = "Expected one of { TABLE | TRIGGER | CONSTRAINT TRIGGER | VIEW | MATERIALIZED VIEW | FUNCTION | PROCEDURE | EVENT | INDEX | TYPE | DOMAIN | SEQUENCE | POLICY | COLLATION }. Found UNKNOWN.";

        Assert.Equal(expectedMessage, exception.Message);
    }

    [Theory]
    [InlineData("CREATE")]
    [InlineData("CREATE *")]
    public void Create_MissingOrNonWordObjectType_Throws(string sql)
    {
        Assert.Throws<ParseException.ExpectedOneOfButFound>(() => ParseStatements(sql));
    }

    [Fact]
    public static void NonSqlContainer_Whitespace()
    {
        var lexer = new GenericLexer();
        var tokens = lexer.Tokenize("\n \t\r    \r\n\t  \n");

        var first = tokens[0] as Lexing.Tokens.NonSqlContainer;
        Assert.NotNull(first);

        var asStatement = first.SubTokens;

        var expected = new List<NonSql>()
        {
            new NonSql.Newlines(),
            new NonSql.Spaces(1),
            new NonSql.Tabs(),
            new NonSql.Newlines(),
            new NonSql.Spaces(4),
            new NonSql.Newlines(),
            new NonSql.Tabs(),
            new NonSql.Spaces(2),
            new NonSql.Newlines()
        };

        Assert.Equal(expected, asStatement);

        Assert.Equal("\n \t\n    \n\t  \n", asStatement.ToSqlDelimited(""));
    }

    [Fact]
    public static void NonSqlContainer_Comments()
    {
        var lexer = new GenericLexer();
        var tokens = lexer.Tokenize("/* block comment */ -- line comment\n\t\t/* another block */");

        var first = tokens[0] as Lexing.Tokens.NonSqlContainer;
        Assert.NotNull(first);

        var asStatement = first.SubTokens;

        var expected = new List<NonSql>()
        {
            new NonSql.BlockComment(" block comment "),
            new NonSql.Spaces(1),
            new NonSql.LineComment(" line comment\n"),
            new NonSql.Tabs(2),
            new NonSql.BlockComment(" another block ")
        };

        Assert.Equal(expected, asStatement);

        Assert.Equal("/* block comment */ -- line comment\n\t\t/* another block */", asStatement.ToSqlDelimited(""));
    }

    [Fact]
    public void ParseStatement_Empty_Throws()
    {
        var lexer = new GenericLexer();
        var parser = new Parser();
        var tokens = lexer.Tokenize("");
        var exception = Assert.Throws<ParseException.ExpectedButFound>(() => parser.ParseStatement(new ParserState(Grammar.All, [.. tokens])));

        Assert.Contains("SQL statement", exception.Message);
    }

    [Fact]
    public void ParseStatement_KeywordCannotBeginStatement_Throws()
    {
        var lexer = new GenericLexer();
        var parser = new Parser();
        var tokens = lexer.Tokenize("ASC");
        var exception = Assert.Throws<ParseException.ExpectedButFound>(() => parser.ParseStatement(new ParserState(Grammar.All, [.. tokens])));

        Assert.Contains("SQL statement", exception.Message);
    }

    [Fact]
    public void Select_WithAs_IdentifierAsString_ConvertsToUnquoted()
    {
        var statements = ParseStatements("SELECT 1 AS 'alias'");
        var statement = Assert.Single(statements);

        var select = Assert.IsType<Select>(statement);
        var actualSql = select.ToSql();
        Assert.Equal("SELECT 1 AS alias", actualSql);
    }

    [Fact]
    public void Select_WithAs_NoIdentifier_Throws()
    {
        var lexer = new GenericLexer();
        var parser = new Parser();
        var tokens = lexer.Tokenize("SELECT 1 AS");
        var exception = Assert.Throws<ParseException.ExpectedButFound>(() => parser.Parse([.. tokens]));

        Assert.Contains("alias", exception.Message);
    }

    [Fact]
    public void CommonTableExpression_FollowingStatementInvalid_Throws()
    {
        var lexer = new GenericLexer();
        var parser = new Parser();
        var tokens = lexer.Tokenize("WITH cte AS (SELECT 1) ASC");
        var exception = Assert.Throws<ParseException.ExpectedOneOfButFound>(() => parser.ParseStatement(new ParserState(Grammar.All, [.. tokens])));

        Assert.Contains("{ SELECT | VALUES | INSERT | UPDATE | DELETE }", exception.Message);
    }

    [Fact]
    public void CommonTableExpression_FollowingStatementEnclosed()
    {
        var lexer = new GenericLexer();
        var parser = new Parser();
        var tokens = lexer.Tokenize("WITH cte AS (SELECT 1) (SELECT 2)");
        var statements = parser.Parse([.. tokens]);
        var statement = Assert.Single(statements);

        var select = Assert.IsType<Select>(statement);
        var actualSql = select.ToSql();
        Assert.Equal("WITH cte AS (SELECT 1) (SELECT 2)", actualSql);
    }

    [Theory]
    [InlineData("BEGIN SELECT 1;")]
    [InlineData("SELECT 1 SELECT 2")]
    [InlineData("+")]
    [InlineData("UNKNOWN")]
    [InlineData("WITH mycte AS (SELECT 1) SET myvar = 1")]
    [InlineData("ALTER VIEW myview")]
    public void InvalidStatement_ThrowsParseException(string sql)
    {
        Assert.ThrowsAny<ParseException>(() => new Parser().Parse(GetTokens(sql)));
    }

    [Theory]
    [InlineData("COMMENT ON TABLE items IS 'table'")]
    [InlineData("COMMENT ON COLUMN items.id IS NULL")]
    [InlineData("COMMENT ON FUNCTION f(INT) IS 'function'")]
    public void Comments_AreAcceptedByKitchenSinkParser(string sql)
    {
        var comment = Assert.IsType<CommentOn>(ParseStatement(sql));

        Assert.Equal(sql, comment.ToSql());
    }

    [Theory]
    [InlineData("COMMENT ON FUNCTION f(arg INT READONLY) IS 'text'")]
    [InlineData("COMMENT ON FUNCTION f(arg INT OUTPUT) IS 'text'")]
    public void CommentSignatures_RejectSqlServerParameterOptions(string sql)
    {
        Assert.ThrowsAny<ParseException>(() => ParseStatements(sql));
    }

    [Theory]
    [InlineData("CALL app.run()", Label = "Shared CALL invocation")]
    [InlineData("CALL app.run(value = 1)", Label = "Kitchen sink equals named argument")]
    [InlineData("CALL app.run(value => 1)", Label = "Shared arrow named argument")]
    [InlineData("CALL app.run(VARIADIC app.values_for(1))", Label = "Shared variadic argument")]
    [InlineData("CALL app.run(DISTINCT value ORDER BY id)", Label = "Kitchen sink broader invocation arguments")]
    public void Statement_Call_TextMatch(string sql)
    {
        Assert.Equal(sql, Assert.IsType<Call>(ParseStatement(sql)).ToSql());
    }

    [Theory]
    [InlineData("BEGIN FETCH FIRST FROM cursor_name INTO result; END")]
    [InlineData("BEGIN FETCH ABSOLUTE -2 FROM cursor_name INTO result; END")]
    public void CursorFetch_AllGrammarRetainsPostgresDirections(string sql)
    {
        var block = Assert.IsType<BeginEnd>(ParseStatement(sql));
        var fetch = Assert.Single(block.Statements.OfType<Fetch>());

        Assert.NotNull(fetch.Direction);
        Assert.Equal(CursorNameConnector.From, fetch.Connector);
        Assert.Equal("result", Assert.Single(fetch.Targets!).ToSql());
        Assert.Equal(block, ParseStatement(block.ToSql()));
        Assert.Equal(block, ParseStatement(Format(block)));
    }

    [Theory]
    [InlineData("BEGIN WORK READ ONLY")]
    [InlineData("START TRANSACTION ISOLATION LEVEL SERIALIZABLE")]
    [InlineData("END TRANSACTION AND CHAIN")]
    [InlineData("ABORT WORK AND NO CHAIN")]
    public void TransactionLifecycle_AllGrammarRetainsPostgresSqlForms(string sql)
    {
        var statement = Assert.IsType<Statement>(ParseStatement(sql), exactMatch: false);

        Assert.Equal(sql, statement.ToSql());
        Assert.Equal(statement, ParseStatement(statement.ToSql()));
        Assert.Equal(statement, ParseStatement(Format(statement)));
    }

    [Theory]
    [InlineData("START TRANSACTION WITH CONSISTENT SNAPSHOT")]
    [InlineData("START TRANSACTION READ ONLY")]
    [InlineData("BEGIN START TRANSACTION WITH CONSISTENT SNAPSHOT; COMMIT; END")]
    public void StartTransaction_AllGrammarSupportsMySqlRoutineBodies(string body)
    {
        var procedure = Assert.IsType<CreateProcedure>(ParseStatement($"CREATE PROCEDURE p() {body}"));

        Assert.Equal(procedure, ParseStatement(procedure.ToSql()));
        Assert.Equal(procedure, ParseStatement(Format(procedure)));
    }

    [Fact]
    public void StartTransaction_RetainsModesWithMySqlGrammar()
    {
        const string sql = "START TRANSACTION READ ONLY";
        var state = new ParserState(Grammar.My, GetTokens(sql));

        Assert.Equal(sql, ParseStatement(state).ToSql());
    }

    [Theory]
    [InlineData("START REPLICA")]
    [InlineData("START GROUP_REPLICATION")]
    [InlineData("CREATE PROCEDURE p() BEGIN ATOMIC START TRANSACTION; END")]
    public void StartTransaction_RejectsOtherCommandsAndAtomicBodyTransactions(string sql)
    {
        Assert.ThrowsAny<ParseException>(() => ParseStatements(sql));
    }

    [Theory]
    [InlineData("SAVEPOINT checkpoint", typeof(Savepoint))]
    [InlineData("RELEASE SAVEPOINT checkpoint", typeof(Release))]
    [InlineData("ROLLBACK WORK TO SAVEPOINT checkpoint", typeof(Rollback.ToSavepoint))]
    public void Savepoints_AllGrammarRetainsPostgresSqlForms(string sql, Type expectedType)
    {
        IWriteSql statement = ParseStatement(sql);

        Assert.IsType(expectedType, statement);
        Assert.Equal(sql, statement.ToSql());
        Assert.Equal(statement, ParseStatement(statement.ToSql()));
        Assert.Equal(statement, ParseStatement(Format(statement)));
    }

    [Theory]
    [InlineData("SET TRANSACTION READ ONLY, DEFERRABLE", typeof(SetTransaction.Characteristics))]
    [InlineData("SET SESSION CHARACTERISTICS AS TRANSACTION ISOLATION LEVEL SERIALIZABLE", typeof(SetTransaction.Characteristics))]
    [InlineData("SET TRANSACTION SNAPSHOT 'snapshot_id'", typeof(SetTransaction.Snapshot))]
    public void TransactionCharacteristics_AllGrammarRetainsPostgresSqlForms(string sql, Type expectedType)
    {
        IWriteSql statement = ParseStatement(sql);

        Assert.IsType(expectedType, statement);
        Assert.Equal(sql, statement.ToSql());
        Assert.Equal(statement, ParseStatement(statement.ToSql()));
        Assert.Equal(statement, ParseStatement(Format(statement)));
    }

    [Theory]
    [InlineData("SET transaction = 1")]
    [InlineData("SET transaction.mode = 1")]
    [InlineData("SET session = 1")]
    public void TransactionCharacteristics_AllGrammarPreservesSetAssignments(string sql)
    {
        var statement = Assert.IsType<SetVariable>(ParseStatement(sql));

        Assert.Equal(sql, statement.ToSql());
    }

    [Theory]
    [InlineData("SET CONSTRAINTS ALL DEFERRED", typeof(SetConstraints.All))]
    [InlineData("SET CONSTRAINTS \"ALL\" IMMEDIATE", typeof(SetConstraints.Named))]
    [InlineData("SET CONSTRAINTS app.fk_orders, fk_items DEFERRED", typeof(SetConstraints.Named))]
    public void ConstraintTiming_AllGrammarRetainsPostgresSqlForms(string sql, Type expectedType)
    {
        IWriteSql statement = ParseStatement(sql);

        Assert.IsType(expectedType, statement);
        Assert.Equal(sql, statement.ToSql());
        Assert.Equal(statement, ParseStatement(statement.ToSql()));
        Assert.Equal(statement, ParseStatement(Format(statement)));
    }

    [Theory]
    [InlineData("SET constraints = 1")]
    [InlineData("SET constraints.mode = 1")]
    public void ConstraintTiming_AllGrammarPreservesSetAssignments(string sql)
    {
        var statement = Assert.IsType<SetVariable>(ParseStatement(sql));

        Assert.Equal(sql, statement.ToSql());
    }

    [Theory]
    [InlineData(Grammar.My)]
    [InlineData(Grammar.Ms)]
    public void ConstraintTiming_DoesNotExpandOtherDialectGrammars(Grammar grammar)
    {
        var state = new ParserState(grammar, GetTokens("SET CONSTRAINTS ALL DEFERRED"));

        Assert.ThrowsAny<ParseException>(() => ParseStatements(state));
    }

    [Theory]
    [InlineData("PREPARE TRANSACTION 'transaction_id'", typeof(PrepareTransaction))]
    [InlineData("COMMIT PREPARED 'transaction_id'", typeof(Commit.Prepared))]
    [InlineData("ROLLBACK PREPARED 'transaction_id'", typeof(Rollback.Prepared))]
    public void TwoPhaseTransactions_AllGrammarRetainsPostgresSqlForms(string sql, Type expectedType)
    {
        IWriteSql statement = ParseStatement(sql);

        Assert.IsType(expectedType, statement);
        Assert.Equal(sql, statement.ToSql());
        Assert.Equal(statement, ParseStatement(statement.ToSql()));
        Assert.Equal(statement, ParseStatement(Format(statement)));
    }

    [Theory]
    [InlineData(Grammar.My)]
    [InlineData(Grammar.Ms)]
    public void TwoPhaseTransactions_DoNotExpandOtherDialectGrammars(Grammar grammar)
    {
        string[] commands = ["PREPARE TRANSACTION", "COMMIT PREPARED", "ROLLBACK PREPARED"];
        foreach (string command in commands)
        {
            var state = new ParserState(grammar, GetTokens($"{command} 'transaction_id'"));
            Assert.ThrowsAny<ParseException>(() => ParseStatements(state));
        }
    }

    [Theory]
    [InlineData("PREPARE stmt FROM 'SELECT 1'", typeof(Prepare.FromString))]
    [InlineData("PREPARE stmt FROM @query", typeof(Prepare.FromVariable))]
    [InlineData("PREPARE TRANSACTION FROM 'SELECT 1'", typeof(Prepare.FromString))]
    [InlineData("PREPARE TRANSACTION FROM @query", typeof(Prepare.FromVariable))]
    public void Prepare_AllGrammarFallsBackToMySqlStatements(string sql, Type expectedType)
    {
        IWriteSql statement = ParseStatement(sql);

        Assert.IsType(expectedType, statement);
        Assert.Equal(sql, statement.ToSql());
        Assert.Equal(statement, ParseStatement(statement.ToSql()));
        Assert.Equal(statement, ParseStatement(Format(statement)));
    }

    [Theory]
    [InlineData(Grammar.Pg)]
    [InlineData(Grammar.PgPl)]
    [InlineData(Grammar.Ms)]
    public void Prepare_StatementFallbackDoesNotExpandOtherDialectGrammars(Grammar grammar)
    {
        var state = new ParserState(grammar, GetTokens("PREPARE stmt FROM 'SELECT 1'"));

        Assert.ThrowsAny<ParseException>(() => ParseStatements(state));
    }

    [Theory]
    [InlineData("DECLARE copied app.items.id%TYPE; BEGIN NULL; END")]
    [InlineData("DECLARE rowvar app.items%ROWTYPE; BEGIN NULL; END")]
    [InlineData("DECLARE copies original%TYPE ARRAY; BEGIN NULL; END")]
    public void AnchoredDeclarations_AllGrammarRetainsPlPgSqlReferences(string sql)
    {
        var statement = Assert.IsType<BeginEnd>(ParseStatement(sql));

        Assert.Equal(statement, ParseStatement(statement.ToSql()));
        Assert.Equal(statement, ParseStatement(Format(statement)));
    }

    [Theory]
    [InlineData(Grammar.My, "IF 1 = 1 THEN SELECT 1; END IF")]
    [InlineData(Grammar.PgPl, "IF TRUE THEN SELECT 1; END IF")]
    [InlineData(Grammar.Ms, "IF 1 = 1 SELECT 1")]
    [InlineData(Grammar.My, "WHILE 1 = 1 DO SELECT 1; END WHILE")]
    [InlineData(Grammar.PgPl, "WHILE TRUE LOOP SELECT 1; END LOOP")]
    [InlineData(Grammar.Ms, "WHILE 1 = 1 SELECT 1")]
    [InlineData(Grammar.Pg, "FETCH ABSOLUTE -1 FROM cursor_one")]
    [InlineData(Grammar.Pg, "FETCH RELATIVE 2 FROM cursor_one")]
    [InlineData(Grammar.Pg, "FETCH PRIOR FROM cursor_one")]
    [InlineData(Grammar.Pg, "FETCH LAST FROM cursor_one")]
    [InlineData(Grammar.Pg, "FETCH FORWARD cursor_one")]
    [InlineData(Grammar.Pg, "SET SESSION = 1")]
    [InlineData(Grammar.Ms | Grammar.PgPl, "DECLARE value INT; BEGIN NULL; END")]
    public void ControlFlow_ExplicitGrammarSelectsTheSharedDialectSyntax(Grammar grammar, string sql)
    {
        var state = new ParserState(grammar, GetTokens(sql));
        IWriteSql statement = ParseStatement(state);

        Assert.Equal(statement, ParseStatement(new ParserState(grammar, GetTokens(statement.ToSql()))));
        Assert.Equal(statement, ParseStatement(new ParserState(grammar, GetTokens(Format(statement)))));
        Assert.Equal(grammar, state.Grammar);
    }

    [Theory]
    [InlineData(Grammar.Pg, "IF TRUE THEN SELECT 1; END IF")]
    [InlineData(Grammar.My, "IF TRUE THEN SELECT 1")]
    [InlineData(Grammar.My, "IF TRUE THEN SELECT 1;")]
    [InlineData(Grammar.My, "WHILE TRUE LOOP SELECT 1; END LOOP")]
    [InlineData(Grammar.Ms, "WHILE 1 = 1")]
    [InlineData(Grammar.Ms, "IF 1 = 1")]
    [InlineData(Grammar.None, "DECLARE cursor_one CURSOR FOR SELECT 1")]
    [InlineData(Grammar.All, "DECLARE value; BEGIN SELECT 1; END")]
    [InlineData(Grammar.All, "<<label>>DECLARE value; BEGIN SELECT 1; END")]
    [InlineData(Grammar.All, "BEGIN OPEN cursor_one(named = 1); END")]
    [InlineData(Grammar.PgPl, "MOVE cursor_one")]
    [InlineData(Grammar.My, "IF TRUE THEN")]
    [InlineData(Grammar.PgPl, "BEGIN IF TRUE THEN")]
    [InlineData(Grammar.PgPl, "DECLARE cursor_one NO 1; BEGIN NULL; END")]
    [InlineData(Grammar.PgPl, "DECLARE cursor_one NO OTHER; BEGIN NULL; END")]
    [InlineData(Grammar.Pg, "SET SESSION UNEXPECTED")]
    [InlineData(Grammar.All, "BEGIN RETURN QUERY SELECT 1 INTO result; END")]
    public void ControlFlow_RejectsUnsupportedGrammarAndIncompleteBodies(Grammar grammar, string sql)
    {
        var state = new ParserState(grammar, GetTokens(sql));

        Assert.ThrowsAny<ParseException>(() => ParseStatements(state));
        Assert.Equal(grammar, state.Grammar);
    }

    [Theory]
    [InlineData(Grammar.My)]
    [InlineData(Grammar.Ms)]
    [InlineData(Grammar.Pg)]
    public void DeclarationTypeReference_OutsidePlPgSqlAcceptsOrdinaryTypes(Grammar grammar)
    {
        var parser = new Parser();
        var state = new ParserState(grammar, GetTokens("VARCHAR(10)"));

        var reference = parser.DataTypeParser.ParseDeclarationDataTypeReference(state);

        Assert.Equal("VARCHAR(10)", reference.ToSql());
    }

    [Fact]
    public void ProceduralBodyEntryPoint_RejectsTruncatedDeclare()
    {
        var state = new ParserState(Grammar.PgPl, GetTokens("DECLARE"));

        var error = Assert.Throws<ParseException.ExpectedButFound>(() =>
            new Parser().ControlFlowParser.ParsePgPlBeginEnd(state));

        Assert.Contains("BEGIN", error.Message);
    }

    [Theory]
    [InlineData("SELECT TOP 5 value FROM items")]
    [InlineData("SELECT TOP (5) PERCENT WITH TIES value FROM items ORDER BY value")]
    public void SelectTop_FormattingPreservesLimitAndModifiers(string sql)
    {
        IWriteSql statement = ParseStatement(sql);

        Assert.Equal(statement.ToSql(), ParseStatement(Format(statement)).ToSql());
    }
}
