using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.DefinitionMapping;
using TcfOss.DatabaseManager.Core.Extensions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgWholeDefinitionTests : PgDefinitionBuildingTestsBase
{
    private const string Script = """
        CREATE TYPE mood AS ENUM ('ok', 'bad');
        CREATE SEQUENCE counter OWNED BY items.ticket;
        CREATE TABLE items (
            id INT GENERATED ALWAYS AS IDENTITY (SEQUENCE NAME item_ids CACHE 4),
            code SERIAL,
            ticket INT DEFAULT nextval('counter'),
            m mood,
            label TEXT,
            CONSTRAINT items_pk PRIMARY KEY (id),
            CONSTRAINT items_label_key UNIQUE (label));
        CREATE UNIQUE INDEX items_code_idx ON items (code) WITH (fillfactor = 80);
        ALTER TABLE items ADD CONSTRAINT items_code_key UNIQUE USING INDEX items_code_idx DEFERRABLE;
        CREATE VIEW item_moods AS SELECT id, m FROM items;
        CREATE FUNCTION mood_count(target mood) RETURNS BIGINT
            BEGIN ATOMIC SELECT count(*) FROM item_moods WHERE m = target; END;
        CREATE FUNCTION label_of(item_id items.id%TYPE) RETURNS TEXT LANGUAGE plpgsql AS 'structured';
        CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'structured';
        CREATE TRIGGER items_audit BEFORE UPDATE ON items FOR EACH ROW EXECUTE FUNCTION audit_fn();
        CREATE PROCEDURE reset_counter() LANGUAGE plpgsql AS $$BEGIN PERFORM setval('counter', 1); END$$
        """;

    private const string LabelOfBody = """
        DECLARE found items.label%TYPE; item items%ROWTYPE;
        BEGIN
            SELECT * INTO item FROM items WHERE id = item_id;
            SELECT item.label INTO found;
            RETURN found;
        END
        """;

    private const string AuditBody = "BEGIN IF TG_OP = 'UPDATE' THEN RETURN NEW; END IF; RETURN OLD; END";

    [Fact]
    public void WholeDefinition_IsIndependentOfDeclarationOrder()
    {
        List<Statement> statements = ParseScript(Script, LabelOfBody, AuditBody);

        PgDefinition forward = BuildEachStatement(statements);
        PgDefinition reversed = BuildEachStatement([.. Enumerable.Reverse(statements)]);

        AssertEquivalent(forward, reversed);
        Assert.Equal(DescribeDependencies(forward), DescribeDependencies(reversed));
    }

    [Fact]
    public void WholeDefinition_ClassifiesDependenciesAcrossDeclarationsAndBodies()
    {
        PgDefinition definition = BuildEachStatement(ParseScript(Script, LabelOfBody, AuditBody));

        Dictionary<string, (string Dependencies, bool Unanalyzed)> graph = DescribeDependencies(definition);

        Assert.Equal(("Sequence counter Hard; Type mood Hard", false), graph["items"]);
        Assert.Equal(("Table items Hard", false), graph["counter"]);
        Assert.Equal(("Table items Hard", false), graph["item_moods"]);
        Assert.Equal(("Type mood Hard; View item_moods Hard", false), graph["mood_count"]);
        // %TYPE in the signature resolves to INT at construction; the body binds at execution.
        Assert.Equal(("Table items Soft", false), graph["label_of"]);
        Assert.Equal(("", false), graph["audit_fn"]);
        Assert.Equal(("", true), graph["reset_counter"]);
    }

    [Fact]
    public void WholeDefinition_BackingObjectMetadataSurvivesReconstruction()
    {
        PgDefinition definition = BuildEachStatement(ParseScript(Script, LabelOfBody, AuditBody));
        PgTable items = Assert.Single(definition.Tables.Values);
        PgSequence counter = Assert.Single(definition.Sequences.Values);

        PgBackingSequence identitySequence = Assert.IsType<PgIdentity>(items.Columns[0].Identity).BackingSequence;
        Assert.Equal("item_ids", identitySequence.Name?.Name);
        Assert.Equal(4, identitySequence.Options?.Cache);
        var serialDefault = Assert.IsType<ColumnOption.ColumnDefault.PgSequenceDefault>(items.Columns[1].Default);
        Assert.Null(serialDefault.BackingSequence.Name);
        Assert.Equal(counter.Name, items.Columns[2].DefaultSequence);
        Assert.Equal(items.Columns[2].Name, counter.OwnedBy);
        Assert.Equal("items_pk", items.PrimaryKey?.Name?.Name);
        Assert.Null(items.PrimaryKey?.BackingIndex.Name);
        PgTableConstraint.Unique adopted = Assert.Single(items.UniqueConstraints.Values, unique => unique.BackingIndex.Name != null);
        Assert.Equal("items_code_key", adopted.Name.Name);
        Assert.True(adopted.BackingIndex.AdoptionHasExplicitConstraintName);
        Assert.True(adopted.Options.Deferrable);
        Assert.Null(adopted.BackingIndex.FillFactor);
        Assert.Equal(80u, items.Indexes[adopted.Name].Definition.FillFactor);

        List<Statement> emitted = EmitDefinition(definition);
        int createIndex = emitted.FindIndex(statement => statement is CreateIndex);
        int adoption = emitted.FindIndex(statement => statement is AlterTable);
        Assert.InRange(createIndex, 0, adoption - 1);
        Assert.Contains("ADD CONSTRAINT \"items_code_key\" UNIQUE USING INDEX \"items_code_key\" DEFERRABLE", emitted[adoption].ToSql());
        AssertEquivalent(definition, BuildEachStatement(ReparseEmitted(emitted)));
    }

    [Fact]
    public void RoutineEmission_QuotesStructuredProceduralBodiesAsSqlLiterals()
    {
        Statement functionBody = Assert.IsType<BeginEnd>(ParseStatement(
            "BEGIN RAISE NOTICE 'function body $$ and $body1$'; RETURN 1; END"));
        Statement procedureBody = Assert.IsType<LabeledStatement.Pg>(ParseStatement("""
            <<outer_block>>
            BEGIN
                -- Retain this comment when formatting.
                RAISE NOTICE 'procedure body';
            END outer_block
            """));
        var functionStatement = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION f() RETURNS INT LANGUAGE plpgsql AS 'placeholder'")) with
        {
            Body = functionBody
        };
        var procedureStatement = Assert.IsType<CreateProcedure>(ParseStatement(
            "CREATE PROCEDURE p() LANGUAGE plpgsql AS 'placeholder'")) with
        {
            Body = procedureBody
        };
        PgDefinition definition = BuildEachStatement([functionStatement, procedureStatement]);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);
        PgStoredProcedure procedure = Assert.Single(definition.Procedures.Values);

        CreateFunction emittedFunction = function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        CreateProcedure emittedProcedure = procedure.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());

        Assert.True(emittedFunction.UseAsBeforeBody);
        Assert.True(emittedProcedure.UseAsBeforeBody);
        Assert.Equal(function.Body, emittedFunction.Body);
        Assert.Equal(procedure.Body, emittedProcedure.Body);
        AssertEmittedBodyParses(emittedFunction.ToSql(), functionBody);
        AssertEmittedBodyParses(emittedProcedure.ToSql(), procedureBody);
        AssertEmittedBodyParses(Format(emittedFunction), functionBody);
        string formattedProcedure = Format(emittedProcedure);
        AssertEmittedBodyParses(formattedProcedure, procedureBody);
        Assert.Contains("-- Retain this comment when formatting.", formattedProcedure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WholeDefinition_OmittedAttributesMatchExplicitTargetDefaults(bool useTargetDefaults)
    {
        PgConfig config = PgTestConfig.GetTestConfig();
        if (useTargetDefaults)
        {
            config = config with
            {
                AttributeDefaults = config.AttributeDefaults with
                {
                    FunctionSecurityContext = SecurityContext.Definer,
                    PgFunctionVolatility = PgRoutineVolatility.Immutable,
                    PgFunctionStrict = true,
                    GeneratedColumnMode = GenerationMode.Stored,
                    IndexMethod = BuiltInIndexMethod.Hash
                }
            };
        }
        const string template = """
            CREATE TABLE items (x INT, y INT GENERATED ALWAYS AS (x + 1) {0});
            CREATE INDEX ix ON items {1} (x);
            CREATE FUNCTION f(p INT) RETURNS INT LANGUAGE sql {2} RETURN p + 1
            """;
        string omitted = string.Format(template, "", "", "");
        string explicitTarget = string.Format(template, "STORED", "USING hash",
            "IMMUTABLE STRICT SECURITY DEFINER");

        PgDefinition first = BuildEachStatement(ParseStatements(omitted), config);
        PgDefinition second = BuildEachStatement(ParseStatements(explicitTarget), config);

        Assert.Equal(useTargetDefaults, first.Tables.Equals(second.Tables));
        Assert.Equal(useTargetDefaults, first.Functions.Equals(second.Functions));
    }

    [Theory]
    [InlineData( // Structured SQL: qualification and redundant parentheses normalize.
        "BEGIN ATOMIC SELECT count(*) FROM item_moods WHERE m = target; END",
        "BEGIN ATOMIC SELECT count(*) FROM public.item_moods WHERE item_moods.m = (target); END",
        true)]
    [InlineData( // Structured SQL: a changed predicate is significant.
        "BEGIN ATOMIC SELECT count(*) FROM item_moods WHERE m = target; END",
        "BEGIN ATOMIC SELECT count(*) FROM item_moods WHERE m <> target; END",
        false)]
    [InlineData( // Quoted SQL: compared as supplied, so even whitespace is significant.
        "LANGUAGE sql AS $$SELECT count(*) FROM item_moods WHERE m = target$$",
        "LANGUAGE sql AS $$SELECT count(*)  FROM item_moods WHERE m = target$$",
        false)]
    [InlineData(
        "LANGUAGE sql AS $$SELECT count(*) FROM item_moods WHERE m = target$$",
        "LANGUAGE sql AS $$SELECT count(*) FROM item_moods WHERE m = target$$",
        true)]
    public void WholeDefinition_RoutineBodiesUseTheirComparisonPaths(string firstBody, string secondBody, bool equivalent)
    {
        string script = Script.Replace(
            "BEGIN ATOMIC SELECT count(*) FROM item_moods WHERE m = target; END", "{0}", StringComparison.Ordinal);
        PgDefinition first = BuildEachStatement(ParseScript(script.Replace("{0}", firstBody), LabelOfBody, AuditBody));
        PgDefinition second = BuildEachStatement(ParseScript(script.Replace("{0}", secondBody), LabelOfBody, AuditBody));

        Assert.Equal(equivalent, first.Functions.Equals(second.Functions));
        AssertEquivalent(first, second, includeFunctions: false);
    }

    [Theory]
    [InlineData( // Formatting and keyword case are not part of a structured AST.
        "DECLARE found items.label%TYPE; item items%ROWTYPE; BEGIN SELECT * INTO item FROM items WHERE id = item_id; SELECT item.label INTO found; RETURN found; END",
        true)]
    [InlineData(
        "declare found items.label%type; item items%rowtype; begin select * into item from items where id = item_id; select item.label into found; return found; end",
        true)]
    [InlineData(
        "DECLARE found items.label%TYPE; item items%ROWTYPE; BEGIN SELECT * INTO item FROM items WHERE id = item_id; RETURN item.label; END",
        false)]
    public void WholeDefinition_StructuredProceduralBodiesCompareByAst(string body, bool equivalent)
    {
        PgDefinition first = BuildEachStatement(ParseScript(Script, LabelOfBody, AuditBody));
        PgDefinition second = BuildEachStatement(ParseScript(Script, body, AuditBody));

        Assert.Equal(equivalent, first.Functions.Equals(second.Functions));
        AssertEquivalent(first, second, includeFunctions: false);
    }

    [Fact]
    public void WholeDefinition_DeclarationSpellingsNormalizeOutsideBodies()
    {
        string respelled = Script
            .Replace("CREATE TABLE items (", "CREATE TABLE public.\"items\" (", StringComparison.Ordinal)
            .Replace("SELECT id, m FROM items;", "SELECT items.id, items.m FROM public.items;", StringComparison.Ordinal)
            .Replace("ON items FOR EACH ROW", "ON public.items FOR EACH ROW", StringComparison.Ordinal);
        Assert.NotEqual(Script, respelled);

        PgDefinition first = BuildEachStatement(ParseScript(Script, LabelOfBody, AuditBody));
        PgDefinition second = BuildEachStatement(ParseScript(respelled, LabelOfBody, AuditBody));

        AssertEquivalent(first, second);
    }

    private static List<Statement> ParseScript(string sql, string labelOfBody, string auditBody)
    {
        Dictionary<string, string> bodies = new() { ["label_of"] = labelOfBody, ["audit_fn"] = auditBody };
        return
        [
            .. ParseStatements(sql).Select(statement => statement is CreateFunction function
                && bodies.TryGetValue(function.Name.Values[^1].Name, out string? body)
                    ? function with { Body = Assert.IsType<Statement>(ParseStatement(body), exactMatch: false) }
                    : statement)
        ];
    }

    private static PgDefinition BuildEachStatement(IReadOnlyList<Statement> statements, PgConfig? config = null)
    {
        var builder = config == null
            ? CreateBuilder()
            : new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        for (int index = 0; index < statements.Count; index++)
        {
            builder.ProcessStatements([statements[index]], GetSchema(), index);
        }
        return builder.ToDefinition();
    }

    private static List<Statement> EmitDefinition(PgDefinition definition)
    {
        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager();
        return
        [
            .. definition.CustomTypes.Values.Select(type => type.ToCreateStatement(true, manager)),
            .. definition.Sequences.Values.Select(sequence => sequence.ToCreateStatement(true, manager)),
            .. definition.Tables.Values.SelectMany<PgTable, Statement>(table =>
                [
                    table.ToCreateStatement(true, manager),
                    .. table.ToCreateIndexStatements(true, manager),
                    .. table.ToAddIndexConstraintStatements(true),
                    .. table.ToAttachIndexStatements(true)
                ]),
            .. definition.Views.Values.Select(view => view.ToCreateStatement(true, manager)),
            .. definition.Functions.Values.Select(function => function.ToCreateStatement(true, manager)),
            .. definition.Procedures.Values.Select(procedure => procedure.ToCreateStatement(true, manager)),
            .. definition.Triggers.Values.SelectMany(triggers => triggers.Values)
                .Select(trigger => trigger.ToCreateStatement(true, manager))
        ];
    }

    private static List<Statement> ReparseEmitted(List<Statement> emitted)
    {
        return
        [
            .. emitted.Select(statement =>
            {
                if (statement is CreateFunction function)
                {
                    CreateFunction parsed = Assert.IsType<CreateFunction>(ParseStatement(function.ToSql()));
                    if (function.PgQuoteBody == true)
                    {
                        return parsed with { Body = ParseRoutineLiteral(parsed.Body) };
                    }
                    return parsed;
                }
                if (statement is CreateProcedure procedure)
                {
                    CreateProcedure parsed = Assert.IsType<CreateProcedure>(ParseStatement(procedure.ToSql()));
                    if (procedure.PgQuoteBody == true)
                    {
                        return parsed with { Body = ParseRoutineLiteral(parsed.Body) };
                    }
                    return parsed;
                }
                return Assert.IsType<Statement>(ParseStatement(statement.ToSql()), exactMatch: false);
            })
        ];
    }

    private static void AssertEmittedBodyParses(string sql, Statement expectedBody)
    {
        Statement parsed = Assert.IsType<Statement>(ParseStatement(sql), exactMatch: false);
        Statement body = parsed switch
        {
            CreateFunction function => function.Body,
            CreateProcedure procedure => procedure.Body,
            _ => throw new InvalidOperationException("Expected a routine declaration.")
        };
        Assert.Equal(expectedBody, ParseRoutineLiteral(body));
    }

    private static Statement ParseRoutineLiteral(Statement body)
    {
        string sql = Assert.IsType<RoutineBodyLiteral>(body).Value;
        return Assert.Single(ParseStatements(sql).NonInert());
    }

    private static void AssertEquivalent(PgDefinition expected, PgDefinition actual, bool includeFunctions = true)
    {
        Assert.Equal(expected.CustomTypes, actual.CustomTypes);
        Assert.Equal(expected.TypeIdentities, actual.TypeIdentities);
        Assert.Equal(expected.Sequences, actual.Sequences);
        Assert.Equal(expected.Tables, actual.Tables);
        Assert.Equal(expected.Views, actual.Views);
        Assert.Equal(expected.MaterializedViews, actual.MaterializedViews);
        if (includeFunctions)
        {
            Assert.Equal(expected.Functions, actual.Functions);
        }
        Assert.Equal(expected.Procedures, actual.Procedures);
        Assert.Equal(expected.Triggers, actual.Triggers);
        Assert.Equal(expected.Comments, actual.Comments);
    }

    private static Dictionary<string, (string Dependencies, bool Unanalyzed)> DescribeDependencies(PgDefinition definition)
    {
        List<IDatabaseObject<Statement>> objects =
        [
            .. definition.CustomTypes.Values,
            .. definition.Sequences.Values,
            .. definition.Tables.Values,
            .. definition.Views.Values,
            .. definition.Functions.Values,
            .. definition.Procedures.Values
        ];
        var manager = new DifferFormatManager
        {
            QuoteStyle = QuoteStyle.Ansi,
            Formatting = new DifferFormattingSettings(),
            AttributeDefaults = new PgAttributeDefaults(),
        };
        Dictionary<ObjectHandle, DbObjectNode> nodeMap = new DependencyResolver(NullLogger.Instance).ConstructNodeMap(
            objects, definition, new PseudoTableSet(GetSchema(), []), new PgFunctionNameProvider(), manager,
            NameHandling.Postgres);
        return nodeMap.Values.ToDictionary(
            node => node.Name.Name,
            node => (string.Join("; ", node.Dependencies
                    .Select(dependency => $"{dependency.ItemType} {dependency.Handle.Name} {dependency.DependencyType}")
                    .Order(StringComparer.Ordinal)),
                node.HasUnanalyzedContent));
    }
}
