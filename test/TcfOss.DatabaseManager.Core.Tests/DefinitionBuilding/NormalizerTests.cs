using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Core.Tests.Configuration;

namespace TcfOss.DatabaseManager.Core.Tests.DefinitionBuilding;

public class NormalizerTests
{
    private readonly PseudoTableSet _selectableSources;

    public NormalizerTests()
    {
        var catalogId = new CatalogIdentifier("def", QuoteStyle.Backticks);
        var catalogSchemaId = new SchemaIdentifier("library_catalog", catalogId, QuoteStyle.Backticks);
        var activitySchemaId = new SchemaIdentifier("library_activity", catalogId, QuoteStyle.Backticks);

        _selectableSources = new PseudoTableSet(catalogSchemaId, [
            new PseudoTable(
                "book",
                new ObjectIdentifier("book", catalogSchemaId),
                ["book_id", "full_title", "description", "publication_year", "isbn", "publisher"],
                PseudoTableType.Table
            ),
            new PseudoTable(
                "active_rental",
                new ObjectIdentifier("active_rental", activitySchemaId),
                ["rental_id", "book_id", "patron_id", "rental_date", "return_date", "really_active"],
                PseudoTableType.Table
            ),
            new PseudoTable(
                "book_author",
                new ObjectIdentifier("book_author", catalogSchemaId),
                ["book_id", "contributor_id", "display_order"],
                PseudoTableType.Table
            ),
            new PseudoTable(
                "contributor",
                new ObjectIdentifier("contributor", catalogSchemaId),
                ["contributor_id", "full_name", "description"],
                PseudoTableType.Table
            ),
        ]);
    }

    private string GetActualSelectText(
        string sqlText,
        IdentifierQuotationHandling? identifierQuotationHandling = null,
        IdentifierQuotationHandling? cteDeclarationNameQuotationHandling = null,
        bool usePseudoTables = true)
    {
        return GetNormalizedSelect(sqlText, identifierQuotationHandling, cteDeclarationNameQuotationHandling, usePseudoTables).ToSql();
    }

    private Select GetNormalizedSelect(
        string sqlText,
        IdentifierQuotationHandling? identifierQuotationHandling = null,
        IdentifierQuotationHandling? cteDeclarationNameQuotationHandling = null,
        bool usePseudoTables = true)
    {
        var textParser = new TextParser(new GenericLexer(), new Parser());
        Select statement = (Select)textParser.ParseText(sqlText).First();
        return GetNormalizedSelect(statement, identifierQuotationHandling, cteDeclarationNameQuotationHandling, usePseudoTables);
    }

    private Select GetNormalizedSelect(
        Select statement,
        IdentifierQuotationHandling? identifierQuotationHandling = null,
        IdentifierQuotationHandling? cteDeclarationNameQuotationHandling = null,
        bool usePseudoTables = true,
        SourceRef? sourceRef = null)
    {
        var normalizationSettings = new Core.Configuration.Parsing.NormalizationSettings
        {
            IdentifierQuotationHandling = identifierQuotationHandling ?? IdentifierQuotationHandling.Always,
            CteDeclarationNameQuotationHandling = cteDeclarationNameQuotationHandling ?? IdentifierQuotationHandling.Always,
        };

        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(normalizationSettings), []);
        var name = new ObjectIdentifier("MyView", new SchemaIdentifier("my_schema", new CatalogIdentifier("my_catalog")));
        var componentNormalizer = new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider());
        var normalizer = new Normalizer(config, componentNormalizer);

        var normalizedSelect = normalizer.NormalizeSelect(statement, config.Schemas.Keys.First(), usePseudoTables ? _selectableSources : null, name, sourceRef);

        return normalizedSelect;
    }

    private static Identifier GetNormalizedIdentifier(
        string sqlText,
        QuoteStyle quoteStyle,
        IdentifierQuotationHandling? identifierQuotationHandling)
    {
        var lexer = new GenericLexer();
        var parser = new Parser();
        var parserState = new ParserState(Grammar.All, [.. lexer.Tokenize(sqlText)]);

        var identifier = parser.ComponentParser.ParseIdentifier(parserState);

        var componentNormalizer = new ComponentNormalizer(quoteStyle, new FunctionNameProvider());

        if (identifierQuotationHandling != null)
        {
            return componentNormalizer.NormalizeSingleIdentifier(identifier, identifierQuotationHandling.Value);
        }
        return componentNormalizer.NormalizeSingleIdentifier(identifier);
    }

    [Fact]
    public void SingleTable_Plain()
    {
        var text = """
        SELECT
            book_id,
            full_title
        FROM book;
        """;

        var actual = GetActualSelectText(text);
        var expected = "SELECT `library_catalog`.`book`.`book_id` AS `book_id`, `library_catalog`.`book`.`full_title` AS `full_title` FROM `library_catalog`.`book`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SingleTable_Aliases()
    {
        var text = """
        SELECT
            b.book_id,
            b.full_title
        FROM book AS b;
        """;

        var actual = GetActualSelectText(text);
        var expected = "SELECT `b`.`book_id` AS `book_id`, `b`.`full_title` AS `full_title` FROM `library_catalog`.`book` AS `b`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SingleTable_UnqualifiedColumnsWithAlias()
    {
        var text = """
        SELECT
            book_id,
            full_title
        FROM book AS b;
        """;

        var actual = GetActualSelectText(text);
        var expected = "SELECT `b`.`book_id` AS `book_id`, `b`.`full_title` AS `full_title` FROM `library_catalog`.`book` AS `b`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SingleTable_ManualColumnAlias()
    {
        var text = """
        SELECT
            book.book_id AS id,
            full_title
        FROM book;
        """;

        var actual = GetActualSelectText(text);
        var expected = "SELECT `library_catalog`.`book`.`book_id` AS `id`, `library_catalog`.`book`.`full_title` AS `full_title` FROM `library_catalog`.`book`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ThreeTableSingleSchema()
    {
        var text = """
        SELECT
            b.book_id,
            b.full_title,
            c.full_name
        FROM book AS b
        JOIN book_author AS ba
            ON b.book_id = ba.book_id
        JOIN contributor AS c
            ON ba.contributor_id = c.contributor_id;
        """;

        var actual = GetActualSelectText(text);
        var expected = "SELECT `b`.`book_id` AS `book_id`, `b`.`full_title` AS `full_title`, `c`.`full_name` AS `full_name` FROM `library_catalog`.`book` AS `b` INNER JOIN `library_catalog`.`book_author` AS `ba` ON `b`.`book_id` = `ba`.`book_id` INNER JOIN `library_catalog`.`contributor` AS `c` ON `ba`.`contributor_id` = `c`.`contributor_id`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ThreeTableSingleSchema_NoAliases()
    {
        var text = """
        SELECT
            book.book_id,
            full_title,
            full_name
        FROM book
        JOIN book_author
            ON book.book_id = book_author.book_id
        JOIN contributor
            ON book_author.contributor_id = contributor.contributor_id;
        """;

        var actual = GetActualSelectText(text);
        var expected = "SELECT `library_catalog`.`book`.`book_id` AS `book_id`, `library_catalog`.`book`.`full_title` AS `full_title`, `library_catalog`.`contributor`.`full_name` AS `full_name` FROM `library_catalog`.`book` INNER JOIN `library_catalog`.`book_author` ON `library_catalog`.`book`.`book_id` = `library_catalog`.`book_author`.`book_id` INNER JOIN `library_catalog`.`contributor` ON `library_catalog`.`book_author`.`contributor_id` = `library_catalog`.`contributor`.`contributor_id`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ThreeTableSingleSchema_Subquery()
    {
        var text = """
        SELECT
            b.book_id,
            b.full_title,
            b.description,
            full_name,
            auth.description AS author_description
        FROM book AS b
        JOIN (SELECT
                  ba.book_id,
                  full_name,
                  description
              FROM book_author AS ba
              JOIN (SELECT
                        contributor_id,
                        full_name,
                        description
                    FROM contributor
                    WHERE display_order < 10) AS contribs
              ON contribs.contributor_id = ba.contributor_id) AS auth
        ON b.book_id = auth.book_id;
        """;

        var actual = GetActualSelectText(text);
        var expected = "SELECT `b`.`book_id` AS `book_id`, `b`.`full_title` AS `full_title`, `b`.`description` AS `description`, `auth`.`full_name` AS `full_name`, `auth`.`description` AS `author_description` FROM `library_catalog`.`book` AS `b` INNER JOIN (SELECT `ba`.`book_id` AS `book_id`, `contribs`.`full_name` AS `full_name`, `contribs`.`description` AS `description` FROM `library_catalog`.`book_author` AS `ba` INNER JOIN (SELECT `library_catalog`.`contributor`.`contributor_id` AS `contributor_id`, `library_catalog`.`contributor`.`full_name` AS `full_name`, `library_catalog`.`contributor`.`description` AS `description` FROM `library_catalog`.`contributor` WHERE `ba`.`display_order` < 10) AS `contribs` ON `contribs`.`contributor_id` = `ba`.`contributor_id`) AS `auth` ON `b`.`book_id` = `auth`.`book_id`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void TwoTableCrossSchema()
    {
        var text = """
        SELECT
            book.book_id,
            patron_id
        FROM book
        JOIN library_activity.active_rental
            ON book.book_id = active_rental.book_id;
        """;

        var actual = GetActualSelectText(text);
        var expected = "SELECT `library_catalog`.`book`.`book_id` AS `book_id`, `library_activity`.`active_rental`.`patron_id` AS `patron_id` FROM `library_catalog`.`book` INNER JOIN `library_activity`.`active_rental` ON `library_catalog`.`book`.`book_id` = `library_activity`.`active_rental`.`book_id`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Tables_With_Union()
    {
        var text = """
        (
            SELECT
                book_id,
                full_title
            FROM book
            WHERE publication_year > 2020
        )
        UNION
        (
            SELECT
                book_id,
                full_title
            FROM book
            WHERE publication_year < 1900
        )
        """;

        var actual = GetActualSelectText(text);
        var expected = "SELECT `library_catalog`.`book`.`book_id` AS `book_id`, `library_catalog`.`book`.`full_title` AS `full_title` FROM `library_catalog`.`book` WHERE `library_catalog`.`book`.`publication_year` > 2020 UNION SELECT `library_catalog`.`book`.`book_id` AS `book_id`, `library_catalog`.`book`.`full_title` AS `full_title` FROM `library_catalog`.`book` WHERE `library_catalog`.`book`.`publication_year` < 1900";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Select_With_OrderByLimit()
    {
        var text = """
        SELECT
            book_id,
            full_title
        FROM book
        ORDER BY publication_year DESC, full_title ASC
        LIMIT 10;
        """;
        var actual = GetActualSelectText(text);
        var expected = "SELECT `library_catalog`.`book`.`book_id` AS `book_id`, `library_catalog`.`book`.`full_title` AS `full_title` FROM `library_catalog`.`book` ORDER BY `library_catalog`.`book`.`publication_year` DESC, `library_catalog`.`book`.`full_title` ASC LIMIT 10";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SelectWithCte()
    {
        var text = """
        WITH RecentRentals AS (
            SELECT
                ar.book_id,
                ar.patron_id
            FROM library_activity.active_rental AS ar
            WHERE ar.rental_date > '2023-01-01'
        )
        SELECT
            book.book_id,
            patron_id
        FROM book
        JOIN RecentRentals
            ON book.book_id = RecentRentals.book_id;
        """;

        var actual = GetActualSelectText(text);
        var expected = "WITH `RecentRentals` AS (SELECT `ar`.`book_id` AS `book_id`, `ar`.`patron_id` AS `patron_id` FROM `library_activity`.`active_rental` AS `ar` WHERE `ar`.`rental_date` > '2023-01-01') SELECT `library_catalog`.`book`.`book_id` AS `book_id`, `RecentRentals`.`patron_id` AS `patron_id` FROM `library_catalog`.`book` INNER JOIN `RecentRentals` ON `library_catalog`.`book`.`book_id` = `RecentRentals`.`book_id`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SelectWithCte_ColumnsGiven()
    {
        var text = """
        WITH RecentRentals (book_id, patron_id) AS (
            SELECT
                ar.book_id,
                ar.patron_id
            FROM library_activity.active_rental AS ar
            WHERE ar.rental_date > '2023-01-01'
        )
        SELECT
            book.book_id,
            patron_id
        FROM book
        JOIN RecentRentals
            ON book.book_id = RecentRentals.book_id;
        """;

        var actual = GetActualSelectText(text);
        var expected = "WITH `RecentRentals` (`book_id`, `patron_id`) AS (SELECT `ar`.`book_id` AS `book_id`, `ar`.`patron_id` AS `patron_id` FROM `library_activity`.`active_rental` AS `ar` WHERE `ar`.`rental_date` > '2023-01-01') SELECT `library_catalog`.`book`.`book_id` AS `book_id`, `RecentRentals`.`patron_id` AS `patron_id` FROM `library_catalog`.`book` INNER JOIN `RecentRentals` ON `library_catalog`.`book`.`book_id` = `RecentRentals`.`book_id`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SelectWithCte_UnquoteCteName()
    {
        var text = """
        WITH `RecentRentals` AS (
            SELECT
                ar.book_id,
                ar.patron_id
            FROM library_activity.active_rental AS ar
            WHERE ar.rental_date > '2023-01-01'
        )
        SELECT
            book.book_id,
            patron_id
        FROM book
        JOIN RecentRentals
            ON book.book_id = RecentRentals.book_id;
        """;

        var actual = GetActualSelectText(text, cteDeclarationNameQuotationHandling: IdentifierQuotationHandling.OnlyIfSpecial);
        var expected = "WITH RecentRentals AS (SELECT `ar`.`book_id` AS `book_id`, `ar`.`patron_id` AS `patron_id` FROM `library_activity`.`active_rental` AS `ar` WHERE `ar`.`rental_date` > '2023-01-01') SELECT `library_catalog`.`book`.`book_id` AS `book_id`, `RecentRentals`.`patron_id` AS `patron_id` FROM `library_catalog`.`book` INNER JOIN `RecentRentals` ON `library_catalog`.`book`.`book_id` = `RecentRentals`.`book_id`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SelectWithFunctionCalls()
    {
        var text = """
        SELECT
            b.book_id,
            b.full_title,
            LENGTH(b.full_title) AS title_length,
            GROUP_CONCAT(full_name ORDER BY display_order LIMIT 5 SEPARATOR ', ') AS authors
        FROM book as b
        JOIN book_author AS ba
            ON b.book_id = ba.book_id
            JOIN contributor AS c;
        """;

        var actual = GetActualSelectText(text);
        var expected = "SELECT `b`.`book_id` AS `book_id`, `b`.`full_title` AS `full_title`, LENGTH(`b`.`full_title`) AS `title_length`, GROUP_CONCAT(`c`.`full_name` ORDER BY `ba`.`display_order` LIMIT 5 SEPARATOR ', ') AS `authors` FROM `library_catalog`.`book` AS `b` INNER JOIN `library_catalog`.`book_author` AS `ba` ON `b`.`book_id` = `ba`.`book_id` INNER JOIN `library_catalog`.`contributor` AS `c`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NestedJoin_IsFlattened()
    {
        // Simulates IS SQL from MariaDB which stores joins in nested form
        var text = "SELECT `b`.`book_id` AS `book_id`, `b`.`full_title` AS `full_title`, `c`.`full_name` AS `full_name` FROM ((`library_catalog`.`book` AS `b` INNER JOIN `library_catalog`.`book_author` AS `ba` ON `b`.`book_id` = `ba`.`book_id`) INNER JOIN `library_catalog`.`contributor` AS `c` ON `ba`.`contributor_id` = `c`.`contributor_id`)";

        var actual = GetActualSelectText(text);
        var expected = "SELECT `b`.`book_id` AS `book_id`, `b`.`full_title` AS `full_title`, `c`.`full_name` AS `full_name` FROM `library_catalog`.`book` AS `b` INNER JOIN `library_catalog`.`book_author` AS `ba` ON `b`.`book_id` = `ba`.`book_id` INNER JOIN `library_catalog`.`contributor` AS `c` ON `ba`.`contributor_id` = `c`.`contributor_id`";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NestedBinaryOperator_IsStripped()
    {
        // Simulates IS SQL from MySQL which wraps binary operators in parentheses
        var text = "SELECT `b`.`book_id` AS `book_id` FROM `library_catalog`.`book` AS `b` INNER JOIN `library_catalog`.`book_author` AS `ba` ON ((`b`.`book_id` = `ba`.`book_id`) AND (`ba`.`display_order` > 1))";

        var actual = GetActualSelectText(text);
        var expected = "SELECT `b`.`book_id` AS `book_id` FROM `library_catalog`.`book` AS `b` INNER JOIN `library_catalog`.`book_author` AS `ba` ON `b`.`book_id` = `ba`.`book_id` AND `ba`.`display_order` > 1";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NowFunction_IsPreserved()
    {
        var text = """
        SELECT
            book_id,
            NOW() AS queried_at
        FROM book
        WHERE NOW() > publication_year;
        """;

        var actual = GetActualSelectText(text);
        Assert.Contains("NOW()", actual);
        Assert.DoesNotContain("CURRENT_TIMESTAMP()", actual);
    }

    [Fact]
    public void ExistsWithLimit_LimitIsPreserved()
    {
        var text = """
        SELECT
            book_id
        FROM book
        WHERE EXISTS (SELECT 1 FROM book_author WHERE book_author.book_id = book.book_id LIMIT 1);
        """;

        var actual = GetActualSelectText(text);
        Assert.Contains("LIMIT 1", actual);
    }

    [Fact]
    public void ExistsIsFalse_IsPreservedWithLimit()
    {
        var text = """
        SELECT
            book_id
        FROM book
        WHERE EXISTS (SELECT 1 FROM book_author WHERE book_author.book_id = book.book_id LIMIT 1) IS FALSE;
        """;

        var actual = GetActualSelectText(text);
        Assert.Contains("EXISTS", actual);
        Assert.Contains("IS FALSE", actual);
        Assert.Contains("LIMIT 1", actual);
    }

    [Fact]
    public void NonExistsIsFalse_RemainsIsFalse()
    {
        var text = """
        SELECT
            book_id
        FROM book
        WHERE (publication_year > 2020) IS FALSE;
        """;

        var actual = GetActualSelectText(text);
        Assert.Contains("IS FALSE", actual);
    }

    [Fact]
    public void InSubquery_IsNormalizedInItsOwnSelectScope()
    {
        var text = """
        SELECT
            book_id
        FROM book
        WHERE book_id IN (SELECT book_id FROM book_author WHERE book_author.book_id = book.book_id);
        """;

        var actual = GetActualSelectText(text);
        Assert.Contains(" IN (", actual);
        Assert.Contains("FROM `library_catalog`.`book_author`", actual);
        Assert.Contains("WHERE `library_catalog`.`book_author`.`book_id` = `library_catalog`.`book`.`book_id`", actual);
    }

    [Fact]
    public void BetweenExpression_IsNormalized()
    {
        var text = """
        SELECT
            book_id
        FROM book
        WHERE publication_year BETWEEN 1900 AND 2020;
        """;

        var actual = GetActualSelectText(text);
        Assert.Contains("`library_catalog`.`book`.`publication_year` BETWEEN 1900 AND 2020", actual);
    }

    [Fact]
    public void CaseExpression_IsNormalized()
    {
        var text = """
        SELECT
            CASE
                WHEN publication_year > 2000 THEN full_title
                ELSE description
            END AS selected_text
        FROM book;
        """;

        var actual = GetActualSelectText(text);
        Assert.Contains("CASE WHEN `library_catalog`.`book`.`publication_year` > 2000 THEN `library_catalog`.`book`.`full_title` ELSE `library_catalog`.`book`.`description` END AS `selected_text`", actual);
    }

    [Fact]
    public void InListExpression_IsNormalized()
    {
        var text = """
        SELECT
            book_id
        FROM book
        WHERE publication_year IN (1900, 2000, 2020);
        """;

        var actual = GetActualSelectText(text);
        Assert.Contains("`library_catalog`.`book`.`publication_year` IN (1900, 2000, 2020)", actual);
    }

    [Theory]
    [InlineData("CASE book_id WHEN 1 THEN full_title END", "CASE `book_id` WHEN 1 THEN `full_title` END")]
    [InlineData("CASE book_id WHEN 1 THEN full_title ELSE description END", "CASE `book_id` WHEN 1 THEN `full_title` ELSE `description` END")]
    [InlineData("CASE WHEN book_id = 1 THEN full_title END", "CASE WHEN `book_id` = 1 THEN `full_title` END")]
    public void CaseExpression_OptionalArms_AreNormalized(string expression, string expected)
    {
        string actual = GetActualSelectText($"SELECT {expression} AS result", usePseudoTables: false);

        Assert.Equal($"SELECT {expected} AS `result`", actual);
    }

    [Theory]
    [InlineData("SELECT d.book_id FROM (SELECT book_id FROM book) AS d", "SELECT `d`.`book_id` AS `book_id` FROM (SELECT `book_id` AS `book_id` FROM `book`) AS `d`")]
    [InlineData("WITH recent AS (SELECT book_id FROM book) SELECT book_id FROM recent", "WITH `recent` AS (SELECT `book_id` AS `book_id` FROM `book`) SELECT `book_id` AS `book_id` FROM `recent`")]
    [InlineData("WITH recent(id) AS (SELECT book_id FROM book) SELECT id FROM recent", "WITH `recent` (`id`) AS (SELECT `book_id` AS `book_id` FROM `book`) SELECT `id` AS `id` FROM `recent`")]
    [InlineData("SELECT book_id FROM book UNION SELECT book_id FROM book_author", "SELECT `book_id` AS `book_id` FROM `book` UNION SELECT `book_id` AS `book_id` FROM `book_author`")]
    [InlineData("SELECT EXISTS(SELECT 1 FROM book) AS present", "SELECT EXISTS (SELECT 1 FROM `book`) AS `present`")]
    public void NoPseudoTables_NestedQueries_AreNormalized(string sql, string expected)
    {
        Assert.Equal(expected, GetActualSelectText(sql, usePseudoTables: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FunctionCall_NullArguments_ArePreserved(bool withoutList)
    {
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        var expression = new FunctionCall(new ObjectName([new Identifier("schema"), new Identifier("NOW")]))
        {
            Arguments = withoutList ? new FunctionArguments.None() : new FunctionArguments.List(),
        };

        var actual = Assert.IsType<FunctionCall>(normalizer.NormalizeExpression(expression));

        Assert.Equal(expression.Name, actual.Name);
        if (withoutList)
        {
            Assert.Same(expression.Arguments, actual.Arguments);
            return;
        }
        var arguments = Assert.IsType<FunctionArguments.List>(actual.Arguments);
        Assert.Null(arguments.Arguments);
        Assert.Null(arguments.Clauses);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LimitWithoutOffset_IsNormalized(bool commaSeparated)
    {
        Select select = GetNormalizedSelect("SELECT book_id FROM book LIMIT 5");
        var expression = new Nested(new SingleIdentifier(new Identifier("row_count")));
        Limit limit = commaSeparated ? new Limit.MyCommaSeparated(expression, null) : new Limit.MyLimitOffset(expression, null);

        Select actual = GetNormalizedSelect(select with { Limit = limit }, usePseudoTables: false);

        Assert.Equal(limit.GetType(), actual.Limit!.GetType());
        Assert.Equal("LIMIT `row_count`", actual.Limit.ToSql());
    }

    [Fact]
    public void UnaryOperatorExpression_IsNormalized()
    {
        var text = """
        SELECT
            book_id
        FROM book
        WHERE NOT (publication_year > 2000);
        """;

        var actual = GetActualSelectText(text);
        Assert.Contains("NOT `library_catalog`.`book`.`publication_year` > 2000", actual);
    }

    [Theory]
    [InlineData("a IS TRUE", "`a` IS TRUE")]
    [InlineData("a IS UNKNOWN", "`a` IS UNKNOWN")]
    [InlineData("a IS DISTINCT FROM b", "`a` IS DISTINCT FROM `b`")]
    [InlineData("a AT TIME ZONE b", "`a` AT TIME ZONE `b`")]
    [InlineData("a LIKE b", "`a` LIKE `b`")]
    [InlineData("a ILIKE b", "`a` ILIKE `b`")]
    [InlineData("a SIMILAR TO b", "`a` SIMILAR TO `b`")]
    [InlineData("a REGEXP b", "`a` REGEXP `b`")]
    [InlineData("a = ANY(b)", "`a` = ANY(`b`)")]
    [InlineData("a.*", "`a`.*")]
    [InlineData("INTERVAL a DAY", "INTERVAL `a` DAY")]
    [InlineData("(SELECT a AS x)", "(SELECT `a` AS `x`)")]
    [InlineData("(a, b)", "(`a`, `b`)")]
    [InlineData("POSITION(a IN b)", "POSITION(`a` IN `b`)")]
    [InlineData("CAST(a AS INT)", "CAST(`a` AS INT)")]
    [InlineData("a::INT", "`a`::INT")]
    [InlineData("f(a) OVER (PARTITION BY b ORDER BY c)", "f(`a`) OVER (PARTITION BY `b` ORDER BY `c`)")]
    [InlineData("f(a) OVER ()", "f(`a`) OVER ()")]
    [InlineData("f(a) OVER (ORDER BY b)", "f(`a`) OVER (ORDER BY `b`)")]
    [InlineData("ARRAY(SELECT a AS x)", "ARRAY(SELECT `a` AS `x`)")]
    [InlineData("(ROW(a)).*", "(ROW(`a`)).*")]
    [InlineData("a OPERATOR(+) b", "`a` OPERATOR(+) `b`")]
    [InlineData("OPERATOR(+) a", "OPERATOR(+) `a`")]
    [InlineData("value NOT SIMILAR TO (pattern) ESCAPE '!'", "`value` NOT SIMILAR TO (`pattern`) ESCAPE '!'")]
    public void NormalizeExpression_TraversesAdditionalExpressionTypes(string sql, string expected)
    {
        Assert.Equal(expected, GetNormalizedExpressionText(sql, flatten: false));
    }

    [Theory]
    [InlineData("CONVERT((value) USING utf8mb4)", "CONVERT(`value` USING utf8mb4)", "CONVERT((`value`) USING utf8mb4)")]
    [InlineData("CONVERT((value), INT)", "CONVERT(`value`, INT)", "CONVERT((`value`), INT)")]
    public void NormalizeExpression_TraversesConvert(string sql, string flattened, string unflattened)
    {
        Assert.Equal(flattened, GetNormalizedExpressionText(sql, flatten: true));
        Assert.Equal(unflattened, GetNormalizedExpressionText(sql, flatten: false));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void NormalizeExpression_TraversesArrayRowAndCompositeExpressions(bool hasLowerBound, bool hasUpperBound)
    {
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        Expression expression = new CompositeAccess.Field(
            new ArraySubscript(
                new ArrayConstructor.Elements([new SingleIdentifier(new Identifier("value"))]),
                [new ArraySubscriptDimension.Slice(
                    hasLowerBound ? new SingleIdentifier(new Identifier("lower_bound")) : null,
                    hasUpperBound ? new SingleIdentifier(new Identifier("upper_bound")) : null)]),
            new Identifier("field_name"));

        Expression actual = normalizer.NormalizeExpressionNoFlatten(expression);
        Expression row = normalizer.NormalizeExpression(new RowConstructor([new SingleIdentifier(new Identifier("value"))]));

        string lower = hasLowerBound ? "`lower_bound`" : "";
        string upper = hasUpperBound ? "`upper_bound`" : "";
        Assert.Equal($"ARRAY[`value`][{lower}:{upper}].`field_name`", actual.ToSql());
        Assert.Equal("ROW(`value`)", row.ToSql());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NormalizeExpression_PreservesNonRecursiveNodes(bool typedString)
    {
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        Expression expression = typedString ? new TypedString("1", new DataType.Int()) : new Wildcard();

        Assert.Same(expression, normalizer.NormalizeExpression(expression));
        Assert.Same(expression, normalizer.NormalizeExpressionNoFlatten(expression));
    }

    [Theory]
    [InlineData("INTERVAL '1 day'")]
    [InlineData("INTERVAL(3) '1.234 seconds'")]
    [InlineData("INTERVAL '1-2' YEAR TO MONTH")]
    public void NormalizeExpression_PreservesIntervalLiteralSyntax(string sql)
    {
        Assert.Equal(sql, GetNormalizedExpressionText(sql, flatten: true));
        Assert.Equal(sql, GetNormalizedExpressionText(sql, flatten: false));
    }

    [Theory]
    [InlineData("stamp AT LOCAL", "`stamp` AT LOCAL")]
    [InlineData("value BETWEEN SYMMETRIC lower AND upper", "`value` BETWEEN SYMMETRIC `lower` AND `upper`")]
    [InlineData("value NOT BETWEEN ASYMMETRIC lower AND upper", "`value` NOT BETWEEN ASYMMETRIC `lower` AND `upper`")]
    [InlineData("value LIKE pattern ESCAPE escape_value", "`value` LIKE `pattern` ESCAPE `escape_value`")]
    [InlineData("value ILIKE pattern ESCAPE escape_value", "`value` ILIKE `pattern` ESCAPE `escape_value`")]
    [InlineData("value SIMILAR TO pattern ESCAPE escape_value", "`value` SIMILAR TO `pattern` ESCAPE `escape_value`")]
    [InlineData("value LIKE ALL(pattern)", "`value` LIKE ALL (`pattern`)")]
    [InlineData("value ILIKE SOME(pattern)", "`value` ILIKE SOME (`pattern`)")]
    [InlineData("value LIKE pattern ESCAPE '!'", "`value` LIKE `pattern` ESCAPE '!'")]
    [InlineData("value ILIKE pattern ESCAPE '!'", "`value` ILIKE `pattern` ESCAPE '!'")]
    [InlineData("value SIMILAR TO pattern ESCAPE '!'", "`value` SIMILAR TO `pattern` ESCAPE '!'")]
    public void NormalizeExpression_PreservesPredicateModifiers(string sql, string expected)
    {
        Assert.Equal(expected, GetNormalizedExpressionText(sql, flatten: true));
        Assert.Equal(expected, GetNormalizedExpressionText(sql, flatten: false));
    }

    [Theory]
    [InlineData("LIKE", "ANY")]
    [InlineData("ILIKE", "SOME")]
    public void NormalizeExpression_QuantifiedPattern_PreservesRequiredNesting(string op, string quantifier)
    {
        string sql = $"value {op} {quantifier} ((pattern))";

        Assert.Equal($"`value` {op} {quantifier} (`pattern`)", GetNormalizedExpressionText(sql, flatten: true));
        Assert.Equal($"`value` {op} {quantifier} ((`pattern`))", GetNormalizedExpressionText(sql, flatten: false));
    }

    [Theory]
    [InlineData("LIKE")]
    [InlineData("ILIKE")]
    public void NormalizeExpression_QuantifiedSubquery_NormalizesItsSelectWithoutAddingExpressionNesting(string op)
    {
        string sql = $"value {op} ANY (SELECT pattern AS result)";
        string expected = $"`value` {op} ANY (SELECT `pattern` AS `result`)";

        Assert.Equal(expected, GetNormalizedExpressionText(sql, flatten: true));
        Assert.Equal(expected, GetNormalizedExpressionText(sql, flatten: false));
    }

    private static string GetNormalizedExpressionText(string sqlText, bool flatten)
    {
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var parser = new Parser();
        var expression = parser.ExpressionParser.ParseExpr(new ParserState(Grammar.All, [.. new GenericLexer().Tokenize(sqlText)]));
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        var normalized = flatten ? normalizer.NormalizeExpression(expression) : normalizer.NormalizeExpressionNoFlatten(expression);
        return normalized.ToSql();
    }

    [Fact]
    public void NormalizeExpression_Flatten_StripsNesting()
    {
        var actual = GetNormalizedExpressionText("(a + b) IS NULL", flatten: true);
        Assert.DoesNotContain("(", actual);
        Assert.Contains("IS NULL", actual);
    }

    [Fact]
    public void NormalizeExpression_NoFlatten_KeepsNesting()
    {
        var actual = GetNormalizedExpressionText("(a + b) IS NULL", flatten: false);
        Assert.Contains("(", actual);
    }

    [Fact]
    public void NormalizeExpression_CompoundIdentifier_WithoutPseudoTables()
    {
        var actual = GetNormalizedExpressionText("t.col = col2", flatten: true);
        Assert.Contains("t", actual);
        Assert.Contains("col2", actual);
    }

    [Fact]
    public void IsNullExpression_IsNormalized()
    {
        var text = "SELECT book_id FROM book WHERE description IS NOT NULL;";

        var actual = GetActualSelectText(text);
        Assert.Contains("`library_catalog`.`book`.`description` IS NOT NULL", actual);
    }

    [Fact]
    public void CastExpression_IsNormalized()
    {
        var text = "SELECT CAST(publication_year AS CHAR(10)) AS year_text FROM book;";

        var actual = GetActualSelectText(text);
        Assert.Contains("CAST(`library_catalog`.`book`.`publication_year` AS CHAR(10))", actual);
    }

    [Fact]
    public void CountQualifiedWildcard_IsNormalized()
    {
        var text = "SELECT COUNT(b.*) AS cnt FROM book AS b;";

        var actual = GetActualSelectText(text);
        Assert.Contains("COUNT(`b`.*)", actual);
    }

    [Fact]
    public void CountWildcard_IsPreserved()
    {
        var text = "SELECT COUNT(*) AS cnt FROM book;";

        var actual = GetActualSelectText(text);
        Assert.Contains("COUNT(*)", actual);
    }

    [Fact]
    public void NamedFunctionArgument_IsNormalized()
    {
        var text = "SELECT FOO(name => publication_year) AS val FROM book;";

        var actual = GetActualSelectText(text);
        Assert.Contains("`library_catalog`.`book`.`publication_year`", actual);
        Assert.Contains("=>", actual);
    }

    [Theory]
    [InlineData("RIGHT JOIN")]
    [InlineData("FULL OUTER JOIN")]
    [InlineData("LEFT JOIN")]
    public void OuterJoins_AreNormalized(string joinText)
    {
        var text = $"SELECT b.book_id AS book_id FROM book AS b {joinText} book_author AS ba ON b.book_id = ba.book_id;";

        var actual = GetActualSelectText(text);
        Assert.Contains("`library_catalog`.`book_author` AS `ba` ON `b`.`book_id` = `ba`.`book_id`", actual);
    }

    [Fact]
    public void JoinUsing_IsNotSupported()
    {
        var text = "SELECT b.book_id AS book_id FROM book AS b JOIN book_author AS ba USING (book_id);";

        Assert.Throws<NotImplementedException>(() => GetActualSelectText(text));
    }

    [Fact]
    public void ValuesQuery_NormalizesExpressionsAndPreservesRows()
    {
        string actual = GetActualSelectText("VALUES ((1), 2), (3, (4))");

        Assert.Equal("VALUES (1, 2), (3, 4)", actual);
    }

    [Theory]
    [InlineData("SELECT * FROM book")]
    [InlineData("SELECT b.* FROM book AS b")]
    public void SelectWildcard_Throws(string text)
    {
        Assert.Throws<Errors.DefinitionException.ViewSelectWildcard>(() => GetActualSelectText(text));
    }

    [Fact]
    public void SelectExpressionWithoutAlias_Throws()
    {
        Assert.Throws<Errors.DefinitionException.ViewSelectWithoutAlias>(() => GetActualSelectText("SELECT 1 + 1 FROM book"));
    }

    [Fact]
    public void DerivedTable_IsNormalized()
    {
        var text = "SELECT d.book_id AS book_id FROM (SELECT book_id FROM book) AS d;";

        var actual = GetActualSelectText(text);
        Assert.Contains("FROM (SELECT `library_catalog`.`book`.`book_id` AS `book_id` FROM `library_catalog`.`book`) AS `d`", actual);
    }

    [Fact]
    public void GroupByAndHaving_AreNormalized()
    {
        var text = "SELECT publisher AS publisher, COUNT(book_id) AS cnt FROM book GROUP BY publisher HAVING COUNT(book_id) > 1;";

        var actual = GetActualSelectText(text);
        Assert.Contains("GROUP BY `library_catalog`.`book`.`publisher` HAVING COUNT(`library_catalog`.`book`.`book_id`) > 1", actual);
    }

    [Fact]
    public void LimitOffset_IsNormalized()
    {
        var actual = GetActualSelectText("SELECT book_id FROM book ORDER BY book_id LIMIT 5 OFFSET 10");
        Assert.Contains("ORDER BY `library_catalog`.`book`.`book_id` LIMIT 5 OFFSET 10", actual);
    }

    [Fact]
    public void LimitCommaSeparated_IsNormalized()
    {
        var actual = GetActualSelectText("SELECT book_id FROM book ORDER BY book_id LIMIT 10, 5");
        Assert.Contains("SELECT `library_catalog`.`book`.`book_id`", actual);
        Assert.Contains("ORDER BY `library_catalog`.`book`.`book_id` LIMIT 10, 5", actual);
    }

    [Fact]
    public void ParenthesizedSelectWithOrderByLimit_IsNormalized()
    {
        var actual = GetActualSelectText("(SELECT book_id FROM book) ORDER BY 1 LIMIT 5");
        Assert.DoesNotContain("(", actual);
        Assert.Contains("SELECT `library_catalog`.`book`.`book_id`", actual);
        Assert.Contains("ORDER BY", actual);
        Assert.Contains("LIMIT 5", actual);
    }

    [Fact]
    public void ParenthesizedSetOperation_IsDenestedByFlatteningNormalization()
    {
        Select normalized = GetNormalizedSelect("(SELECT book_id FROM book UNION SELECT book_id FROM book_author) INTERSECT SELECT book_id FROM book");
        SelectBody.SetOperation outer = Assert.IsType<SelectBody.SetOperation>(normalized.Body);
        Assert.IsType<SelectBody.SetOperation>(outer.Left);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParenthesizedSetOperation_InsideDerivedTableFollowsRequestedFlattening(bool flatten)
    {
        const string sql = "SELECT d.book_id FROM ((SELECT book_id FROM book UNION SELECT book_id FROM book_author) INTERSECT SELECT book_id FROM book) AS d";
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        var query = Assert.IsType<Select>(new Parser().ParseStatement(new ParserState(Grammar.All, [.. new GenericLexer().Tokenize(sql)])));

        Select normalized = normalizer.NormalizeSelect(query, flatten: flatten);

        SelectBody.SimpleSelectQuery selectBody = Assert.IsType<SelectBody.SimpleSelectQuery>(normalized.Body);
        TableWithJoins from = Assert.Single(selectBody.Query.From!);
        TableFactor.Derived derived = Assert.IsType<TableFactor.Derived>(from.Relation);
        SelectBody.SetOperation outer = Assert.IsType<SelectBody.SetOperation>(derived.SubQuery.Body);
        SelectBody left = flatten
            ? outer.Left
            : Assert.IsType<SelectBody.Nested>(outer.Left).Query.Body;
        Assert.IsType<SelectBody.SetOperation>(left);
    }

    [Fact]
    public void ParenthesizedSelectWithInnerClauses_RemainsNestedWhenFlattening()
    {
        Select normalized = GetNormalizedSelect("(SELECT book_id FROM book ORDER BY book_id LIMIT 5)");
        SelectBody.Nested nested = Assert.IsType<SelectBody.Nested>(normalized.Body);
        Assert.NotNull(nested.Query.OrderBy);
        Assert.NotNull(nested.Query.Limit);
    }

    [Fact]
    public void ParenthesizedSelectOrderByColumn_UsesOutputColumnName()
    {
        var actual = GetActualSelectText("(SELECT book_id FROM book) ORDER BY book_id");
        Assert.Contains("ORDER BY `book_id`", actual);
    }

    [Fact]
    public void UnionOrderByColumn_UsesOutputColumnName()
    {
        var actual = GetActualSelectText("(SELECT book_id FROM book) UNION (SELECT book_id FROM book_author) ORDER BY book_id");
        Assert.Contains("ORDER BY `book_id`", actual);
    }

    [Fact]
    public void NoPseudoTables_IdentifiersAreOnlyQuoted()
    {
        var actual = GetActualSelectText("SELECT book_id, b.full_title FROM book AS b", usePseudoTables: false);
        Assert.Equal("SELECT `book_id` AS `book_id`, `b`.`full_title` AS `full_title` FROM `book` AS `b`", actual);
    }

    [Fact]
    public void AliasedNestedJoin_IsPreserved()
    {
        var actual = GetActualSelectText("SELECT n.book_id AS book_id FROM (book AS b JOIN book_author AS ba ON b.book_id = ba.book_id) AS n", usePseudoTables: false);
        Assert.Contains(") AS `n`", actual);
    }

    [Fact]
    public void InnerSelectQueryOrderByAndLimit_AreNormalized()
    {
        var actual = GetActualSelectText("(SELECT book_id FROM book ORDER BY book_id LIMIT 5)");
        Assert.Contains("ORDER BY `library_catalog`.`book`.`book_id`", actual);
        Assert.Contains("LIMIT 5", actual);
    }

    [Fact]
    public void DerivedTableOrderBy_ResolvesAgainstItsOwnSources()
    {
        var actual = GetActualSelectText("SELECT d.book_id AS book_id FROM (SELECT book_id FROM book ORDER BY full_title LIMIT 5) AS d");
        Assert.Contains("ORDER BY `library_catalog`.`book`.`full_title` LIMIT 5) AS `d`", actual);
    }

    [Fact]
    public void CrossJoin_IsPreserved()
    {
        var actual = GetActualSelectText("SELECT b.book_id AS book_id FROM book AS b CROSS JOIN book_author AS ba");
        Assert.Contains("CROSS JOIN `library_catalog`.`book_author` AS `ba`", actual);
    }

    [Fact]
    public void SelectWithoutFrom_IsNormalized()
    {
        var actual = GetActualSelectText("SELECT 1 AS x");
        Assert.Equal("SELECT 1 AS `x`", actual);
    }

    [Fact]
    public void RepeatedlyNestedJoin_IsFlattened()
    {
        string actual = GetActualSelectText("SELECT b.book_id FROM ((book AS b INNER JOIN book_author AS ba ON b.book_id = ba.book_id))");

        Assert.DoesNotContain("(", actual);
        Assert.Contains("INNER JOIN `library_catalog`.`book_author` AS `ba`", actual);
    }

    [Fact]
    public void PseudoTableWithoutSchema_IsNormalized()
    {
        _selectableSources.AddExternalSource("temporary", new PseudoTable("temporary", null, ["id"], PseudoTableType.CommonTableExpression));

        string actual = GetActualSelectText("SELECT id FROM temporary");

        Assert.Contains("FROM `temporary`", actual);
        Assert.Contains("AS `id`", actual);
    }

    [Fact]
    public void CteFromIdentifier_IsNormalized()
    {
        Select select = GetNormalizedSelect("WITH recent AS (SELECT book_id FROM book) SELECT book_id FROM recent", usePseudoTables: false);
        CommonTableExpression cte = select.CommonTableExpression!;
        select = select with { CommonTableExpression = cte with { Tables = [Assert.Single(cte.Tables) with { From = new Identifier("source") }] } };

        Select actual = GetNormalizedSelect(select, usePseudoTables: false);

        Assert.Equal("`source`", Assert.Single(actual.CommonTableExpression!.Tables).From!.ToSql());
    }

    [Theory]
    [InlineData("simple_name", QuoteStyle.Ansi, IdentifierQuotationHandling.Always, "\"simple_name\"", Label = "always quote unquoted name")]
    [InlineData("@session_var", QuoteStyle.Backticks, IdentifierQuotationHandling.Always, "@session_var", Label = "always preserve session variable")]
    [InlineData("`has-dash`", QuoteStyle.Backticks, IdentifierQuotationHandling.IfSpecial, "`has-dash`", Label = "if special retain quoted name")]
    [InlineData("simple_name", QuoteStyle.Backticks, IdentifierQuotationHandling.IfSpecial, "simple_name", Label = "if special leave simple name")]
    [InlineData("`has-dash`", QuoteStyle.Backticks, IdentifierQuotationHandling.OnlyIfSpecial, "`has-dash`", Label = "only special remains quoted")]
    [InlineData("`simple_name`", QuoteStyle.Backticks, IdentifierQuotationHandling.OnlyIfSpecial, "simple_name", Label = "only special removes simple quotes")]
    [InlineData("`NOW`", QuoteStyle.Backticks, IdentifierQuotationHandling.IfSpecialOrFunction, "`NOW`", Label = "if function retain function quote")]
    [InlineData("simple_name", QuoteStyle.Backticks, IdentifierQuotationHandling.IfSpecialOrFunction, "simple_name", Label = "if function leave simple name")]
    [InlineData("`NOW`", QuoteStyle.Backticks, IdentifierQuotationHandling.OnlyIfSpecialOrFunction, "`NOW`", Label = "only function remains quoted")]
    [InlineData("`simple_name`", QuoteStyle.Backticks, IdentifierQuotationHandling.OnlyIfSpecialOrFunction, "simple_name", Label = "only function removes simple quotes")]
    [InlineData("`original_name`", QuoteStyle.Ansi, IdentifierQuotationHandling.LeaveOriginal, "`original_name`", Label = "leave original quote style")]
    public void NormalizeSingleIdentifier_IdentifierQuotationHandling(string givenText, QuoteStyle quoteStyle, IdentifierQuotationHandling identifierQuotationHandling, string expectedIdentifier)
    {
        var actual = GetNormalizedIdentifier(givenText, quoteStyle, identifierQuotationHandling);
        Assert.Equal(expectedIdentifier, actual.ToSql());
    }

    [Fact]
    public void ExpressionCollations_NormalizeOperandReferencesAndFlattenGrouping()
    {
        Select actual = GetNormalizedSelect("SELECT (full_title || description) COLLATE app.locale AS title FROM book");
        SimpleSelect query = Assert.IsType<SelectBody.SimpleSelectQuery>(actual.Body).Query;
        Expression expression = Assert.IsType<SimpleSelectItem.ExpressionWithAlias>(Assert.Single(query.Selections)).Expression;
        var collate = Assert.IsType<Collate>(expression);
        var operand = Assert.IsType<Expressions.BinaryOperator>(collate.Expression);

        Assert.Equal("`library_catalog`.`book`.`full_title`", operand.Left.ToSql());
        Assert.Equal("`library_catalog`.`book`.`description`", operand.Right.ToSql());
        Assert.Equal("`app`.`locale`", collate.Collation.ToSql());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpressionCollations_FollowRequestedFlattening(bool flatten)
    {
        var parser = new Parser();
        var state = new ParserState(Grammar.All, [.. new GenericLexer().Tokenize("(full_title || description) COLLATE app.locale")]);
        Expression expression = parser.ExpressionParser.ParseExpr(state);
        var normalizationSettings = new Core.Configuration.Parsing.NormalizationSettings
        {
            IdentifierQuotationHandling = IdentifierQuotationHandling.Always
        };
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(normalizationSettings), []);
        var componentNormalizer = new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider());
        var normalizer = new Normalizer(config, componentNormalizer);

        Expression actual = flatten
            ? normalizer.NormalizeExpression(expression)
            : normalizer.NormalizeExpressionNoFlatten(expression);

        var collate = Assert.IsType<Collate>(actual);
        Expression operand = flatten ? collate.Expression : Assert.IsType<Nested>(collate.Expression).Expression;
        var binary = Assert.IsType<Expressions.BinaryOperator>(operand);
        Assert.Equal("`full_title`", binary.Left.ToSql());
        Assert.Equal("`description`", binary.Right.ToSql());
        Assert.Equal("`app`.`locale`", collate.Collation.ToSql());
        if (!flatten)
        {
            Assert.Equal("(`full_title` || `description`) COLLATE `app`.`locale`", actual.ToSql());
        }
        else
        {
            Assert.Equal("`full_title` || `description` COLLATE `app`.`locale`", actual.ToSql());
        }
    }

    [Theory]
    [InlineData(false, "($1 + $2)")]
    [InlineData(true, "$1 + $2")]
    public void PositionalParameters_NormalizationPreservesParametersAndRespectsFlattening(bool flatten, string expected)
    {
        var parser = new Parser();
        var state = new ParserState(Grammar.All, [.. new GenericLexer().Tokenize("($001 + $2)")]);
        Expression expression = parser.ExpressionParser.ParseExpr(state);
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));

        Expression actual = flatten ? normalizer.NormalizeExpression(expression) : normalizer.NormalizeExpressionNoFlatten(expression);

        Assert.Equal(expected, actual.ToSql());
        Assert.Empty(actual.GetReferencedItems(new ReferencedItemsManager { Filters = ObjectNameFilters.All }));
    }

    [Fact]
    public void ArraySubscripts_NormalizationPreservesOperationBoundaries()
    {
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        var array = new SingleIdentifier(new Identifier("arr"));
        var first = new ArraySubscriptDimension.Index(new LiteralValue(new Value.Number("1", false)));
        var second = new ArraySubscriptDimension.Index(new LiteralValue(new Value.Number("2", false)));
        var multidimensional = new ArraySubscript(array, [first, second]);
        var sequential = new ArraySubscript(new Nested(new ArraySubscript(array, [first])), [second]);

        Assert.NotEqual(normalizer.NormalizeExpression(multidimensional), normalizer.NormalizeExpression(sequential));
        Assert.Equal("`arr`[1][2]", normalizer.NormalizeExpressionNoFlatten(multidimensional).ToSql());
        Assert.Equal("(`arr`[1])[2]", normalizer.NormalizeExpressionNoFlatten(sequential).ToSql());
    }

    [Fact]
    public void NestedArrayConstructors_NormalizationCanonicalizesOptionalKeywords()
    {
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        var inner = new ArrayConstructor.Elements([new SingleIdentifier(new Identifier("value"))]);
        var explicitKeyword = new ArrayConstructor.Elements([inner]);
        var omittedKeyword = new ArrayConstructor.Elements([inner with { UseArrayKeyword = false }]);

        Assert.Equal(normalizer.NormalizeExpression(explicitKeyword), normalizer.NormalizeExpression(omittedKeyword));
        Assert.Equal("ARRAY[[`value`]]", normalizer.NormalizeExpressionNoFlatten(omittedKeyword).ToSql());
        Assert.Equal("ARRAY[ARRAY[`value`]]", normalizer.NormalizeExpressionNoFlatten(explicitKeyword).ToSql());
    }

    [Theory]
    [InlineData("TRIM((value))", "TRIM(BOTH FROM value)", "TRIM((`value`))")]
    [InlineData("TRIM((value), (characters))", "TRIM(BOTH characters FROM value)", "TRIM((`value`), (`characters`))")]
    [InlineData("TRIM(LEADING (characters) FROM (value))", "TRIM(LEADING characters FROM value)", "TRIM(LEADING (`characters`) FROM (`value`))")]
    public void Trim_NormalizesOperandsAndCanonicalizesSyntax(string sourceSql, string deparsedSql, string expectedPrintable)
    {
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        var parser = new Parser();
        Expression source = Parse(sourceSql);
        Expression deparsed = Parse(deparsedSql);

        Assert.Equal(normalizer.NormalizeExpression(deparsed), normalizer.NormalizeExpression(source));
        Assert.Equal(expectedPrintable, normalizer.NormalizeExpressionNoFlatten(source).ToSql());

        Expression Parse(string sql)
        {
            return parser.ExpressionParser.ParseExpr(new ParserState(Grammar.All, [.. new GenericLexer().Tokenize(sql)]));
        }
    }

    [Theory]
    [InlineData("WITH result AS (SELECT (1 + 2) AS id) SELECT id FROM result")]
    [InlineData("WITH result(id) AS (SELECT (1 + 2)) SELECT id FROM result")]
    [InlineData("WITH result AS (VALUES ((1 + 2), 0)) SELECT column1 FROM result")]
    [InlineData("WITH result(first, id) AS (INSERT INTO items SELECT (1 + 2) AS id RETURNING (1 + 2), (1 + 2) AS id) SELECT id FROM result")]
    [InlineData("WITH result AS (UPDATE items SET id = (1 + 2) FROM other WHERE id = (1 + 2) RETURNING (1 + 2) AS id) SELECT id FROM result")]
    [InlineData("WITH result AS (DELETE FROM items USING other WHERE id = (1 + 2) RETURNING (1 + 2) AS id) SELECT id FROM result")]
    [InlineData("WITH result AS (INSERT INTO items VALUES ((1 + 2), 0) ON CONFLICT ((id + (1 + 2))) WHERE id = (1 + 2) DO UPDATE SET id = (1 + 2) WHERE id = (1 + 2) RETURNING id) SELECT id FROM result")]
    [InlineData("WITH result AS (WITH source AS (SELECT (1 + 2) AS id) INSERT INTO items SELECT id FROM source RETURNING id) SELECT id FROM result")]
    [InlineData("SELECT derived.id FROM (SELECT (1 + 2) AS id) AS derived")]
    [InlineData("SELECT items.id FROM (items JOIN other ON items.id = (1 + 2)) AS joined")]
    [InlineData("SELECT items.id FROM (items JOIN other ON items.id = (1 + 2))")]
    public void QueryNormalization_PropagatesFlatteningToNestedPaths(string sql)
    {
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        var query = Assert.IsType<Select>(new Parser().ParseStatement(new ParserState(Grammar.All, [.. new GenericLexer().Tokenize(sql)])));
        Expression[] expressions = [new Subquery(query), new Exists(query, false), new ArrayConstructor.Subquery(query)];
        foreach (Expression expression in expressions)
        {
            string preserved = normalizer.NormalizeExpressionNoFlatten(expression).ToSql();
            string flattened = normalizer.NormalizeExpression(expression).ToSql();

            Assert.Equal(sql.Split("(1 + 2)").Length, preserved.Split("(1 + 2)").Length);
            Assert.DoesNotContain("(1 + 2)", flattened);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NormalizeSelect_FollowsRequestedFlatteningForNestedJoins(bool flatten)
    {
        const string sql = "SELECT (1 + 2) AS id FROM (items LEFT JOIN other ON items.id = other.id) RIGHT JOIN last ON items.id = last.id";
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        Normalizer normalizer = new(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        var query = Assert.IsType<Select>(new Parser().ParseStatement(new ParserState(Grammar.All, [.. new GenericLexer().Tokenize(sql)])));

        Select normalized = normalizer.NormalizeSelect(query, flatten: flatten);

        SimpleSelect body = Assert.IsType<SelectBody.SimpleSelectQuery>(normalized.Body).Query;
        Expression selection = Assert.IsType<SimpleSelectItem.ExpressionWithAlias>(Assert.Single(body.Selections)).Expression;
        TableWithJoins source = Assert.Single(body.From!);
        Assert.Equal(flatten ? 2 : 1, source.Joins!.Count);
        if (flatten)
        {
            Assert.IsType<Expressions.BinaryOperator>(selection);
            Assert.IsType<TableFactor.Table>(source.Relation);
        }
        else
        {
            Assert.IsType<Nested>(selection);
            Assert.IsType<TableFactor.NestedJoin>(source.Relation);
        }
    }

    [Theory]
    [InlineData(false, "(`id` + 1) NOT IN (SELECT (`value` + 1) FROM `items` WHERE (`flag` + 1) > 0)")]
    [InlineData(true, "`id` + 1 NOT IN (SELECT `value` + 1 FROM `items` WHERE `flag` + 1 > 0)")]
    public void InSubqueries_NormalizeBothSidesWithRequestedFlattening(bool flatten, string expected)
    {
        Assert.Equal(expected, GetNormalizedExpressionText("(id + 1) NOT IN (SELECT (value + 1) FROM items WHERE (flag + 1) > 0)", flatten));
    }

    [Theory]
    [InlineData(false, "(`left`) OPERATOR(`ops`.@>) ANY((`right`))", "OPERATOR(`ops`.@) (`value`)")]
    [InlineData(true, "`left` OPERATOR(`ops`.@>) ANY(`right`)", "OPERATOR(`ops`.@) `value`")]
    public void PostgresOperators_NormalizationTraversesOperandsAndSchema(bool flatten, string expectedBinary, string expectedUnary)
    {
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database", TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
        var binary = new PgBinaryOperator(new Nested(new SingleIdentifier(new Identifier("left"))), new PgOperatorReference("@>") { Schema = new Identifier("ops") }, new Nested(new SingleIdentifier(new Identifier("right")))) { Quantifier = AggregateQuantifier.Any };
        var unary = new PgUnaryOperator(new PgOperatorReference("@") { Schema = new Identifier("ops") }, new Nested(new SingleIdentifier(new Identifier("value"))));

        Expression normalizedBinary = flatten ? normalizer.NormalizeExpression(binary) : normalizer.NormalizeExpressionNoFlatten(binary);
        Expression normalizedUnary = flatten ? normalizer.NormalizeExpression(unary) : normalizer.NormalizeExpressionNoFlatten(unary);

        Assert.Equal(expectedBinary, normalizedBinary.ToSql());
        Assert.Equal(expectedUnary, normalizedUnary.ToSql());
        Assert.Equal(AggregateQuantifier.Any, Assert.IsType<PgBinaryOperator>(normalizedBinary).Quantifier);
    }

    [Theory]
    [InlineData("WITH changed (id) AS (INSERT INTO items DEFAULT VALUES ON CONFLICT ON CONSTRAINT unique_key DO NOTHING RETURNING items.*) SELECT 1 AS result", "ON CONSTRAINT `unique_key` DO NOTHING RETURNING `items`.*")]
    [InlineData("WITH changed (id) AS (INSERT INTO items VALUES (1) ON CONFLICT DO NOTHING RETURNING id) SELECT 1 AS result", "ON CONFLICT DO NOTHING RETURNING `id`")]
    [InlineData("WITH changed (id) AS (UPDATE items SET (left_id, right_id) = (source_left, source_right) RETURNING id AS result) SELECT 1 AS result", "SET (`left_id`, `right_id`) = (`source_left`, `source_right`)")]
    [InlineData("WITH changed (id) AS (WITH seed AS (SELECT 1 AS id) INSERT INTO items SELECT id FROM seed RETURNING *) SELECT 1 AS result", "INSERT INTO `items`")]
    [InlineData("WITH changed (id) AS (WITH seed AS (SELECT 1 AS id) UPDATE items SET id = 1 RETURNING id) SELECT 1 AS result", "UPDATE `items` SET `id` = 1")]
    [InlineData("WITH changed (id) AS (WITH seed AS (SELECT 1 AS id) DELETE FROM items RETURNING id) SELECT 1 AS result", "DELETE FROM `items`")]
    [InlineData("WITH changed (id) AS (DELETE items FROM items RETURNING id) SELECT 1 AS result", "DELETE `items` FROM `items`")]
    [InlineData("WITH changed (id) AS (INSERT INTO items VALUES (1) ON CONFLICT (id app.int_ops) DO NOTHING RETURNING id) SELECT 1 AS result", "ON CONFLICT (`id` `app`.`int_ops`) DO NOTHING")]
    [InlineData("WITH changed (id) AS (INSERT INTO items VALUES (1) ON CONFLICT (id app.int_ops (option = 1)) DO NOTHING RETURNING id) SELECT 1 AS result", "ON CONFLICT (`id` `app`.`int_ops` (`option` = 1)) DO NOTHING")]
    [InlineData("WITH changed (id) AS (INSERT INTO items VALUES (1) ON DUPLICATE KEY UPDATE id = 2 RETURNING id) SELECT 1 AS result", "ON DUPLICATE KEY UPDATE `id` = 2")]
    [InlineData("WITH changed (id) AS (SELECT 1 AS id) CYCLE id SET is_cycle USING path SELECT 1 AS result", "CYCLE `id` SET `is_cycle` USING `path`")]
    public void CteDml_NormalizesOptionalTargetsAndNestedClauses(string sql, string expected)
    {
        Select normalized = GetNormalizedSelect(sql, usePseudoTables: false);

        Assert.Contains(expected, normalized.ToSql());
        Assert.Equal(normalized.ToSql(), GetNormalizedSelect(normalized, usePseudoTables: false).ToSql());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RowsFrom_NormalizesTypedColumnsAndOptionalCollations(bool usePseudoTables, bool withAlias)
    {
        var parser = new TextParser(new GenericLexer(), new Parser());
        string alias = withAlias ? " AS mapped (first, second)" : "";
        var statement = Assert.IsType<Select>(Assert.Single(parser.ParseText($"SELECT 1 AS result FROM ROWS FROM (app.records() AS (first INT, second INT)){alias}")));
        var query = Assert.IsType<SelectBody.SimpleSelectQuery>(statement.Body);
        var rows = Assert.IsType<TableFactor.RowsFrom>(Assert.Single(query.Query.From!).Relation);
        rows.Functions[0].Columns![0] = rows.Functions[0].Columns![0] with
        {
            Collation = new ObjectName([new Identifier("app"), new Identifier("locale")])
        };

        Select normalized = GetNormalizedSelect(statement, usePseudoTables: usePseudoTables);

        Assert.Contains("`first` INT COLLATE `app`.`locale`, `second` INT", normalized.ToSql());
        if (withAlias)
        {
            Assert.Contains("AS `mapped` (`first`, `second`)", normalized.ToSql());
        }
    }

    [Theory]
    [InlineData("expression", "LIMIT `row_count`")]
    [InlineData("comma", "LIMIT `row_offset`, `row_count`")]
    [InlineData("offset", "LIMIT `row_count` OFFSET `row_offset`")]
    public void MySqlLimits_NormalizeCountAndOffset(string syntax, string expected)
    {
        Select select = GetNormalizedSelect("SELECT 1 AS result", usePseudoTables: false);
        var count = new Nested(new SingleIdentifier(new Identifier("row_count")));
        var offset = new Nested(new SingleIdentifier(new Identifier("row_offset")));
        Limit limit = syntax switch
        {
            "expression" => new Limit.ExpressionLimit(count),
            "comma" => new Limit.MyCommaSeparated(count, offset),
            "offset" => new Limit.MyLimitOffset(count, offset),
            _ => throw new ArgumentOutOfRangeException(nameof(syntax))
        };

        Select normalized = GetNormalizedSelect(select with { Limit = limit }, usePseudoTables: false);

        Assert.Equal(limit.GetType(), normalized.Limit!.GetType());
        Assert.Equal(expected, normalized.Limit.ToSql());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MySqlLimit_WithoutOffsetNormalizesCount(bool commaSeparated)
    {
        Select select = GetNormalizedSelect("SELECT 1 AS result", usePseudoTables: false);
        var count = new Nested(new SingleIdentifier(new Identifier("row_count")));
        Limit limit = commaSeparated ? new Limit.MyCommaSeparated(count, null) : new Limit.MyLimitOffset(count, null);

        Select normalized = GetNormalizedSelect(select with { Limit = limit }, usePseudoTables: false);

        Assert.Equal("LIMIT `row_count`", normalized.Limit!.ToSql());
    }

    [Theory]
    [InlineData("base")]
    [InlineData("`base`")]
    public void WindowFollowingBound_NormalizesItsOffset(string windowName)
    {
        string sql = GetActualSelectText($"""
            SELECT SUM(book_id) OVER ({windowName} ROWS BETWEEN (1) PRECEDING AND (2) FOLLOWING) AS total
            FROM book
            WINDOW {windowName} AS (ORDER BY publication_year)
            """);

        Assert.Contains("OVER (`base` ROWS BETWEEN 1 PRECEDING AND 2 FOLLOWING)", sql);
        Assert.Contains("WINDOW `base` AS (ORDER BY `library_catalog`.`book`.`publication_year`)", sql);
    }

    [Fact]
    public void NamedWindowReference_IsNormalizedWithoutBecomingAnInlineWindow()
    {
        string sql = GetActualSelectText("SELECT SUM(book_id) OVER w AS total FROM book WINDOW w AS (ORDER BY publication_year)");

        Assert.Contains("OVER `w` AS `total`", sql);
        Assert.Contains("WINDOW `w` AS (ORDER BY `library_catalog`.`book`.`publication_year`)", sql);
    }

    [Fact]
    public void VariadicFunctionArgument_NormalizesItsExpression()
    {
        string sql = GetActualSelectText("SELECT combine(VARIADIC (book_id)) AS result FROM book");

        Assert.Contains("VARIADIC `library_catalog`.`book`.`book_id`", sql);
    }

    [Fact]
    public void TableAliasColumns_AreUsedToResolveReferences()
    {
        string sql = GetActualSelectText("SELECT b.id FROM book AS b (id)");

        Assert.Equal("SELECT `b`.`id` AS `id` FROM `library_catalog`.`book` AS `b` (`id`)", sql);
    }

    [Fact]
    public void JoinWithoutRelation_NormalizesItsConditionOnASuppliedAst()
    {
        var parser = new TextParser(new GenericLexer(), new Parser());
        var query = Assert.IsType<Select>(Assert.Single(parser.ParseText(
            "SELECT book_id FROM book JOIN other ON (book_id) > 0")));
        var body = Assert.IsType<SelectBody.SimpleSelectQuery>(query.Body);
        SqlValueList<Join> joins = Assert.Single(body.Query.From!).Joins!;
        joins[0] = Assert.Single(joins) with { Relation = null };

        var normalized = Assert.IsType<SelectBody.SimpleSelectQuery>(GetNormalizedSelect(query).Body);
        Join join = Assert.Single(Assert.Single(normalized.Query.From!).Joins!);
        var inner = Assert.IsType<Core.Statements.Attributes.JoinOperator.Inner>(join.JoinOperator);
        var condition = Assert.IsType<JoinConstraint.On>(inner.JoinConstraint);

        Assert.Null(join.Relation);
        Assert.Equal("`library_catalog`.`book`.`book_id` > 0", condition.Expression.ToSql());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistsSubquery_PreservesWildcardExpressionsOnSuppliedAsts(bool qualified)
    {
        var parser = new TextParser(new GenericLexer(), new Parser());
        var query = Assert.IsType<Select>(Assert.Single(parser.ParseText("SELECT 1 FROM book")));
        var body = Assert.IsType<SelectBody.SimpleSelectQuery>(query.Body);
        Expression wildcard = qualified
            ? new QualifiedWildcard(new ObjectName([new Identifier("book")]))
            : new Wildcard();
        body.Query.Selections[0] = new SimpleSelectItem.UnnamedExpression(wildcard);
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database",
            TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(new Core.Configuration.Parsing.NormalizationSettings()), []);
        var normalizer = new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));

        var normalized = Assert.IsType<Exists>(normalizer.NormalizeExpression(new Exists(query, false)));

        Assert.Contains($"SELECT {wildcard.ToSql()} FROM `book`", normalized.ToSql());
    }

    [Theory]
    [InlineData("GROUPS CURRENT ROW")]
    [InlineData("ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING")]
    public void WindowFrames_PreserveCurrentAndUnboundedBounds(string frame)
    {
        string sql = GetActualSelectText($"SELECT COUNT(*) OVER ({frame}) AS total", usePseudoTables: false);

        Assert.Contains($"OVER ({frame})", sql);
    }

    [Fact]
    public void CteNormalization_RejectsUnsupportedStatementBodies()
    {
        var parser = new TextParser(new GenericLexer(), new Parser());
        var statement = Assert.IsType<Select>(Assert.Single(parser.ParseText("WITH changed (id) AS (SELECT 1) SELECT 1 AS result")));
        var call = Assert.IsType<Call>(Assert.Single(parser.ParseText("CALL audit()")));
        CommonTableExpressionBody body = Assert.Single(statement.CommonTableExpression!.Tables);
        statement.CommonTableExpression.Tables[0] = body with { Query = call };

        Assert.Throws<NotSupportedException>(() => GetNormalizedSelect(statement, usePseudoTables: false));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void ExpressionWildcards_ReportOnlyCompleteSourceSpans(bool qualified, int missingPosition)
    {
        var parser = new TextParser(new GenericLexer(), new Parser());
        var statement = Assert.IsType<Select>(Assert.Single(parser.ParseText("SELECT * FROM book")));
        var query = Assert.IsType<SelectBody.SimpleSelectQuery>(statement.Body).Query;
        SimpleSelectItem original = Assert.Single(query.Selections);
        Expression wildcard = qualified
            ? new QualifiedWildcard(new ObjectName([new Identifier("book")]))
            : new Wildcard();
        var item = new SimpleSelectItem.UnnamedExpression(wildcard)
        {
            Meta = new MetaData
            {
                Start = missingPosition == 1 ? null : original.Meta.Start,
                End = missingPosition == 2 ? null : original.Meta.End
            }
        };
        query.Selections[0] = item;
        var source = new SourceRef(42, 0, 100);
        SourceRef? expected = missingPosition == 0
            ? new SourceRef(source.SourceId, original.Meta.Start!.Value, original.Meta.End!.Value)
            : null;

        var normalizationError = Assert.Throws<DefinitionException.ViewSelectWildcard>(() =>
            GetNormalizedSelect(statement, sourceRef: source));
        var inferenceError = Assert.Throws<DefinitionException.ViewSelectWildcard>(() =>
            query.ToPseudoTable("view", null, source, PseudoTableType.View));

        Assert.Equal(expected, normalizationError.ObjectSourceRef);
        Assert.Equal(expected, inferenceError.ObjectSourceRef);
    }

    [Theory]
    [InlineData(true, "`library_catalog`.`book`", "`b`.`full_title`")]
    [InlineData(false, "`book`", "`full_title`")]
    public void NormalizeStatement_StandaloneSimpleSelectUsesItsOwnSources(
        bool withLookup, string tableName, string columnName)
    {
        var select = Assert.IsType<Select>(ParseRoutineStatement("SELECT full_title, book_id FROM book AS b WHERE book_id > 0"));
        SimpleSelect query = Assert.IsType<SelectBody.SimpleSelectQuery>(select.Body).Query;
        var normalizer = CreateRoutineNormalizer(out SchemaIdentifier schema);

        var normalized = Assert.IsType<SimpleSelect>(normalizer.NormalizeStatement(query, schema,
            withLookup ? _selectableSources : null, routineParameters: [new Identifier("book_id")]));

        Assert.Equal($"SELECT {columnName} AS `full_title`, `book_id` AS `book_id` FROM {tableName} AS `b` WHERE `book_id` > 0",
            normalized.ToSql());
    }

    [Fact]
    public void NormalizeStatement_DistinguishesRoutineQualifiedParametersFromSourceColumns()
    {
        Statement statement = ParseRoutineStatement("""
            SELECT run.book_id, run.book_id AS input, b.book_id AS actual,
                library_catalog.book.full_title, run.full_name AS author
            FROM book
            JOIN book AS b ON b.book_id = run.book_id
            JOIN contributor AS run ON run.contributor_id = b.book_id
            """);
        var normalizer = CreateRoutineNormalizer(out SchemaIdentifier schema);

        var normalized = Assert.IsType<Select>(normalizer.NormalizeStatement(statement, schema, _selectableSources,
            name: new ObjectIdentifier("run", schema), routineParameters: [new Identifier("book_id")]));
        SimpleSelect query = Assert.IsType<SelectBody.SimpleSelectQuery>(normalized.Body).Query;

        Assert.Collection(query.Selections,
            item => Assert.Equal("`run`.`book_id` AS `book_id`", item.ToSql()),
            item => Assert.Equal("`run`.`book_id` AS `input`", item.ToSql()),
            item => Assert.Equal("`b`.`book_id` AS `actual`", item.ToSql()),
            item => Assert.Equal("`library_catalog`.`book`.`full_title` AS `full_title`", item.ToSql()),
            item => Assert.Equal("`run`.`full_name` AS `author`", item.ToSql()));
        Assert.Contains("ON `b`.`book_id` = `run`.`book_id`", query.ToSql());
    }

    [Fact]
    public void NormalizeStatement_RoutineParametersBindInsideCteAndDoNotLeakIntoNextStatement()
    {
        Statement statement = ParseRoutineStatement("""
            WITH input AS (SELECT read_book.book_id FROM book)
            SELECT input.book_id FROM input
            """);
        var normalizer = CreateRoutineNormalizer(out SchemaIdentifier schema);

        var normalized = Assert.IsType<Select>(normalizer.NormalizeStatement(statement, schema, _selectableSources,
            name: new ObjectIdentifier("read_book", schema), routineParameters: [new Identifier("book_id")]));

        var cte = Assert.Single(normalized.CommonTableExpression!.Tables);
        Assert.Equal("SELECT `read_book`.`book_id` AS `book_id` FROM `library_catalog`.`book`", cte.Query.ToSql());
        Assert.Contains("SELECT `input`.`book_id` AS `book_id` FROM `input`", normalized.ToSql());
        Assert.Equal("SELECT `library_catalog`.`book`.`book_id` AS `book_id` FROM `library_catalog`.`book`",
            normalizer.NormalizeStatement(ParseRoutineStatement("SELECT book_id FROM book"), schema, _selectableSources).ToSql());
    }

    [Fact]
    public void NormalizeStatement_NestedParameterProjectionHonorsFlatteningForSqlAndComparison()
    {
        Statement statement = ParseRoutineStatement("SELECT (book_id + 1) * 2 FROM book");
        var normalizer = CreateRoutineNormalizer(out SchemaIdentifier schema);
        Identifier[] parameters = [new Identifier("book_id")];

        var printable = Assert.IsType<Select>(normalizer.NormalizeStatement(statement, schema, _selectableSources,
            routineParameters: parameters, flatten: false));
        var comparable = Assert.IsType<Select>(normalizer.NormalizeStatement(statement, schema, _selectableSources,
            routineParameters: parameters));

        Assert.Equal("SELECT (`book_id` + 1) * 2 FROM `library_catalog`.`book`", printable.ToSql());
        SimpleSelect query = Assert.IsType<SelectBody.SimpleSelectQuery>(comparable.Body).Query;
        var selection = Assert.IsType<SimpleSelectItem.UnnamedExpression>(Assert.Single(query.Selections));
        var product = Assert.IsType<Expressions.BinaryOperator>(selection.Expression);
        Assert.IsType<Expressions.BinaryOperator>(product.Left);
    }

    private static Normalizer CreateRoutineNormalizer(out SchemaIdentifier schema)
    {
        var settings = new Core.Configuration.Parsing.NormalizationSettings
        {
            IdentifierQuotationHandling = IdentifierQuotationHandling.Always,
            CteDeclarationNameQuotationHandling = IdentifierQuotationHandling.Always,
        };
        var config = new GenericConfigLoader(new LoggerFactory().CreateLogger<GenericConfigLoader>()).LoadConfig("database",
            TestDataRawConfig.GetMyTestRawConfigLibrarySchemas(settings), []);
        schema = config.Schemas.Keys.Single(schema => schema.Name == "library_catalog");
        return new Normalizer(config, new ComponentNormalizer(config.QuoteStyle, new FunctionNameProvider()));
    }

    private static Statement ParseRoutineStatement(string sql)
    {
        var parser = new TextParser(new GenericLexer(), new Parser());
        return Assert.Single(parser.ParseText(sql));
    }
}
