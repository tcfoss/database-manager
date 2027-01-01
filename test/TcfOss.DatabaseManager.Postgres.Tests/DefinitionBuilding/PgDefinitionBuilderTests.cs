using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Core.Extensions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Core.Statements.PgDeclarations;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.Configuration.Attributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgDefinitionBuilderTests : PgDefinitionBuildingTestsBase
{
    [Fact]
    public void ProcessStatements_CollectsForwardReferencesWithoutResolvingThem()
    {
        var sourceManager = new SourceManager();
        var builder = CreateBuilder(sourceManager);
        SchemaIdentifier schema = GetSchema();
        var statements = ParseStatements("CREATE TABLE items (mood app.mood); CREATE DOMAIN app.label AS app.mood; CREATE TYPE app.mood AS ENUM ('happy'); CREATE TYPE app.details AS (label app.label)");

        builder.ProcessStatements(statements, schema, 7);

        foreach (Statement statement in statements)
        {
            var createStatement = Assert.IsType<ICreateStatement>(statement, exactMatch: false);
            ObjectHandle handle = ObjectHandle.Create(createStatement.Name, schema, NameHandling.LowercaseUnlessQuoted,
                statement is CreateTable ? null : PgNameScopes.Type);
            Assert.Equal(new SourceRef(7, statement.Meta.Start!.Value, statement.Meta.End!.Value), sourceManager.GetSourceRef(handle));
        }
        PgDefinition definition = builder.ToDefinition();
        Assert.Single(definition.Tables);
        Assert.Equal(3, definition.CustomTypes.Count);
        var table = Assert.Single(definition.Tables).Value;
        Assert.Equal("mood", Assert.Single(table.Columns).Name.Name);
        Assert.Equal("mood", Assert.IsType<PgDataType.Custom>(Assert.Single(table.Columns).DataType).Name.Name);
    }

    [Theory]
    [InlineData("CREATE TYPE Mood AS ENUM (); CREATE DOMAIN mood AS TEXT")]
    [InlineData("CREATE TABLE mood (value TEXT); CREATE TYPE mood AS ENUM ()")]
    public void ProcessStatements_RejectsConflictingDeclarationNames(string sql)
    {
        var builder = CreateBuilder();

        Assert.Throws<SqlSyntaxException.DuplicateObject>(() => builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0));
    }

    [Fact]
    public void ProcessStatements_PreservesQuotedCaseAndSchemaQualification()
    {
        var sourceManager = new SourceManager();
        var builder = CreateBuilder(sourceManager);

        builder.ProcessStatements(ParseStatements("CREATE TYPE Mood AS ENUM (); CREATE TYPE \"Mood\" AS ENUM (); CREATE TYPE other.mood AS ENUM ()"), GetSchema(), 0);

        Assert.NotNull(sourceManager.GetSourceRef(new ObjectHandle("catalog", "public", "mood", PgNameScopes.Type)));
        Assert.NotNull(sourceManager.GetSourceRef(new ObjectHandle("catalog", "public", "Mood", PgNameScopes.Type)));
        Assert.NotNull(sourceManager.GetSourceRef(new ObjectHandle("catalog", "other", "mood", PgNameScopes.Type)));
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT UNIQUE WITH (custom_parameter = 1))")]
    [InlineData("CREATE TABLE items (id INT PRIMARY KEY WITH (custom_parameter = 1))")]
    [InlineData("CREATE TABLE items (id INT, PRIMARY KEY (id) WITH (custom_parameter = 1))")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT uq UNIQUE (id) WITH (custom_parameter = 1))")]
    [InlineData("CREATE TABLE items (id INT REFERENCES app.parents (id))")]
    [InlineData("ALTER TABLE items ADD CONSTRAINT fk FOREIGN KEY (id) REFERENCES app.parents (id) NOT VALID")]
    [InlineData("ALTER TABLE items ADD UNIQUE USING INDEX items_idx, ADD COLUMN label TEXT")]
    [InlineData("ALTER TABLE IF EXISTS items ADD UNIQUE USING INDEX items_idx")]
    [InlineData("ALTER TABLE ONLY items OWNER TO writer")]
    [InlineData("ALTER VIEW IF EXISTS items OWNER TO writer")]
    [InlineData("ALTER SEQUENCE IF EXISTS ids OWNER TO writer")]
    [InlineData("ALTER MATERIALIZED VIEW IF EXISTS summary OWNER TO writer")]
    [InlineData("ALTER TABLE items ALTER CONSTRAINT fk DEFERRABLE")]
    [InlineData("ALTER TABLE items VALIDATE CONSTRAINT fk")]
    [InlineData("SELECT 1")]
    [InlineData("ALTER SEQUENCE app.ids RESTART WITH 10")]
    [InlineData("DROP SEQUENCE IF EXISTS ids CASCADE")]
    [InlineData("DROP TYPE IF EXISTS app.mood, app.address CASCADE")]
    [InlineData("DROP DOMAIN app.label RESTRICT")]
    [InlineData("DROP TABLE items CASCADE")]
    [InlineData("DROP VIEW visible RESTRICT")]
    [InlineData("DROP INDEX items_idx CASCADE")]
    [InlineData("DROP SCHEMA app, archive CASCADE")]
    [InlineData("DROP TRIGGER IF EXISTS audit ON app.items CASCADE")]
    [InlineData("ALTER TABLE items ALTER id ADD GENERATED ALWAYS AS IDENTITY")]
    [InlineData("CREATE INDEX CONCURRENTLY ON ONLY items (id)")]
    [InlineData("ALTER TABLE parent ATTACH PARTITION child DEFAULT")]
    [InlineData("ALTER TABLE parent ATTACH PARTITION child FOR VALUES IN (1)")]
    [InlineData("ALTER TABLE parent ATTACH PARTITION child FOR VALUES FROM (1) TO (2)")]
    [InlineData("ALTER TABLE parent ATTACH PARTITION child FOR VALUES WITH (MODULUS 4, REMAINDER 1)")]
    [InlineData("ALTER TABLE parent DETACH PARTITION child")]
    [InlineData("ALTER TABLE parent DETACH PARTITION child CONCURRENTLY")]
    [InlineData("ALTER TABLE parent DETACH PARTITION child FINALIZE")]
    [InlineData("ALTER TABLE items ALTER id SET GENERATED ALWAYS RESTART 10")]
    [InlineData("ALTER TABLE items ADD COLUMN IF NOT EXISTS label app.label[]")]
    [InlineData("ALTER TABLE items DROP COLUMN IF EXISTS label CASCADE")]
    [InlineData("ALTER TABLE items RENAME label TO new_label")]
    [InlineData("ALTER TABLE items ALTER label SET DATA TYPE TEXT USING label")]
    [InlineData("ALTER TABLE items ALTER label SET DEFAULT 1 + 2")]
    [InlineData("ALTER TABLE items ALTER label SET NOT NULL")]
    [InlineData("ALTER TABLE items ALTER label SET EXPRESSION AS (other_label)")]
    [InlineData("ALTER TABLE items ALTER label DROP EXPRESSION IF EXISTS")]
    [InlineData("ALTER TABLE items ALTER label SET STATISTICS DEFAULT")]
    [InlineData("ALTER TABLE items ALTER label SET (n_distinct = 5)")]
    [InlineData("ALTER TABLE items ALTER label RESET (n_distinct)")]
    [InlineData("ALTER TABLE items ALTER label SET STORAGE EXTENDED")]
    [InlineData("ALTER TABLE items ALTER label SET COMPRESSION lz4")]
    [InlineData("ALTER TABLE items SET SCHEMA archive")]
    [InlineData("ALTER TABLE items SET TABLESPACE fast")]
    [InlineData("ALTER TABLE items SET ACCESS METHOD heap")]
    [InlineData("ALTER TABLE items CLUSTER ON items_idx")]
    [InlineData("ALTER TABLE items SET WITHOUT CLUSTER")]
    [InlineData("ALTER TABLE items SET (fillfactor = 70)")]
    [InlineData("ALTER TABLE items RESET (fillfactor)")]
    [InlineData("ALTER TABLE items SET LOGGED")]
    [InlineData("ALTER TABLE items INHERIT app.parent")]
    [InlineData("ALTER TABLE items NO INHERIT app.parent")]
    [InlineData("ALTER TABLE items OF app.row_type")]
    [InlineData("ALTER TABLE items NOT OF")]
    [InlineData("ALTER TABLE items ENABLE TRIGGER audit")]
    [InlineData("ALTER TABLE items DISABLE TRIGGER ALL")]
    [InlineData("ALTER TABLE items ENABLE TRIGGER USER")]
    [InlineData("ALTER TABLE items ENABLE ALWAYS TRIGGER audit")]
    [InlineData("ALTER TABLE items ENABLE REPLICA TRIGGER audit")]
    [InlineData("REFRESH MATERIALIZED VIEW summary WITH NO DATA")]
    [InlineData("DROP MATERIALIZED VIEW IF EXISTS app.summary, app.other CASCADE")]
    [InlineData("ALTER MATERIALIZED VIEW summary RENAME TO summary_next")]
    [InlineData("ALTER MATERIALIZED VIEW summary RENAME COLUMN id TO item_id")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET SCHEMA archive")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET TABLESPACE fast")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET (fillfactor = 70)")]
    [InlineData("ALTER MATERIALIZED VIEW summary RESET (fillfactor)")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET ACCESS METHOD heap")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET ACCESS METHOD DEFAULT")]
    [InlineData("ALTER MATERIALIZED VIEW summary CLUSTER ON summary_idx")]
    [InlineData("ALTER MATERIALIZED VIEW summary SET WITHOUT CLUSTER")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER id SET STATISTICS 100, SET (fillfactor = 70)")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER id RESET (n_distinct)")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER id SET STORAGE EXTENDED")]
    [InlineData("ALTER MATERIALIZED VIEW summary ALTER id SET COMPRESSION lz4")]
    [InlineData("ALTER MATERIALIZED VIEW summary NO DEPENDS ON EXTENSION ext")]
    [InlineData("ALTER MATERIALIZED VIEW ALL IN TABLESPACE fast OWNED BY CURRENT_USER SET TABLESPACE slow NOWAIT")]
    [InlineData("DROP FUNCTION f(INT)")]
    [InlineData("DROP PROCEDURE IF EXISTS p(INT, TEXT)")]
    [InlineData("DROP ROUTINE f(), p(IN INTEGER, OUT TEXT)")]
    public void ProcessStatements_RejectsUnsupportedStatements(string sql)
    {
        var builder = CreateBuilder();
        var statements = ParseStatements(sql);

        var exception = Assert.Throws<DefinitionException>(() => builder.ProcessStatements(statements, GetSchema(), 17));

        Assert.Contains(statements[0].GetType().Name, exception.Message);
        Assert.Equal(new SourceRef(17, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeclarativeAlters_ResolveFinalIndexAndRoundTripPoliciesAndIndependentFlags(bool reversed)
    {
        Statement[] statements = [.. ParseStatements("""
            ALTER TABLE items ENABLE ROW LEVEL SECURITY, FORCE ROW LEVEL SECURITY,
                OWNER TO Writer, REPLICA IDENTITY USING INDEX identity_key;
            CREATE POLICY visible ON items AS RESTRICTIVE FOR UPDATE TO Writer, reader
                USING (tenant > 0) WITH CHECK (tenant > 1);
            CREATE TABLE items (id INT NOT NULL, tenant INT);
            CREATE UNIQUE INDEX identity_key ON items (id) INCLUDE (tenant)
            """)];
        var builder = CreateBuilder();
        builder.ProcessStatements(reversed ? statements.Reverse() : statements, GetSchema(), 30);
        PgTable table = builder.ToDefinition().Tables.GetEntry("items");

        Assert.Equal("identity_key", Assert.IsType<PgReplicaIdentity.UsingIndex>(table.ReplicaIdentity).Index.Name);
        Assert.True(table.RowSecurityEnabled);
        Assert.True(table.RowSecurityForced);
        Assert.Equal("writer", table.Owner!.Name);
        PgPolicy policy = Assert.Single(table.Policies.Values);
        Assert.True(policy.Restrictive);
        Assert.Equal("visible", policy.Name.Name);

        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager();
        Statement[] emitted =
        [
            table.ToCreateStatement(true, manager),
            .. table.ToCreateIndexStatements(true, manager),
            .. table.ToCreatePolicyStatements(true),
            Assert.IsType<AlterTable>(table.ToAlterStateStatement(true))
        ];
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", emitted.Select(statement => statement.ToSql()))), GetSchema(), 31);
        Assert.Equal(table, rebuilt.ToDefinition().Tables.GetEntry("items"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeclarativeAlters_RoundTripOwnersOfViewsSequencesAndTypes(bool includeSchema)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            ALTER VIEW v OWNER TO Writer;
            ALTER MATERIALIZED VIEW mv OWNER TO Writer;
            ALTER SEQUENCE seq OWNER TO Writer;
            ALTER TYPE mood OWNER TO Writer;
            ALTER DOMAIN amount OWNER TO Writer;
            CREATE VIEW v AS SELECT 1 AS id;
            CREATE MATERIALIZED VIEW mv AS SELECT 1 AS id;
            CREATE SEQUENCE seq;
            CREATE TYPE mood AS ENUM ('ok');
            CREATE DOMAIN amount AS INT
            """), GetSchema(), 32);
        PgDefinition definition = builder.ToDefinition();
        PgView view = definition.Views.GetEntry("v");
        PgMaterializedView mv = definition.MaterializedViews.GetEntry("mv");
        PgSequence sequence = definition.Sequences.GetEntry("seq");
        PgCustomType[] types = [.. definition.CustomTypes.Values];

        Assert.Equal("writer", view.Owner!.Name);
        Assert.Equal("writer", mv.Owner!.Name);
        Assert.Equal("writer", sequence.Owner!.Name);
        Assert.All(types, type => Assert.Equal("writer", type.Owner!.Name));
        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager();
        Statement[] emitted =
        [
            view.ToCreateStatement(includeSchema, manager), view.ToAlterOwnerStatement(includeSchema)!,
            mv.ToCreateStatement(includeSchema, manager), mv.ToAlterOwnerStatement(includeSchema)!,
            sequence.ToCreateStatement(includeSchema, manager), sequence.ToAlterOwnerStatement(includeSchema)!,
            .. types.SelectMany<PgCustomType, Statement>(type => [type.ToCreateStatement(includeSchema, manager), type.ToAlterOwnerStatement(includeSchema)!])
        ];
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", emitted.Select(statement => statement.ToSql()))), GetSchema(), 33);
        PgDefinition roundTripped = rebuilt.ToDefinition();
        Assert.Equal(definition.Views, roundTripped.Views);
        Assert.Equal(definition.MaterializedViews, roundTripped.MaterializedViews);
        Assert.Equal(definition.Sequences, roundTripped.Sequences);
        Assert.Equal(definition.CustomTypes, roundTripped.CustomTypes);
    }

    [Fact]
    public void DeclarativeAlters_ObjectsWithoutOwnersEmitNoOwnerStatements()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(OwnerPolicyObjects), GetSchema(), 34);
        PgDefinition definition = builder.ToDefinition();

        Assert.Null((definition.Tables.GetEntry("items") with { Owner = null }).ToAlterStateStatement(false));
        Assert.Null((definition.Views.GetEntry("v") with { Owner = null }).ToAlterOwnerStatement(false));
        PgMaterializedView mv = definition.MaterializedViews.GetEntry("mv");
        Assert.False(mv.Equals(null));
        Assert.Null((mv with { Owner = null }).ToAlterOwnerStatement(false));
        Assert.Null((definition.Sequences.GetEntry("seq") with { Owner = null }).ToAlterOwnerStatement(false));
        Assert.Null((Assert.Single(definition.Collations.Values) with { Owner = null }).ToAlterOwnerStatement(false));
        Assert.All(definition.CustomTypes.Values, type => Assert.Null((type with { Owner = null }).ToAlterOwnerStatement(false)));
    }

    [Fact]
    public void DeclarativeAlters_RoundTripUnqualifiedCollationOwnersAndEmitShellTypes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE COLLATION german (LOCALE = 'de_DE');
            ALTER COLLATION german OWNER TO writer;
            """), GetSchema(), 35);
        PgDefinition definition = builder.ToDefinition();
        PgCollation collation = Assert.Single(definition.Collations.Values);
        var shell = new PgCustomType.Shell(new ObjectIdentifier("placeholder", collation.Name.Schema));
        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager();
        Statement[] emitted =
        [
            collation.ToCreateStatement(false, manager), collation.ToAlterOwnerStatement(false)!
        ];

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", emitted.Select(statement => statement.ToSql()))), GetSchema(), 36);
        Assert.Equal(definition.Collations, rebuilt.ToDefinition().Collations);
        Assert.Equal("CREATE TYPE placeholder", shell.ToCreateStatement(false, manager).ToSql());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeclarativeAlters_RoundTripOwnersOfOverloadedRoutines(bool includeSchema)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION f(a INT, OUT b INT) LANGUAGE sql AS $$ SELECT a $$;
            CREATE FUNCTION f(a TEXT) RETURNS TEXT LANGUAGE sql AS $$ SELECT a $$;
            CREATE PROCEDURE p(a INT) LANGUAGE sql AS $$ SELECT a $$;
            ALTER FUNCTION f(INT) OWNER TO writer;
            ALTER FUNCTION f(TEXT) OWNER TO reader;
            ALTER PROCEDURE p(INT) OWNER TO writer
            """), GetSchema(), 37);
        PgDefinition definition = builder.ToDefinition();
        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager();
        Statement[] emitted =
        [
            .. definition.Functions.Values.SelectMany<PgStoredFunction, Statement>(function =>
                [function.ToCreateStatement(includeSchema, manager), function.ToAlterOwnerStatement(includeSchema)!]),
            .. definition.Procedures.Values.SelectMany<PgStoredProcedure, Statement>(procedure =>
                [procedure.ToCreateStatement(includeSchema, manager), procedure.ToAlterOwnerStatement(includeSchema)!])
        ];

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", emitted.Select(statement => statement.ToSql()))), GetSchema(), 38);
        PgDefinition roundTripped = rebuilt.ToDefinition();
        Assert.Equal(["reader", "writer"], definition.Functions.Values.Select(function => function.Owner!.Name).Order());
        Assert.Equal(definition.Functions, roundTripped.Functions);
        Assert.Equal(definition.Procedures, roundTripped.Procedures);
        Assert.Null((Assert.Single(definition.Procedures.Values) with { Owner = null }).ToAlterOwnerStatement(false));
    }

    [Fact]
    public void OwnerPolicy_AppliesTheDefaultOwnerToObjectsWithoutDeclaredOwners()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(OwnerPolicyObjects + "; ALTER VIEW v OWNER TO writer"), GetSchema(), 33);
        PgDefinition definition = builder.ToDefinition();

        Identifier defaultOwner = PgTestConfig.DefaultOwner;
        Assert.Equal(defaultOwner, definition.Tables.GetEntry("items").Owner);
        Assert.Equal(new Identifier("writer"), definition.Views.GetEntry("v").Owner);
        Assert.Equal(defaultOwner, definition.MaterializedViews.GetEntry("mv").Owner);
        Assert.Equal(defaultOwner, definition.Sequences.GetEntry("seq").Owner);
        Assert.Equal(defaultOwner, Assert.Single(definition.Collations.Values).Owner);
        Assert.All(definition.CustomTypes.Values, type => Assert.Equal(defaultOwner, type.Owner));
        Assert.Equal(defaultOwner, Assert.Single(definition.Functions.Values).Owner);
        Assert.Equal(defaultOwner, Assert.Single(definition.Procedures.Values).Owner);
        Assert.Equal("ALTER TABLE \"public\".\"items\" OWNER TO postgres",
            definition.Tables.GetEntry("items").ToAlterStateStatement(true)?.ToSql());
    }

    [Fact]
    public void OwnerPolicy_ReportsEveryObjectWithoutAnOwnerWhenNoDefaultIsConfigured()
    {
        var builder = CreateBuilder(config: PgTestConfig.GetTestConfig() with { DefaultOwner = null });
        builder.ProcessStatements(ParseStatements(OwnerPolicyObjects + """
            ;
            CREATE TABLE owned (id INT);
            CREATE SEQUENCE owned_ids OWNED BY owned.id;
            ALTER TABLE owned OWNER TO writer
            """), GetSchema(), 33);

        var errors = Assert.Throws<ValidationExceptionSet>(builder.ToDefinition);

        Assert.Equal(9, errors.Exceptions.Count);
        Assert.All(errors.Exceptions, error =>
        {
            Assert.IsType<DefinitionException.MissingOwner>(error);
            Assert.Equal(33, error.ObjectSourceRef?.SourceId);
            Assert.DoesNotContain("owned", error.Message, StringComparison.Ordinal);
        });
        foreach (string kind in (string[])["TABLE", "VIEW", "MATERIALIZED VIEW", "SEQUENCE", "TYPE", "DOMAIN", "COLLATION", "FUNCTION", "PROCEDURE"])
        {
            Assert.Contains(errors.Exceptions, error => error.Message.Contains($"definition of {kind} '", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("TR", "OF", true, false)]
    [InlineData("YE", "FAL", true, false)]
    [InlineData("N", "1", false, true)]
    [InlineData("0", "ON", false, true)]
    public void DeclarativeAlters_PreserveViewSecurityOptionsWhenSettingOwner(
        string barrier, string invoker, bool expectedBarrier, bool expectedInvoker)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            ALTER VIEW v OWNER TO writer;
            CREATE VIEW v WITH (security_barrier = '{barrier}', security_invoker = '{invoker}') AS SELECT 1 AS id
            """), GetSchema(), 33);
        PgView view = builder.ToDefinition().Views.GetEntry("v");

        Assert.Equal("writer", view.Owner?.Name);
        Assert.Equal(expectedBarrier, view.SecurityBarrier);
        Assert.Equal(expectedInvoker, view.SecurityInvoker);
    }

    [Theory]
    [InlineData("DEFAULT")]
    [InlineData("FULL")]
    [InlineData("NOTHING")]
    public void DeclarativeAlters_PreserveExplicitModesAndDisabledFlags(string mode)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id INT);
            ALTER TABLE items REPLICA IDENTITY {mode}, DISABLE ROW LEVEL SECURITY, NO FORCE ROW LEVEL SECURITY
            """), GetSchema(), 33);

        PgTable table = builder.ToDefinition().Tables.GetEntry("items");
        Assert.Equal(PgReplicaIdentityMode.Parse(mode), Assert.IsType<PgReplicaIdentity.Mode>(table.ReplicaIdentity).Value);
        Assert.False(table.RowSecurityEnabled);
        Assert.False(table.RowSecurityForced);
        Assert.Contains($"REPLICA IDENTITY {mode}", table.ToAlterStateStatement(true)!.ToSql());
    }

    [Theory]
    [InlineData("PRIMARY KEY")]
    [InlineData("UNIQUE")]
    public void DeclarativeAlters_ResolveReplicaIdentityUsingNamedInlineConstraintIndex(string constraint)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            ALTER TABLE items REPLICA IDENTITY USING INDEX IX;
            CREATE TABLE items (id INT NOT NULL, CONSTRAINT ix {constraint} (id))
            """), GetSchema(), 34);

        PgTable table = builder.ToDefinition().Tables.GetEntry("items");
        Assert.Equal("ix", Assert.IsType<PgReplicaIdentity.UsingIndex>(table.ReplicaIdentity).Index.Name);
        Assert.Contains("REPLICA IDENTITY USING INDEX \"ix\"", table.ToAlterStateStatement(false)!.ToSql());
        Assert.Empty(table.ToAddIndexConstraintStatements(false));
    }

    [Theory]
    [InlineData("PRIMARY KEY", "ix")]
    [InlineData("CONSTRAINT items_key PRIMARY KEY", "items_key")]
    [InlineData("UNIQUE", "ix")]
    [InlineData("CONSTRAINT items_key UNIQUE", "items_key")]
    public void DeclarativeAlters_ResolveReplicaIdentityUsingAdoptedIndex(string constraint, string indexName)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id INT NOT NULL);
            CREATE UNIQUE INDEX ix ON items (id);
            ALTER TABLE items ADD {constraint} USING INDEX ix;
            ALTER TABLE items REPLICA IDENTITY USING INDEX {indexName}
            """), GetSchema(), 35);

        PgTable table = builder.ToDefinition().Tables.GetEntry("items");
        Assert.Equal(indexName, Assert.IsType<PgReplicaIdentity.UsingIndex>(table.ReplicaIdentity).Index.Name);
        Assert.Single(table.ToAddIndexConstraintStatements(false));
    }

    [Theory]
    [InlineData("FOR ALL TO PUBLIC, reader USING (id > 0)", "USING (id > 0) WITH CHECK (id > 0)")]
    [InlineData("FOR UPDATE TO \"Writer\", reader, READER USING (id > 0)", "FOR UPDATE TO reader, \"Writer\" USING (id > 0) WITH CHECK (id > 0)")]
    [InlineData("FOR SELECT TO PUBLIC USING (id > 0)", "FOR SELECT USING (id > 0)")]
    [InlineData("FOR DELETE TO PUBLIC USING (id > 0)", "FOR DELETE USING (id > 0)")]
    [InlineData("FOR INSERT TO PUBLIC WITH CHECK (id > 0)", "FOR INSERT WITH CHECK (id > 0)")]
    [InlineData("AS PERMISSIVE FOR ALL TO PUBLIC", "")]
    public void Policies_CompareEffectiveRolesAndChecks(string first, string equivalent)
    {
        PgPolicy declared = BuildPolicy(first);
        PgPolicy expected = BuildPolicy(equivalent);
        Assert.Equal(expected, declared);
        Assert.Equal(expected.GetHashCode(), declared.GetHashCode());

        static PgPolicy BuildPolicy(string clause)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT); CREATE POLICY p ON items {clause}"), GetSchema(), 34);
            return Assert.Single(builder.ToDefinition().Tables.GetEntry("items").Policies.Values);
        }
    }

    [Fact]
    public void Policies_OmitDefaultPublicRoleWhenReconstructingUnqualifiedTable()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE POLICY p ON items TO PUBLIC"),
            GetSchema(), 34);
        PgTable table = builder.ToDefinition().Tables.GetEntry("items");

        CreatePolicy emitted = Assert.Single(table.ToCreatePolicyStatements(false));
        Assert.Equal("items", Assert.Single(emitted.Table.Values).Name);
        Assert.Null(emitted.Roles);
        Assert.Null(emitted.Using);
        Assert.Null(emitted.WithCheck);
    }

    [Fact]
    public void Policies_CompareParsedAndManuallyConstructedConstantPolicies()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE POLICY p ON items USING (TRUE) WITH CHECK (FALSE)"),
            GetSchema(), 34);
        PgPolicy parsed = Assert.Single(builder.ToDefinition().Tables.GetEntry("items").Policies.Values);
        var manual = new PgPolicy(new Identifier("p", QuoteStyle.Ansi), false, PgPolicyCommand.All, [])
        {
            Using = new LiteralValue(new Value.Boolean(true)),
            WithCheck = new LiteralValue(new Value.Boolean(false))
        };

        Assert.Equal(parsed, manual);
        Assert.Equal(parsed.GetHashCode(), manual.GetHashCode());
    }
    [Theory]
    [InlineData("q ON items USING (id > 0)")]
    [InlineData("p ON items AS RESTRICTIVE USING (id > 0)")]
    [InlineData("p ON items FOR UPDATE USING (id > 0)")]
    [InlineData("p ON items TO reader USING (id > 0)")]
    [InlineData("p ON items USING (id > 1)")]
    [InlineData("p ON items USING (id > 0) WITH CHECK (id > 1)")]
    public void Policies_KeepMeaningfulDifferences(string different)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id INT);
            CREATE POLICY {different}
            """), GetSchema(), 34);
        var baseline = CreateBuilder();
        baseline.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE POLICY p ON items USING (id > 0)"),
            GetSchema(), 34);

        PgPolicy expected = Assert.Single(baseline.ToDefinition().Tables.GetEntry("items").Policies.Values);
        PgPolicy actual = Assert.Single(builder.ToDefinition().Tables.GetEntry("items").Policies.Values);
        Assert.NotEqual(expected, actual);
    }

    [Theory]
    [InlineData("FOR INSERT USING (id > 0)", "policy clauses")]
    [InlineData("FOR SELECT WITH CHECK (id > 0)", "policy clauses")]
    [InlineData("FOR DELETE WITH CHECK (id > 0)", "policy clauses")]
    [InlineData("TO PUBLIC, CURRENT_USER", "policy role")]
    public void Policies_RejectInvalidCommandClausesAndContextualRolesWithSource(string clause, string diagnostic)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT)"), GetSchema(), 34);
        builder.ProcessStatements(ParseStatements($"CREATE POLICY p ON items {clause}"), GetSchema(), 35);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);

        Assert.Contains(diagnostic, error.Message);
        Assert.Equal(35, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE VIEW items AS SELECT 1 AS id", "CREATE POLICY p ON items")]
    [InlineData("CREATE TABLE items (id INT)", "ALTER VIEW items OWNER TO writer")]
    [InlineData("CREATE MATERIALIZED VIEW items AS SELECT 1 AS id", "ALTER TABLE items ENABLE ROW LEVEL SECURITY")]
    [InlineData("CREATE SEQUENCE items", "ALTER TABLE items REPLICA IDENTITY FULL")]
    [InlineData("CREATE DOMAIN items AS INT", "ALTER TYPE items OWNER TO writer")]
    [InlineData("CREATE TYPE items AS ENUM ('ready')", "ALTER DOMAIN items OWNER TO writer")]
    [InlineData("", "ALTER TYPE missing OWNER TO writer")]
    [InlineData("", "ALTER TABLE missing ENABLE ROW LEVEL SECURITY")]
    public void DeclarativeAlters_RejectTargetsOfTheWrongKind(string create, string alter)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(create), GetSchema(), 34);
        builder.ProcessStatements(ParseStatements(alter), GetSchema(), 35);

        var error = Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(builder.ToDefinition);

        Assert.Contains(create.Length == 0 ? "missing" : "items", error.Message);
        Assert.Equal(35, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE INDEX ix ON items (id)", "id INT NOT NULL", "unique")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id) WHERE id > 0", "id INT NOT NULL", "non-partial")]
    [InlineData("CREATE UNIQUE INDEX ix ON items ((id + 1))", "id INT NOT NULL", "plain column")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id)", "id INT", "NOT NULL")]
    [InlineData("", "id INT NOT NULL, CONSTRAINT ix UNIQUE (id) DEFERRABLE", "deferrable")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id); ALTER TABLE items ADD UNIQUE USING INDEX ix DEFERRABLE",
        "id INT NOT NULL", "deferrable")]
    [InlineData("", "id INT, CONSTRAINT pk PRIMARY KEY (id)", "not declared")]
    [InlineData("", "id INT NOT NULL", "not declared")]
    public void DeclarativeAlters_RejectIneligibleReplicaIndexesWithSource(string index, string columns, string reason)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items ({columns}); {index}"), GetSchema(), 34);
        builder.ProcessStatements(ParseStatements("ALTER TABLE items REPLICA IDENTITY USING INDEX ix"), GetSchema(), 35);

        var error = Assert.Throws<DefinitionException.InvalidReplicaIdentity>(builder.ToDefinition);

        Assert.Contains(reason, error.Message);
        Assert.Equal(35, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("TABLE", "CURRENT_ROLE")]
    [InlineData("SEQUENCE", "SESSION_USER")]
    [InlineData("MATERIALIZED VIEW", "CURRENT_ROLE")]
    [InlineData("TYPE", "PUBLIC")]
    public void DeclarativeAlters_RejectContextualOrReservedOwnersDuringProcessing(string kind, string role)
    {
        var builder = CreateBuilder();

        var error = Assert.Throws<DefinitionException.OwnerRequiresNamedRole>(() =>
            builder.ProcessStatements(ParseStatements($"ALTER {kind} items OWNER TO {role}"), GetSchema(), 36));

        Assert.Contains($"OWNER TO for {kind} 'items'", error.Message);
        Assert.Equal(36, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void DeclarativeAlters_RejectConflictingTableAndOwnedSequenceOwners()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE SEQUENCE ids OWNED BY items.id;
            ALTER TABLE items OWNER TO writer
            """), GetSchema(), 36);
        builder.ProcessStatements(ParseStatements("ALTER SEQUENCE ids OWNER TO reader"), GetSchema(), 37);

        var error = Assert.Throws<DefinitionException.ConflictingOwnedSequenceOwner>(builder.ToDefinition);

        Assert.Equal(37, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void DeclarativeAlters_RejectTheWholeStatementBeforeQueuingAnyOperation()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT)"), GetSchema(), 37);

        Assert.Throws<DefinitionException>(() => builder.ProcessStatements(ParseStatements(
            "ALTER TABLE items REPLICA IDENTITY FULL, OWNER TO writer, ADD COLUMN label TEXT"), GetSchema(), 38));
        PgTable table = builder.ToDefinition().Tables.GetEntry("items");
        Assert.Null(table.ReplicaIdentity);
        Assert.Equal(PgTestConfig.DefaultOwner, table.Owner);
    }

    [Theory]
    [InlineData("", "postgres")]
    [InlineData("ALTER TABLE items OWNER TO writer;", "writer")]
    public void DeclarativeAlters_AcceptOwnedSequenceOwnerMatchingTheTableOwner(string tableOwner, string owner)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id INT);
            CREATE SEQUENCE ids OWNED BY items.id;
            {tableOwner}
            ALTER SEQUENCE ids OWNER TO {owner}
            """), GetSchema(), 39);

        PgDefinition definition = builder.ToDefinition();
        Assert.Equal(owner, definition.Sequences.GetEntry("ids").Owner?.Name);
        Assert.Equal(owner, definition.Tables.GetEntry("items").Owner?.Name);
    }

    [Theory]
    [InlineData("", true, "postgres")]
    [InlineData("ALTER TABLE items OWNER TO writer", true, "writer")]
    [InlineData("ALTER TABLE items OWNER TO writer", false, "writer")]
    public void OwnerPolicy_OwnedSequencesInheritTheTableOwner(string tableOwner, bool hasDefault, string expected)
    {
        PgConfig config = PgTestConfig.GetTestConfig();
        var builder = CreateBuilder(config: hasDefault ? config : config with { DefaultOwner = null });
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id INT);
            CREATE SEQUENCE ids OWNED BY items.id;
            {tableOwner}
            """), GetSchema(), 39);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(new Identifier(expected), definition.Sequences.GetEntry("ids").Owner);
    }

    [Fact]
    public void OwnerPolicy_OwnedSequenceOfAnUnownedTableIsNotReportedSeparately()
    {
        var builder = CreateBuilder(config: PgTestConfig.GetTestConfig() with { DefaultOwner = null });
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE SEQUENCE ids OWNED BY items.id
            """), GetSchema(), 38);

        var errors = Assert.Throws<ValidationExceptionSet>(builder.ToDefinition);

        var error = Assert.IsType<DefinitionException.MissingOwner>(Assert.Single(errors.Exceptions));
        Assert.Contains("definition of TABLE '", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OwnerPolicy_RejectsAnOwnedSequenceOwnerThatDiffersFromTheDefaultTableOwner()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE SEQUENCE ids OWNED BY items.id
            """), GetSchema(), 36);
        builder.ProcessStatements(ParseStatements("ALTER SEQUENCE ids OWNER TO writer"), GetSchema(), 37);

        var error = Assert.Throws<DefinitionException.ConflictingOwnedSequenceOwner>(builder.ToDefinition);

        Assert.Equal(37, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("ALTER TABLE public.items DISABLE ROW LEVEL SECURITY", "ROW LEVEL SECURITY")]
    [InlineData("ALTER TABLE public.items NO FORCE ROW LEVEL SECURITY", "FORCE ROW LEVEL SECURITY")]
    [InlineData("ALTER TABLE public.items REPLICA IDENTITY DEFAULT", "REPLICA IDENTITY")]
    [InlineData("ALTER TABLE public.items OWNER TO reader", "OWNER TO")]
    [InlineData("CREATE POLICY P ON public.items USING (id > 1)", "policy")]
    public void DeclarativeAlters_RejectConflictingDeclarationsAfterResolution(string sql, string attribute)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE POLICY p ON items USING (id > 0);
            ALTER TABLE items ENABLE ROW LEVEL SECURITY, FORCE ROW LEVEL SECURITY, REPLICA IDENTITY FULL, OWNER TO writer
            """), GetSchema(), 39);
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 40);

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Contains(attribute, error.Message);
        Assert.Equal(40, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE TEMP TABLE items (id INT)", typeof(DefinitionException.TempTable))]
    [InlineData("CREATE TEMPORARY TABLE items (id INT) ON COMMIT PRESERVE ROWS", typeof(DefinitionException.TempTable))]
    [InlineData("CREATE TEMP TABLE items (id INT) ON COMMIT DELETE ROWS", typeof(DefinitionException.TempTable))]
    [InlineData("CREATE TEMP TABLE items (id INT) ON COMMIT DROP", typeof(DefinitionException.TempTable))]
    [InlineData("CREATE TEMP TABLE items ON COMMIT DROP AS SELECT 1", typeof(DefinitionException.TempTable))]
    [InlineData("CREATE TABLE items AS SELECT 1", typeof(DefinitionException.CreateTableAsSelect))]
    [InlineData("CREATE UNLOGGED TABLE items AS SELECT 1", typeof(DefinitionException.CreateTableAsSelect))]
    public void ProcessStatements_RejectsTemporaryTablesAndCtasWithSources(string sql, Type expectedType)
    {
        var builder = CreateBuilder();
        var statement = Assert.IsType<CreateTable>(ParseStatement(sql));

        var exception = Assert.ThrowsAny<DefinitionException>(() => builder.ProcessStatements([statement], GetSchema(), 23));

        Assert.IsType(expectedType, exception);
        Assert.Equal(new SourceRef(23, statement.Meta.Start!.Value, statement.Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Fact]
    public void ProcessStatements_RejectsOnCommitForConstructedNonTemporaryTableWithSource()
    {
        var builder = CreateBuilder();
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TEMP TABLE items (id INT) ON COMMIT DROP")) with
        {
            Temporary = null
        };

        var exception = Assert.Throws<SqlSyntaxException.OnCommitNonTemporary>(() => builder.ProcessStatements([statement], GetSchema(), 23));

        Assert.Contains("items", exception.Message);
        Assert.Equal(new SourceRef(23, statement.Meta.Start!.Value, statement.Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Fact]
    public void ProcessStatements_CollectsAcrossSourcesAndSchemas()
    {
        var sourceManager = new SourceManager();
        var builder = CreateBuilder(sourceManager);
        SchemaIdentifier schema = GetSchema();
        var otherSchema = new SchemaIdentifier("other", schema.Catalog);

        builder.ProcessStatements(ParseStatements("CREATE DOMAIN label AS other.mood"), schema, 3);
        builder.ProcessStatements(ParseStatements("CREATE TYPE mood AS ENUM ('happy')"), otherSchema, 4);

        ObjectHandle domainHandle = ObjectHandle.Create(ObjectIdentifier.FromStrings("catalog", "public", "label"), NameHandling.LowercaseUnlessQuoted, PgNameScopes.Type);
        ObjectHandle typeHandle = ObjectHandle.Create(ObjectIdentifier.FromStrings("catalog", "other", "mood"), NameHandling.LowercaseUnlessQuoted, PgNameScopes.Type);
        Assert.Equal(3, sourceManager.GetSourceRef(domainHandle)?.SourceId);
        Assert.Equal(4, sourceManager.GetSourceRef(typeHandle)?.SourceId);
    }

    [Fact]
    public void DefinitionModels_PreserveResolvedCustomTypeIdentities()
    {
        ObjectIdentifier tableName = ObjectIdentifier.FromStrings("catalog", "public", "items");
        ObjectIdentifier enumName = ObjectIdentifier.FromStrings("catalog", "app", "mood");
        ObjectIdentifier domainName = ObjectIdentifier.FromStrings("catalog", "app", "label");
        ObjectIdentifier compositeName = ObjectIdentifier.FromStrings("catalog", "app", "details");
        var definition = new PgDefinition();
        ObjectHandle enumHandle = ObjectHandle.Create(enumName, NameHandling.None, PgNameScopes.Type);
        ObjectHandle domainHandle = ObjectHandle.Create(domainName, NameHandling.None, PgNameScopes.Type);
        ObjectHandle compositeHandle = ObjectHandle.Create(compositeName, NameHandling.None, PgNameScopes.Type);
        definition.CustomTypes.Add(enumHandle, new PgCustomType.Enumerated(enumName, ["sad", "happy"]));
        definition.CustomTypes.Add(domainHandle, new PgCustomType.Domain(domainName, new DataType.Text()));
        definition.CustomTypes.Add(compositeHandle, new PgCustomType.Composite(compositeName,
        [
            new PgCompositeTypeField(new Identifier("label"), new PgDataType.Custom(domainName))
        ]));
        var table = new PgTable(tableName,
        [
            new PgColumn(new ColumnIdentifier("mood", tableName), new PgDataType.Custom(enumName))
        ]);
        definition.Tables.Add(tableName, table);

        Assert.Equal(3, definition.CustomTypes.Count);
        Assert.Equal(enumName, Assert.IsType<PgDataType.Custom>(Assert.Single(table.Columns).DataType).Name);
        var domain = Assert.IsType<PgCustomType.Domain>(definition.CustomTypes[domainHandle]);
        Assert.IsType<DataType.Text>(domain.BaseType);
        var composite = Assert.IsType<PgCustomType.Composite>(definition.CustomTypes[compositeHandle]);
        Assert.Equal(domainName, Assert.IsType<PgDataType.Custom>(Assert.Single(composite.Attributes).DataType).Name);
        Assert.Equal(new[] { "sad", "happy" }, Assert.IsType<PgCustomType.Enumerated>(definition.CustomTypes[enumHandle]).Labels);
        Assert.Equal(new[] { "mood" }, table.ToPseudoTable().SelectableItems);
    }

    [Theory]
    [InlineData("CREATE DOMAIN loop AS loop")]
    [InlineData("CREATE DOMAIN first AS second; CREATE DOMAIN second AS first")]
    [InlineData("CREATE TYPE loop AS (child loop)")]
    [InlineData("CREATE DOMAIN first AS second; CREATE TYPE second AS (child first)")]
    [InlineData("CREATE TABLE loop (child loop)")]
    [InlineData("CREATE TABLE first (child second); CREATE TYPE second AS (child first)")]
    [InlineData("CREATE DOMAIN loop AS loop[]")]
    [InlineData("CREATE TYPE loop AS (child loop[])")]
    [InlineData("CREATE TABLE loop (child loop[])")]
    [InlineData("CREATE DOMAIN first AS second[]; CREATE TYPE second AS (child first[])")]
    public void ToDefinition_RejectsCyclicTypeDependencies(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 9);

        var exception = Assert.Throws<SqlSyntaxException.CyclicTypeDependency>(builder.ToDefinition);

        Assert.Contains("Cyclic type dependency", exception.Message);
        Assert.Contains(" -> ", exception.Message);
        Assert.Equal(9, exception.ObjectSourceRef?.SourceId);
        Assert.Equal(exception.Cycle[0], exception.Cycle[^1]);
        Assert.True(exception.Cycle.Count >= 2);
    }

    [Theory]
    [InlineData("CREATE DOMAIN label AS missing")]
    [InlineData("CREATE TYPE details AS (label missing)")]
    [InlineData("CREATE TABLE items (label missing)")]
    [InlineData("CREATE DOMAIN label AS missing[]")]
    [InlineData("CREATE TYPE details AS (label missing[])")]
    [InlineData("CREATE TABLE items (label missing[])")]
    [InlineData("CREATE FUNCTION f() RETURNS SETOF missing LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f() RETURNS TABLE (value missing[]) LANGUAGE plpgsql AS 'opaque'")]
    public void ToDefinition_RejectsMissingTypesWithSource(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 8);

        var exception = Assert.Throws<SqlSyntaxException.TypeNotFound>(builder.ToDefinition);

        Assert.Contains("missing", exception.Message);
        Assert.Equal("missing", exception.TypeName.ToSql());
        Assert.Equal(["pg_catalog", "public"], exception.SearchedSchemas.Select(schema => schema.Name));
        Assert.Equal(8, exception.ObjectSourceRef?.SourceId);
        Assert.Equal(sql.IndexOf("missing", StringComparison.Ordinal), exception.ObjectSourceRef?.Start);
    }

    [Fact]
    public void ToDefinition_ResolvesRoutineSignaturesWithoutFlatteningDomains()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE FUNCTION Echo(value label) RETURNS label RETURN value; CREATE PROCEDURE save(IN value label) BEGIN ATOMIC SELECT value; END; CREATE DOMAIN label AS TEXT"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        PgStoredFunction function = Assert.Single(definition.Functions).Value;
        PgStoredProcedure procedure = Assert.Single(definition.Procedures).Value;
        Assert.Equal("echo", function.Name.Name);
        Assert.Equal("label", Assert.IsType<PgDataType.Custom>(Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType).Name.Name);
        Assert.Equal("label", Assert.IsType<PgDataType.Custom>(Assert.Single(function.Parameters).DataType).Name.Name);
        Assert.Equal("label", Assert.IsType<PgDataType.Custom>(Assert.Single(procedure.Parameters).DataType).Name.Name);
        Assert.Equal(RoutineParameterDirection.In, Assert.IsType<RoutineParameter.Postgres>(Assert.Single(procedure.Parameters)).Direction);
        Assert.IsType<PgCustomType.Domain>(Assert.Single(definition.CustomTypes).Value);
    }

    [Theory]
    [InlineData("value INT", "renamed INTEGER DEFAULT 1")]
    [InlineData("value INT", "INOUT renamed pg_catalog.int4")]
    [InlineData("value INT", "value int4")]
    [InlineData("value INT", "value INT, OUT result INT")]
    [InlineData("", "OUT result INT")]
    [InlineData("values INT[]", "VARIADIC values INTEGER[]")]
    [InlineData("values pg_catalog._int4", "values INTEGER[2][3]")]
    [InlineData("value NUMERIC(10, 2)", "value DECIMAL")]
    [InlineData("value CHAR(10)", "value pg_catalog.bpchar")]
    [InlineData("value VARCHAR(10)", "value VARCHAR")]
    [InlineData("value BIT(10)", "value BIT")]
    [InlineData("value BIT VARYING(10)", "value VARBIT")]
    [InlineData("value TIME(3)", "value TIME WITHOUT TIME ZONE")]
    [InlineData("value TIMESTAMP(3) WITH TIME ZONE", "value pg_catalog.timestamptz")]
    [InlineData("value INTERVAL DAY TO SECOND(3)", "value INTERVAL")]
    [InlineData("value label", "value public.label")]
    [InlineData("value label[][]", "value public._label")]
    public void RoutineIdentity_UsesResolvedInputTypesNotParameterSyntax(string left, string right)
    {
        var first = CreateBuilder();
        first.ProcessStatements(ParseStatements(
            $"CREATE FUNCTION Echo({left}) RETURNS INT LANGUAGE sql AS 'opaque'; CREATE DOMAIN label AS TEXT"), GetSchema(), 0);
        var second = CreateBuilder();
        second.ProcessStatements(ParseStatements(
            $"CREATE DOMAIN label AS TEXT; CREATE FUNCTION \"echo\"({right}) RETURNS INT LANGUAGE sql AS 'opaque'"), GetSchema(), 1);

        PgStoredFunction firstFunction = Assert.Single(first.ToDefinition().Functions).Value;
        PgStoredFunction secondFunction = Assert.Single(second.ToDefinition().Functions).Value;

        Assert.Equal(firstFunction.Identity, secondFunction.Identity);
        Assert.Equal(firstFunction.Identity.GetHashCode(), secondFunction.Identity.GetHashCode());
        Assert.NotNull(firstFunction.Identity.Parameters);
        Assert.Equal(0, firstFunction.Identity.CompareTo(secondFunction.Identity));
        var routines = new DatabaseObjectDict<PgStoredFunction>
        {
            { firstFunction.Identity, firstFunction }
        };
        Assert.Throws<ArgumentException>(() => routines.Add(secondFunction.Identity, secondFunction));
    }

    [Theory]
    [InlineData("value INT", "value BIGINT")]
    [InlineData("value label", "value TEXT")]
    [InlineData("value label", "value other.label")]
    [InlineData("value label", "value \"Label\"")]
    [InlineData("value INT", "value \"INT\"")]
    [InlineData("value label[]", "value \"label[]\"")]
    [InlineData("value INT", "value INT[]")]
    [InlineData("value TIME", "value TIME WITH TIME ZONE")]
    [InlineData("value INT, text_value TEXT", "text_value TEXT, value INT")]
    [InlineData("", "value INT DEFAULT 1")]
    [InlineData("value anyelement", "value anycompatible")]
    public void RoutineIdentity_PreservesDistinctInputTypes(string left, string right)
    {
        const string types = """
            CREATE DOMAIN label AS TEXT;
            CREATE DOMAIN other.label AS TEXT;
            CREATE DOMAIN "Label" AS TEXT;
            CREATE DOMAIN "INT" AS TEXT;
            CREATE DOMAIN "label[]" AS TEXT;
            """;
        var first = CreateBuilder();
        first.ProcessStatements(ParseStatements(
            $"{types} CREATE FUNCTION f({left}) RETURNS INT LANGUAGE sql AS 'opaque'"), GetSchema(), 0);
        var second = CreateBuilder();
        second.ProcessStatements(ParseStatements(
            $"{types} CREATE FUNCTION f({right}) RETURNS INT LANGUAGE sql AS 'opaque'"), GetSchema(), 1);

        PgStoredFunction firstFunction = Assert.Single(first.ToDefinition().Functions).Value;
        PgStoredFunction secondFunction = Assert.Single(second.ToDefinition().Functions).Value;
        ObjectHandle firstIdentity = firstFunction.Identity;
        ObjectHandle secondIdentity = secondFunction.Identity;

        Assert.NotEqual(firstIdentity, secondIdentity);
        Assert.NotEqual(0, firstIdentity.CompareTo(secondIdentity));
        var routines = new DatabaseObjectDict<PgStoredFunction>
        {
            { firstIdentity, firstFunction },
            { secondIdentity, secondFunction }
        };
        Assert.Equal(2, routines.Count);
        Assert.Equal(firstFunction, routines[firstIdentity]);
        Assert.Equal(secondFunction, routines[secondIdentity]);
    }

    [Fact]
    public void RoutineIdentity_IsSharedByFunctionsAndProceduresAndExcludesResults()
    {
        var first = CreateBuilder();
        first.ProcessStatements(ParseStatements(
            "CREATE FUNCTION f(value INT) RETURNS TEXT LANGUAGE sql AS 'opaque'"), GetSchema(), 0);
        var second = CreateBuilder();
        second.ProcessStatements(ParseStatements(
            "CREATE PROCEDURE f(INOUT renamed INTEGER) LANGUAGE sql AS 'opaque'"), GetSchema(), 1);

        ObjectHandle functionIdentity = Assert.Single(first.ToDefinition().Functions).Value.Identity;
        ObjectHandle procedureIdentity = Assert.Single(second.ToDefinition().Procedures).Value.Identity;

        Assert.Equal(functionIdentity, procedureIdentity);
        Assert.Equal("catalog.public.f(INT)", functionIdentity.ToString());
        Assert.NotEqual(functionIdentity, functionIdentity with { Parameters = null });
    }

    [Fact]
    public void RoutineIdentity_QualifiesAndEscapesCustomTypeNames()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE DOMAIN "a""b"."x.y[]" AS TEXT;
            CREATE FUNCTION f(value "a""b"."x.y[]"[]) RETURNS INT LANGUAGE sql AS 'opaque'
            """), GetSchema(), 0);

        ObjectHandle identity = Assert.Single(builder.ToDefinition().Functions).Value.Identity;

        Assert.NotNull(identity.Parameters);
        Assert.Equal(["\"catalog\".\"a\"\"b\".\"x.y[]\"[]"], identity.Parameters.Value);
    }

    [Theory]
    [InlineData("int2")]
    [InlineData("int4")]
    [InlineData("int8")]
    [InlineData("float4")]
    [InlineData("float8")]
    [InlineData("serial")]
    public void RoutineIdentity_ResolvesNamedTypesThroughSearchPathInDeclarationsAndComments(string type)
    {
        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier("app"), new Identifier("pg_catalog")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION app.f(value {type}) RETURNS INT LANGUAGE sql AS 'opaque';
            COMMENT ON FUNCTION app.f(app.{type}) IS 'function';
            CREATE PROCEDURE app.p(value app.{type}[]) LANGUAGE sql AS 'opaque';
            COMMENT ON PROCEDURE app.p({type}[]) IS 'procedure';
            CREATE DOMAIN app.{type} AS TEXT;
            """), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal($"\"catalog\".\"app\".\"{type}\"", Assert.Single(Assert.Single(definition.Functions.Values).Identity.Parameters!.Value));
        Assert.Equal($"\"catalog\".\"app\".\"{type}\"[]", Assert.Single(Assert.Single(definition.Procedures.Values).Identity.Parameters!.Value));
        Assert.Equal(2, definition.Comments.Count);
    }

    [Theory]
    [InlineData("smallserial")]
    [InlineData("serial2")]
    [InlineData("serial")]
    [InlineData("serial4")]
    [InlineData("bigserial")]
    [InlineData("serial8")]
    public void RoutineIdentity_ReportsMissingSerialTypeWithSource(string type)
    {
        string sql = $"CREATE FUNCTION f(value {type}) RETURNS INT LANGUAGE sql AS 'opaque'";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 8);

        var exception = Assert.Throws<SqlSyntaxException.TypeNotFound>(builder.ToDefinition);

        Assert.Equal(type, exception.TypeName.ToSql());
        Assert.Equal(8, exception.ObjectSourceRef?.SourceId);
        Assert.Equal(sql.IndexOf(type, StringComparison.Ordinal), exception.ObjectSourceRef?.Start);
    }

    [Fact]
    public void RoutineOverloads_RegisterResolvedSignaturesAndSourcesInEitherOrder()
    {
        var statements = ParseStatements("""
            CREATE FUNCTION app.route(value app.route.value%TYPE) RETURNS INT LANGUAGE sql AS 'opaque';
            CREATE FUNCTION app.route(value app.label) RETURNS INT LANGUAGE sql AS 'opaque';
            CREATE FUNCTION app.route(OUT result INT) LANGUAGE sql AS 'opaque';
            CREATE PROCEDURE app.route(value TEXT) LANGUAGE sql AS 'opaque';
            CREATE PROCEDURE app.route(value BIGINT) LANGUAGE sql AS 'opaque';
            CREATE DOMAIN app.label AS TEXT;
            CREATE TABLE app.route (value INT)
            """);
        var sources = new SourceManager();
        var builder = CreateBuilder(sources);
        var reversed = CreateBuilder();
        for (int i = 0; i < statements.Count; i++)
        {
            builder.ProcessStatements([statements[i]], GetSchema(), i);
            reversed.ProcessStatements([statements[^(i + 1)]], GetSchema(), statements.Count - i - 1);
        }

        PgDefinition definition = builder.ToDefinition();
        PgDefinition reverseDefinition = reversed.ToDefinition();
        var bareName = new ObjectHandle("catalog", "app", "route");
        ObjectHandle intSignature = bareName with { Parameters = new ValueArray<string>(["INT"]) };
        ObjectHandle domainSignature = bareName with { Parameters = new ValueArray<string>(["\"catalog\".\"app\".\"label\""]) };
        ObjectHandle noInputs = bareName with { Parameters = new ValueArray<string>([]) };
        ObjectHandle textSignature = bareName with { Parameters = new ValueArray<string>(["TEXT"]) };
        ObjectHandle bigintSignature = bareName with { Parameters = new ValueArray<string>(["BIGINT"]) };

        Assert.Equal(definition.Functions, reverseDefinition.Functions);
        Assert.Equal(definition.Procedures, reverseDefinition.Procedures);
        Assert.Equal(intSignature, definition.Functions[intSignature].Identity);
        Assert.Equal(domainSignature, definition.Functions[domainSignature].Identity);
        Assert.Equal(noInputs, definition.Functions[noInputs].Identity);
        Assert.Equal(textSignature, definition.Procedures[textSignature].Identity);
        Assert.Equal(bigintSignature, definition.Procedures[bigintSignature].Identity);
        Assert.False(definition.Functions.ContainsKey(bareName));
        Assert.Equal(0, sources.GetSourceRef(intSignature)?.SourceId);
        Assert.Equal(3, sources.GetSourceRef(textSignature)?.SourceId);
        Assert.Equal(6, sources.GetSourceRef(bareName)?.SourceId);
    }

    [Theory]
    [InlineData("FUNCTION f(a NUMERIC(8, 2)) RETURNS INT", "FUNCTION F(b DECIMAL DEFAULT 0) RETURNS TEXT", "NUMERIC")]
    [InlineData("FUNCTION f(a INT, OUT result INT)", "FUNCTION f(a pg_catalog.int4) RETURNS INT", "INT")]
    [InlineData("PROCEDURE f(a INT[])", "PROCEDURE f(VARIADIC a INTEGER[])", "INT[]")]
    [InlineData("FUNCTION f(a INT) RETURNS INT", "PROCEDURE f(INOUT b INTEGER)", "INT")]
    [InlineData("PROCEDURE f(a INTEGER)", "FUNCTION f(a INT) RETURNS INT", "INT")]
    public void RoutineOverloads_ReportConflictingSignaturesAtTheSecondDeclaration(string first, string second, string signature)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE {first} LANGUAGE sql AS 'opaque'"), GetSchema(), 74);
        builder.ProcessStatements(ParseStatements($"CREATE {second} LANGUAGE sql AS 'opaque'"), GetSchema(), 12);

        var exception = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Contains($"catalog.public.f({signature})", exception.Message);
        Assert.Equal(12, exception.ObjectSourceRef?.SourceId);
        Assert.Equal(0, exception.ObjectSourceRef?.Start);
    }

    [Fact]
    public void RoutineComments_ResolveForwardReferencesWithOutputArguments()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("COMMENT ON PROCEDURE p(INT, TEXT) IS 'procedure comment'"), GetSchema(), 1);
        builder.ProcessStatements(ParseStatements("""
            CREATE PROCEDURE p(IN value INT, OUT result TEXT) LANGUAGE sql AS 'opaque'
            """), GetSchema(), 2);

        PgDefinition definition = builder.ToDefinition();

        var target = Assert.IsType<PgCommentTarget.Routine>(Assert.Single(definition.Comments).Key);
        Assert.IsType<DataType.Int>(Assert.Single(target.ArgumentTypes));
        Assert.Contains("(IN INT)", target.ToStatementTarget().ToSql());
    }

    [Fact]
    public void RoutineOperations_ExplicitModesDisambiguateProcedureCommentsAndRoundTrip()
    {
        const string declarations = """
            CREATE PROCEDURE p(IN value INT, OUT result TEXT) LANGUAGE sql AS 'opaque';
            CREATE PROCEDURE p(INT, TEXT) LANGUAGE sql AS 'opaque'
            """;
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(declarations + "; COMMENT ON PROCEDURE p(IN INT, IN TEXT) IS 'two inputs'"), GetSchema(), 0);
        KeyValuePair<PgCommentTarget, string> comment = Assert.Single(builder.ToDefinition().Comments);

        var rebuilt = CreateBuilder();
        string sql = new CommentOn(comment.Key.ToStatementTarget(), Value.SingleQuotedString.FromDecoded(comment.Value)).ToSql();
        rebuilt.ProcessStatements(ParseStatements(declarations + "; " + sql), GetSchema(), 1);

        Assert.Equal(comment, Assert.Single(rebuilt.ToDefinition().Comments));
    }

    [Fact]
    public void RoutineOperations_ResolveVisibleOverloadsByExactSignature()
    {
        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier("app"), new Identifier("public")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION public.f(INT) RETURNS INT RETURN 0;
            CREATE FUNCTION public.f(TEXT) RETURNS INT RETURN 0;
            CREATE FUNCTION app.f(INT) RETURNS INT RETURN 0;
            ALTER FUNCTION f(INTEGER) OWNER TO writer;
            COMMENT ON FUNCTION f(INTEGER) IS 'integer';
            COMMENT ON FUNCTION f(TEXT) IS 'text'
            """), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        var comments = definition.Comments;

        PgStoredFunction owned = Assert.Single(definition.Functions.Values, function => function.Owner?.Name == "writer");
        Assert.Equal("app", owned.Name.Schema.Name);
        Assert.Equal("writer", owned.Owner?.Name);
        Assert.Equal(new ValueArray<string>(["INT"]), owned.Identity.Parameters);
        Assert.Equal("app", Assert.IsType<PgCommentTarget.Routine>(Assert.Single(comments, entry => entry.Value == "integer").Key).Name.Schema.Name);
        Assert.Equal("public", Assert.IsType<PgCommentTarget.Routine>(Assert.Single(comments, entry => entry.Value == "text").Key).Name.Schema.Name);
    }

    [Theory]
    [InlineData("ALTER FUNCTION f(TEXT) OWNER TO writer", "f(TEXT)")]
    [InlineData("ALTER FUNCTION p(INT) OWNER TO writer", "p(INT)")]
    public void RoutineOperations_ReportMissingTargetsAtTheReference(string sql, string target)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION f() RETURNS INT RETURN 0;
            CREATE PROCEDURE p(INT) LANGUAGE sql AS 'opaque'
            """), GetSchema(), sourceId: 12);
        builder.ProcessStatements(ParseStatements(sql, sourceId: 12), GetSchema(), 12);

        var error = Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(builder.ToDefinition);

        Assert.Equal(12, error.ObjectSourceRef?.SourceId);
        Assert.Equal(sql.IndexOf(target, StringComparison.Ordinal), error.ObjectSourceRef?.Start);
    }

    [Theory]
    [InlineData("ALTER PROCEDURE f OWNER TO writer")]
    [InlineData("ALTER PROCEDURE f(INT, TEXT) OWNER TO writer")]
    public void RoutineOperations_ReportAmbiguousBareAndModeLessTargets(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE PROCEDURE f(IN value INT, OUT result TEXT) LANGUAGE sql AS 'opaque';
            CREATE PROCEDURE f(INT, TEXT) LANGUAGE sql AS 'opaque';
            CREATE FUNCTION f() RETURNS INT RETURN 0
            """), GetSchema(), 0);
        builder.ProcessStatements(ParseStatements(sql, sourceId: 12), GetSchema(), 12);

        var error = Assert.Throws<SqlSyntaxException.AmbiguousRoutine>(builder.ToDefinition);

        Assert.Equal(12, error.ObjectSourceRef?.SourceId);
        Assert.Equal(sql.IndexOf(" f", StringComparison.Ordinal) + 1, error.ObjectSourceRef?.Start);
    }

    [Fact]
    public void RoutineOperations_ReportAmbiguityBetweenDistinctInputAndAllArgumentMatches()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE PROCEDURE p(IN value INT, OUT result TEXT) LANGUAGE sql AS 'opaque';
            CREATE PROCEDURE p(IN value INT, IN label TEXT, OUT result BOOLEAN) LANGUAGE sql AS 'opaque';
            ALTER PROCEDURE p(INT, TEXT) OWNER TO writer
            """, sourceId: 3), GetSchema(), 3);

        var error = Assert.Throws<SqlSyntaxException.AmbiguousRoutine>(builder.ToDefinition);

        Assert.Equal(3, error.ObjectSourceRef?.SourceId);
        Assert.Contains("p(INT, TEXT)", error.Message);
    }

    [Fact]
    public void RoutineOwners_BindBeforeOrAfterCreateUsingCanonicalSignatures()
    {
        const string declarations = """
            CREATE DOMAIN label AS TEXT;
            CREATE FUNCTION f() RETURNS INT RETURN 0;
            CREATE FUNCTION f(label) RETURNS INT RETURN 0;
            CREATE PROCEDURE p(IN value INT, OUT result TEXT) LANGUAGE sql AS 'opaque'
            """;
        const string owners = """
            ALTER FUNCTION f(public.label) OWNER TO WRITER;
            ALTER PROCEDURE p(INTEGER, TEXT) OWNER TO "CURRENT_USER"
            """;

        PgDefinition forward = Build(owners, declarations);
        PgDefinition reverse = Build(declarations, owners.Replace("WRITER", "\"writer\"", StringComparison.Ordinal));

        Assert.Equal(forward.Functions, reverse.Functions);
        Assert.Equal(forward.Procedures, reverse.Procedures);
        Assert.Equal(PgTestConfig.DefaultOwner, Assert.Single(forward.Functions.Values, function => function.Parameters.Count == 0).Owner);
        Assert.Equal(new Identifier("writer"), Assert.Single(forward.Functions.Values, function => function.Parameters.Count == 1).Owner);
        Assert.Equal(new Identifier("CURRENT_USER", QuoteStyle.Ansi), Assert.Single(forward.Procedures.Values).Owner);

        static PgDefinition Build(string first, string second)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements(ParseStatements(first), GetSchema(), 0);
            builder.ProcessStatements(ParseStatements(second), GetSchema(), 1);
            return builder.ToDefinition();
        }
    }

    [Theory]
    [InlineData("another_owner")]
    [InlineData("writer")]
    public void RoutineOwners_RejectMultipleDeclarationsOfTheSameCanonicalTarget(string secondOwner)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION f(INT) RETURNS INT RETURN 0;
            ALTER FUNCTION f(INT) OWNER TO writer
            """), GetSchema(), 0);
        builder.ProcessStatements(ParseStatements($"ALTER FUNCTION public.f(INTEGER) OWNER TO {secondOwner}", sourceId: 12), GetSchema(), 12);

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Contains("OWNER TO for FUNCTION catalog.public.f(INT)", error.Message);
        Assert.Equal(12, error.ObjectSourceRef?.SourceId);
        Assert.Equal(0, error.ObjectSourceRef?.Start);
    }

    [Theory]
    [InlineData("CURRENT_USER")]
    [InlineData("CURRENT_ROLE")]
    [InlineData("SESSION_USER")]
    [InlineData("PUBLIC")]
    [InlineData("\"none\"")]
    public void RoutineOwners_RequireNamedRoles(string role)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE FUNCTION f(id INT) RETURNS INT RETURN 0"), GetSchema(), 0);
        builder.ProcessStatements(ParseStatements($"ALTER FUNCTION f(INTEGER) OWNER TO {role}", sourceId: 12), GetSchema(), 12);

        var error = Assert.Throws<DefinitionException.OwnerRequiresNamedRole>(builder.ToDefinition);

        Assert.Contains("OWNER TO for FUNCTION 'catalog.public.f(INT)'", error.Message);
        Assert.Contains(role, error.Message);
        Assert.Equal(12, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("IMMUTABLE")]
    [InlineData("IMMUTABLE RESTRICT")]
    [InlineData("RENAME TO renamed")]
    public void RoutineOwners_RejectOtherAlterActionsInDefinitions(string action)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE FUNCTION f() RETURNS INT RETURN 0"), GetSchema(), 0);
        string sql = $"ALTER FUNCTION f() {action}";

        var error = Assert.Throws<DefinitionException.RoutineAlterRequiresOwnerTo>(() =>
            builder.ProcessStatements(ParseStatements(sql, sourceId: 12), GetSchema(), 12));

        Assert.Contains("OWNER TO", error.Message);
        Assert.Equal(12, error.ObjectSourceRef?.SourceId);
        Assert.Equal(sql.IndexOf("ALTER", StringComparison.Ordinal), error.ObjectSourceRef?.Start);
    }

    [Fact]
    public void ToDefinition_InferFunctionReturnsFromOutputParameters()
    {
        const string sql = "CREATE DOMAIN label AS TEXT; "
            + "CREATE FUNCTION one_result(IN value INT, OUT result label) LANGUAGE plpgsql AS 'opaque'; "
            + "CREATE FUNCTION multiple_results(OUT number INT, OUT label TEXT) LANGUAGE plpgsql AS 'opaque'";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        var functions = builder.ToDefinition().Functions;
        var noInputs = new ValueArray<string>([]);
        PgStoredFunction one = functions[new ObjectHandle("catalog", "public", "one_result", Parameters: new ValueArray<string>(["INT"]))];
        PgStoredFunction multiple = functions[new ObjectHandle("catalog", "public", "multiple_results", Parameters: noInputs)];

        Assert.Equal("label", Assert.IsType<PgDataType.Custom>(Assert.IsType<FunctionReturn.DataTypeReturn>(one.ReturnType).DataType).Name.Name);
        Assert.Equal(PgPseudoType.Record, Assert.IsType<FunctionReturn.PseudoType>(multiple.ReturnType).Type);
        Assert.Equal("result", Assert.IsType<RoutineParameter.Postgres>(one.Parameters[1]).Name!.Name);
        Assert.Null(Assert.IsType<RoutineParameter.Postgres>(multiple.Parameters[0]).DefaultExpression);
    }

    [Theory]
    [InlineData("value anyelement", "value")]
    [InlineData("anyelement", null)]
    public void ToDefinition_PreservesPseudoTypesInFunctionParametersAndReturns(string declaration, string? name)
    {
        string sql = $"CREATE FUNCTION polymorphic({declaration}) RETURNS anyelement LANGUAGE plpgsql AS 'opaque'";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);
        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions).Value;
        var parameter = Assert.IsType<RoutineParameter.Postgres>(Assert.Single(function.Parameters));

        Assert.Equal(PgPseudoType.AnyElement, Assert.IsType<PgDataType.PseudoType>(parameter.DataType).Type);
        Assert.Equal(PgPseudoType.AnyElement, Assert.IsType<FunctionReturn.PseudoType>(function.ReturnType).Type);
        Assert.Equal(DataTypeClass.System, parameter.DataType.Class);
        Assert.Equal(name, parameter.Name?.Name);
    }

    [Theory]
    [InlineData("OUT result anyelement", "")]
    [InlineData("OUT result anyelement", "RETURNS anyelement")]
    [InlineData("OUT result anyelement", "RETURNS SETOF anyelement")]
    [InlineData("INOUT value anyelement", "RETURNS anyelement")]
    [InlineData("OUT result record", "RETURNS record")]
    public void ToDefinition_PseudoTypeOutputReturnsRoundTrip(string outputParameter, string returnsClause)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            $"CREATE FUNCTION f(input anyelement, {outputParameter}) {returnsClause} LANGUAGE plpgsql AS 'opaque'"), GetSchema(), 0);

        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions).Value;
        FunctionReturn element = function.ReturnType is FunctionReturn.SetOf set ? set.ReturnType : function.ReturnType;
        Assert.IsType<FunctionReturn.PseudoType>(element);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 1);
        PgStoredFunction rebuiltFunction = Assert.Single(rebuilt.ToDefinition().Functions).Value;

        Assert.Equal(function.Parameters, rebuiltFunction.Parameters);
        Assert.Equal(function.ReturnType, rebuiltFunction.ReturnType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToDefinition_ResolvesPgTypeOfRoutineReferencesWithoutChangingTheAst(bool tableFirst)
    {
        const string functionSql = """
        CREATE FUNCTION anchored(value app.users.id%TYPE)
            RETURNS app.users.id%TYPE LANGUAGE plpgsql AS 'opaque'
        """;
        const string tableSql = "CREATE TABLE app.users (id INT)";

        var builder = CreateBuilder();

        var funcStatement = Assert.IsType<CreateFunction>(ParseStatement(functionSql));
        string originalSql = funcStatement.ToSql();
        if (tableFirst)
        {
            builder.ProcessStatements(ParseStatements(tableSql), GetSchema(), 1);
        }
        builder.ProcessStatements([funcStatement], GetSchema(), 0);
        if (!tableFirst)
        {
            builder.ProcessStatements(ParseStatements(tableSql), GetSchema(), 1);
        }

        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions).Value;
        var parameter = Assert.IsType<RoutineParameter.Postgres>(Assert.Single(function.Parameters));

        Assert.IsType<DataType.Int>(parameter.DataType);
        Assert.IsType<DataType.Int>(Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType);
        Assert.Equal("app.users.id%TYPE", Assert.IsType<DataTypeReference.PgTypeOf>(Assert.Single(funcStatement.Parameters).DataType).ToSql());
        Assert.Equal(originalSql, funcStatement.ToSql());

        Assert.IsType<DataTypeReference.PgTypeOf>(Assert.IsType<StatementFunctionReturn.DataTypeReturn>(funcStatement.ReturnType).DataType);
        string generatedSql = function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();
        Assert.DoesNotContain("%TYPE", generatedSql);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(generatedSql), GetSchema(), 1);
        PgStoredFunction rebuiltFunction = Assert.Single(rebuilt.ToDefinition().Functions).Value;

        Assert.Equal(function.Parameters, rebuiltFunction.Parameters);
        Assert.Equal(function.ReturnType, rebuiltFunction.ReturnType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToDefinition_BindsProceduralAnchoredTypesInLocalLabelParameterAndRelationScopes(bool tableFirst)
    {
        var builder = CreateBuilder();

        var function = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION anchored(p INT) RETURNS INT LANGUAGE plpgsql AS 'opaque'"));
        var body = Assert.IsType<BeginEnd>(ParseStatement("""
            DECLARE
                by_name p%TYPE;
                by_position $1%TYPE;
                by_routine_label anchored.p%TYPE;
                by_relation app.items.id%TYPE;
                row_type app.items%ROWTYPE;
                cursor_value CURSOR (by_parameter p%TYPE, by_position $1%TYPE) FOR SELECT 1;
            BEGIN
                <<inner>>
                DECLARE
                    p TEXT;
                    by_label inner.p%TYPE;
                    by_shadow p%TYPE;
                BEGIN
                    NULL;
                END inner;
            END
            """));
        function = function with { Body = new PgRoutineBody.StatementBody(body, new Identifier("plpgsql")) };
        if (tableFirst)
        {
            builder.ProcessStatements(ParseStatements("CREATE TABLE app.items (id INT)"), GetSchema(), 0);
        }
        builder.ProcessStatements([function], GetSchema(), 1);
        if (!tableFirst)
        {
            builder.ProcessStatements(ParseStatements("CREATE TABLE app.items (id INT)"), GetSchema(), 0);
        }

        PgStoredFunction resolved = Assert.Single(builder.ToDefinition().Functions).Value;
        var sourceBody = Assert.IsType<BeginEnd>(Assert.IsType<PgRoutineBody.StatementBody>(function.Body).Body);
        var resolvedBody = Assert.IsType<BeginEnd>(Assert.IsType<PgRoutineBody.StatementBody>(resolved.Body).Body);
        Assert.All(sourceBody.PgOptions!.Declarations!.OfType<SubVariableDeclaration>(),
            variable => Assert.Null(variable.PgResolvedDataType));
        SubVariableDeclaration[] declarations = [.. resolvedBody.PgOptions!.Declarations!.OfType<SubVariableDeclaration>()];
        Assert.Collection(declarations,
            variable => Assert.IsType<DataType.Int>(variable.PgResolvedDataType),
            variable => Assert.IsType<DataType.Int>(variable.PgResolvedDataType),
            variable => Assert.IsType<DataType.Int>(variable.PgResolvedDataType),
            variable => Assert.IsType<DataType.Int>(variable.PgResolvedDataType),
            variable =>
            {
                var type = Assert.IsType<PgDataType.Custom>(variable.PgResolvedDataType);
                Assert.Equal("app", type.Name.Schema.Name);
                Assert.Equal("items", type.Name.Name);
            });
        PgCursorParameter[] cursorParameters = [.. Assert.Single(resolvedBody.PgOptions!.Declarations!.OfType<SubCursorDeclaration>()).Parameters!];
        Assert.Collection(cursorParameters,
            parameter => Assert.IsType<DataType.Int>(parameter.PgResolvedDataType),
            parameter => Assert.IsType<DataType.Int>(parameter.PgResolvedDataType));

        var inner = Assert.Single(resolvedBody.Statements.OfType<LabeledStatement.Pg>());
        var innerBlock = Assert.IsType<BeginEnd>(inner.SubStatement);
        Assert.Collection(innerBlock.PgOptions!.Declarations!.OfType<SubVariableDeclaration>(),
            variable => Assert.IsType<DataType.Text>(variable.PgResolvedDataType),
            variable => Assert.IsType<DataType.Text>(variable.PgResolvedDataType),
            variable => Assert.IsType<DataType.Text>(variable.PgResolvedDataType));
    }

    [Fact]
    public void ToDefinition_BindsAnchoredDeclarationsInsideProceduralLoops()
    {
        const string nested = "DECLARE copied index_value%TYPE; BEGIN NULL; END";
        var builder = CreateBuilder();
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION anchored(TEXT) RETURNS INT LANGUAGE plpgsql AS 'opaque'"));
        var body = Assert.IsType<BeginEnd>(ParseStatement($"""
            DECLARE index_value $1%TYPE; c CURSOR FOR SELECT 1;
            BEGIN
                <<counting>>
                FOR index_value IN 1 .. 2 LOOP
                    DECLARE copied counting.index_value%TYPE; BEGIN NULL; END;
                END LOOP counting;
                LOOP {nested}; END LOOP;
                WHILE FALSE LOOP {nested}; END LOOP;
                FOREACH index_value IN ARRAY ARRAY['a'] LOOP {nested}; END LOOP;
                DECLARE copied index_value%TYPE[]; BEGIN NULL; END;
            END
            """));
        builder.ProcessStatements([function with { Body = body }], GetSchema(), 0);

        var resolved = Assert.IsType<BeginEnd>(Assert.Single(builder.ToDefinition().Functions.Values).Body);

        Assert.Collection(resolved.Statements.NonInert(),
            statement => Assert.IsType<DataType.Int>(GetNestedDeclarationType(Assert.Single(
                Assert.IsType<PgFor>(Assert.IsType<LabeledStatement.Pg>(statement).SubStatement).Statements.NonInert()))),
            statement => Assert.IsType<DataType.Text>(GetNestedDeclarationType(Assert.Single(Assert.IsType<Loop>(statement).Statements.NonInert()))),
            statement => Assert.IsType<DataType.Text>(GetNestedDeclarationType(Assert.Single(Assert.IsType<While.Pg>(statement).Statements.NonInert()))),
            statement => Assert.IsType<DataType.Text>(GetNestedDeclarationType(Assert.Single(Assert.IsType<PgForeach>(statement).Statements.NonInert()))),
            statement => Assert.IsType<DataType.Text>(Assert.IsType<PgDataType.Array>(GetNestedDeclarationType(statement)).ElementType));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToDefinition_BindsAnchoredDeclarationsInsideConditionalBranchesAndHandlers(bool includeElse)
    {
        const string nested = "DECLARE copied outer_value%TYPE; BEGIN NULL; END";
        string elsif = includeElse ? $"ELSIF FALSE THEN {nested};" : "";
        string otherwise = includeElse ? $"ELSE {nested};" : "";
        var builder = CreateBuilder();
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION anchored() RETURNS INT LANGUAGE plpgsql AS 'opaque'"));
        var body = Assert.IsType<BeginEnd>(ParseStatement($"""
            DECLARE outer_value INT;
            BEGIN
                IF TRUE THEN {nested}; {elsif} {otherwise} END IF;
                CASE outer_value WHEN 1 THEN {nested}; {otherwise} END CASE;
                CASE WHEN TRUE THEN {nested}; {otherwise} END CASE;
            EXCEPTION WHEN OTHERS THEN {nested};
            END
            """));
        builder.ProcessStatements([function with { Body = body }], GetSchema(), 0);

        var resolved = Assert.IsType<BeginEnd>(Assert.Single(builder.ToDefinition().Functions.Values).Body);
        Statement[] statements = [.. resolved.Statements.NonInert()];
        var conditional = Assert.IsType<If.My>(statements[0]);
        var simple = Assert.IsType<SimpleCase>(statements[1]);
        var searched = Assert.IsType<SearchedCase>(statements[2]);
        Statement[] nestedBlocks =
        [
            Assert.Single(conditional.Statements.NonInert()),
            Assert.Single(Assert.Single(simple.Cases).Statements.NonInert()),
            Assert.Single(Assert.Single(searched.Cases).Statements.NonInert()),
            Assert.Single(Assert.Single(resolved.PgOptions!.Handlers!).Statements.NonInert())
        ];
        Assert.All(nestedBlocks, statement => Assert.IsType<DataType.Int>(GetNestedDeclarationType(statement)));
        if (includeElse)
        {
            Assert.IsType<DataType.Int>(GetNestedDeclarationType(Assert.Single(Assert.Single(conditional.ElseIfs!).Statements.NonInert())));
            Assert.IsType<DataType.Int>(GetNestedDeclarationType(Assert.Single(conditional.ElseStatements!.NonInert())));
            Assert.IsType<DataType.Int>(GetNestedDeclarationType(Assert.Single(simple.ElseStatements!.NonInert())));
            Assert.IsType<DataType.Int>(GetNestedDeclarationType(Assert.Single(searched.ElseStatements!.NonInert())));
        }
    }

    [Theory]
    [InlineData("anyelement")]
    [InlineData("SETOF anyelement")]
    public void ToDefinition_BindsZeroParameterTypeOnlyForPolymorphicReturns(string returnType)
    {
        var builder = CreateBuilder();
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            $"CREATE FUNCTION anchored(p anyelement) RETURNS {returnType} LANGUAGE plpgsql AS 'opaque'"));
        var body = Assert.IsType<BeginEnd>(ParseStatement("DECLARE result $0%TYPE; BEGIN NULL; END"));
        function = function with { Body = new PgRoutineBody.StatementBody(body, new Identifier("plpgsql")) };
        builder.ProcessStatements([function], GetSchema(), 0);

        PgStoredFunction resolved = Assert.Single(builder.ToDefinition().Functions).Value;
        var resolvedBody = Assert.IsType<BeginEnd>(Assert.IsType<PgRoutineBody.StatementBody>(resolved.Body).Body);
        var result = Assert.Single(resolvedBody.PgOptions!.Declarations!.OfType<SubVariableDeclaration>());

        Assert.Equal(PgPseudoType.AnyElement, Assert.IsType<PgDataType.PseudoType>(result.PgResolvedDataType).Type);
    }

    [Fact]
    public void ToDefinition_RejectsDuplicateProceduralLocalsWithSource()
    {
        var builder = CreateBuilder();
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION anchored() RETURNS INT LANGUAGE plpgsql AS 'opaque'"));
        const string bodySql = "DECLARE value INT; VALUE INT; BEGIN NULL; END";
        var body = Assert.IsType<BeginEnd>(ParseStatement(bodySql, sourceId: 271));
        builder.ProcessStatements([function with { Body = body }], GetSchema(), 0);

        var error = Assert.Throws<SqlSyntaxException.DuplicateProceduralName>(builder.ToDefinition);

        int start = bodySql.IndexOf("VALUE", StringComparison.Ordinal);
        Assert.Equal(new SourceRef(271, start, start + "VALUE".Length), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("p INT", "INT", "$0")]
    [InlineData("p INT", "INT", "$2")]
    [InlineData("p anyelement, OUT result anyelement", "anyelement", "$0")]
    [InlineData("INOUT p anyelement", "anyelement", "$0")]
    public void ToDefinition_ReportsUnboundPositionalTypeReferences(string parameters, string returnType, string parameter)
    {
        var builder = CreateBuilder();
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            $"CREATE FUNCTION anchored({parameters}) RETURNS {returnType} LANGUAGE plpgsql AS 'opaque'"));
        string bodySql = $"DECLARE result {parameter}%TYPE; BEGIN NULL; END";
        var body = Assert.IsType<BeginEnd>(ParseStatement(bodySql, sourceId: 271));
        function = function with { Body = new PgRoutineBody.StatementBody(body, new Identifier("plpgsql")) };
        builder.ProcessStatements([function], GetSchema(), 0);

        var exception = Assert.Throws<SqlSyntaxException.TypeOfParameterNotFound>(builder.ToDefinition);

        Assert.Contains(parameter, exception.Message, StringComparison.Ordinal);
        int start = bodySql.IndexOf(parameter, StringComparison.Ordinal);
        Assert.Equal(new SourceRef(271, start, start + parameter.Length), exception.ObjectSourceRef);
    }

    [Fact]
    public void ToDefinition_ReportsUnboundSourcelessPositionalTypeReferenceAtRoutine()
    {
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION anchored(p INT) RETURNS INT LANGUAGE plpgsql AS 'opaque'"));
        var body = Assert.IsType<BeginEnd>(ParseStatement("DECLARE result $2%TYPE; BEGIN NULL; END", sourceId: 271));
        SqlValueList<Statement> declarations = body.PgOptions!.Declarations!;
        var declaration = Assert.Single(declarations.OfType<SubVariableDeclaration>());
        var anchor = Assert.IsType<DataTypeReference.PgParameterTypeOf>(declaration.DataType);
        SubVariableDeclaration sourceless = declaration with
        {
            DataType = anchor with { Parameter = anchor.Parameter with { Source = null } }
        };
        body = body with
        {
            PgOptions = body.PgOptions with
            {
                Declarations = [.. declarations.Select(statement => ReferenceEquals(statement, declaration) ? sourceless : statement)]
            }
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([function with { Body = body }], GetSchema(), 31);

        var exception = Assert.Throws<SqlSyntaxException.TypeOfParameterNotFound>(builder.ToDefinition);

        Assert.Equal(new SourceRef(31, function.Meta.Start!.Value, function.Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("missing%TYPE", typeof(SqlSyntaxException.TypeOfVariableNotFound))]
    [InlineData("missing%ROWTYPE", typeof(SqlSyntaxException.TypeOfRelationNotFound))]
    public void ToDefinition_ReportsUnboundDeclarationAnchors(string anchor, Type diagnostic)
    {
        var builder = CreateBuilder();
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION anchored() RETURNS INT LANGUAGE plpgsql AS 'opaque'"));
        const string prefix = "DECLARE copied ";
        var body = Assert.IsType<BeginEnd>(ParseStatement($"{prefix}{anchor}; BEGIN NULL; END", sourceId: 271));
        builder.ProcessStatements([function with { Body = body }], GetSchema(), 0);

        var error = Assert.IsType<SqlSyntaxException>(
            Assert.Throws(diagnostic, () => builder.ToDefinition()), exactMatch: false);

        Assert.Equal(new SourceRef(271, prefix.Length, prefix.Length + "missing".Length), error.ObjectSourceRef);
    }

    [Fact]
    public void ToDefinition_RejectsOverqualifiedProceduralRowTypeAnchor()
    {
        var builder = CreateBuilder();
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION anchored() RETURNS INT LANGUAGE plpgsql AS 'opaque'"));
        const string prefix = "DECLARE copied ";
        const string reference = "extra.catalog.app.items";
        var body = Assert.IsType<BeginEnd>(ParseStatement($"{prefix}{reference}%ROWTYPE; BEGIN NULL; END", sourceId: 271));
        builder.ProcessStatements([function with { Body = body }], GetSchema(), 0);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.ToDefinition());

        Assert.Equal(new SourceRef(271, prefix.Length, prefix.Length + reference.Length), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData(true, typeof(SqlSyntaxException.UnsupportedDialectClause))]
    [InlineData(false, typeof(SqlSyntaxException.TypeOfVariableNotFound))]
    public void ToDefinition_UsesRoutineSourceForInvalidDeclarationAnchorsWithoutSpans(bool rowType, Type diagnostic)
    {
        var builder = CreateBuilder();
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION anchored() RETURNS INT LANGUAGE plpgsql AS 'opaque'"));
        var body = Assert.IsType<BeginEnd>(ParseStatement("DECLARE copied INT; BEGIN NULL; END"));
        var declaration = Assert.Single(body.PgOptions!.Declarations!.OfType<SubVariableDeclaration>());
        DataTypeReference reference = rowType
            ? new DataTypeReference.PgRowTypeOf(new ObjectName([]))
            : new DataTypeReference.PgTypeOf(new ObjectName(new Identifier("missing")));
        body = body with { PgOptions = body.PgOptions with { Declarations = [declaration with { DataType = reference }] } };
        builder.ProcessStatements([function with { Body = body }], GetSchema(), 271);

        var error = Assert.IsType<SqlSyntaxException>(
            Assert.Throws(diagnostic, () => builder.ToDefinition()), exactMatch: false);

        Assert.Equal(271, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("OUT result INT", "INT", false)]
    [InlineData("OUT result INT", "SETOF INT", true)]
    [InlineData("INOUT result INT", "SETOF INT", true)]
    [InlineData("OUT first INT, OUT second TEXT", "RECORD", false)]
    [InlineData("OUT first INT, OUT second TEXT", "SETOF RECORD", true)]
    [InlineData("OUT result CHAR(8)", "BPCHAR", false)]
    [InlineData("INOUT result VARCHAR(8)[2][3]", "SETOF VARCHAR(20)[]", true)]
    [InlineData("value INT DEFAULT 1, OUT result INT", "INT", false)]
    public void ToDefinition_OutputParametersMatchScalarAndSetReturns(string parameters, string returnType, bool isSet)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION f({parameters})
                RETURNS {returnType} LANGUAGE plpgsql AS 'opaque'
            """), GetSchema(), 0);

        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions).Value;

        Assert.Equal(isSet, function.ReturnType is FunctionReturn.SetOf);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 1);
        PgStoredFunction rebuiltFunction = Assert.Single(rebuilt.ToDefinition().Functions).Value;
        Assert.Equal(function.Parameters, rebuiltFunction.Parameters);
        Assert.Equal(function.ReturnType, rebuiltFunction.ReturnType);
    }

    [Theory]
    [InlineData("CREATE FUNCTION f(VARIADIC rest INT[2][3]) RETURNS INT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(VARIADIC rest INT[], OUT result INT) LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE PROCEDURE p(VARIADIC rest INT[]) LANGUAGE plpgsql AS 'opaque'")]
    public void ToDefinition_AcceptsVariadicArrayParameters(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        RoutineParameter parameter = definition.Functions.Count > 0
            ? definition.Functions.Values.Single().Parameters[0]
            : definition.Procedures.Values.Single().Parameters[0];

        var variadic = Assert.IsType<RoutineParameter.Postgres>(parameter);
        Assert.Equal(RoutineParameterDirection.Variadic, variadic.Direction);
        Assert.Equal(new PgDataType.Array(new DataType.Int()), variadic.DataType);
        Assert.IsType<DataType.Int>(variadic.VariadicElementType);
        ObjectHandle identity = definition.Functions.Count > 0 ? definition.Functions.Keys.Single() : definition.Procedures.Keys.Single();
        Assert.Equal("INT[]", Assert.Single(identity.Parameters!));
    }

    [Theory]
    [InlineData("any", "any")]
    [InlineData("anyarray", "anyelement")]
    [InlineData("anycompatiblearray", "anycompatible")]
    public void ToDefinition_VariadicPseudoTypesRoundTrip(string typeName, string elementType)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            $"CREATE FUNCTION f(VARIADIC rest {typeName}) RETURNS INT LANGUAGE c AS 'opaque'"), GetSchema(), 0);

        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions).Value;
        RoutineParameter.Postgres parameter = Assert.Single(function.Parameters);
        Assert.Equal(RoutineParameterDirection.Variadic, parameter.Direction);
        Assert.Equal(PgPseudoType.Parse(typeName), Assert.IsType<PgDataType.PseudoType>(parameter.DataType).Type);
        Assert.Equal(PgPseudoType.Parse(elementType), Assert.IsType<PgDataType.PseudoType>(parameter.VariadicElementType).Type);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 1);

        Assert.Equal(function.Parameters, Assert.Single(rebuilt.ToDefinition().Functions).Value.Parameters);
    }

    [Fact]
    public void ToDefinition_PreservesDomainAsVariadicElementType()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            """
            CREATE DOMAIN label AS VARCHAR(12);
            CREATE FUNCTION f(VARIADIC labels label[])
                RETURNS INT LANGUAGE plpgsql AS 'opaque'
            """), GetSchema(), 0);

        RoutineParameter.Postgres parameter = Assert.Single(Assert.Single(builder.ToDefinition().Functions).Value.Parameters);

        var element = Assert.IsType<PgDataType.Custom>(parameter.VariadicElementType);
        Assert.Equal("label", element.Name.Name);
        Assert.Equal(new PgDataType.Array(element), parameter.DataType);
    }

    [Theory]
    [InlineData("CREATE FUNCTION f(OUT result INT) RETURNS TEXT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(OUT result INT) RETURNS RECORD LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(OUT result INT) RETURNS SETOF TEXT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(OUT first INT, OUT second TEXT) RETURNS SETOF INT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(OUT first INT, OUT second TEXT) RETURNS VOID LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(OUT result INT) RETURNS TABLE (result INT) LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(value anyelement, OUT result anyelement) RETURNS anyarray LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(OUT result TIME(3)) RETURNS TIME WITH TIME ZONE LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f() LANGUAGE plpgsql AS 'opaque'")]
    public void ToDefinition_RejectsMissingOrConflictingOutputReturnTypes(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        Assert.ThrowsAny<SqlSyntaxException>(builder.ToDefinition);
    }

    [Theory]
    [InlineData("CREATE FUNCTION f(OUT result INT DEFAULT 1) RETURNS INT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(IN first INT DEFAULT 1, IN second INT) RETURNS INT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(VARIADIC first INT[], VARIADIC second INT[]) RETURNS INT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(VARIADIC first INT[], IN second INT) RETURNS INT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(VARIADIC rest INT) RETURNS INT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE PROCEDURE p(VARIADIC rest TEXT) LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(VARIADIC rest anyelement) RETURNS INT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(VARIADIC rest anynonarray) RETURNS INT LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE DOMAIN numbers AS INT[]; CREATE FUNCTION f(VARIADIC rest numbers) RETURNS INT LANGUAGE plpgsql AS 'opaque'")]
    public void ToDefinition_RejectsInvalidOutputAndDefaultParameterCombinations(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        Assert.ThrowsAny<SqlSyntaxException>(builder.ToDefinition);
    }

    [Theory]
    [InlineData("VARIADIC rest INT[]", "procedure OUT parameters after VARIADIC")]
    [InlineData("value INT DEFAULT 1", "procedure OUT parameters after a parameter with a default")]
    public void ToDefinition_RejectsProcedureOutputAfterVariadicOrDefault(string input, string diagnostic)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE PROCEDURE p({input}, OUT result INT) LANGUAGE plpgsql AS 'opaque'"), GetSchema(), 3);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialect>(builder.ToDefinition);
        Assert.Equal(diagnostic, error.Contents);
        Assert.Equal(3, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("INT", "(01)", "1", true)]
    [InlineData("TEXT", "$literal$it's$literal$", "'it''s'", true)]
    [InlineData("INT", "(1)", "2", false)]
    [InlineData("TEXT", "'abcdef'::VARCHAR(3)", "'abcdef'", false)]
    [InlineData("NUMERIC", "1.00", "1.0", false)]
    public void ToDefinition_ComparesNormalizedDefaultsButEmitsOriginalExpression(string type, string first, string second, bool equivalent)
    {
        string Declaration(string expression)
        {
            return $"CREATE FUNCTION f(value {type} DEFAULT {expression}) RETURNS INT LANGUAGE plpgsql AS 'opaque'";
        }

        PgStoredFunction Build(string sql)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);
            return Assert.Single(builder.ToDefinition().Functions).Value;
        }

        PgStoredFunction original = Build(Declaration(first));
        PgStoredFunction comparison = Build(Declaration(second));
        RoutineParameter.Postgres parameter = Assert.Single(original.Parameters);
        RoutineParameter.Postgres other = Assert.Single(comparison.Parameters);
        string emitted = original.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();

        Assert.Equal(equivalent, parameter.Equals(other));
        if (equivalent)
        {
            Assert.Equal(parameter.GetHashCode(), other.GetHashCode());
        }
        Assert.NotEqual(parameter.DefaultExpression, other.DefaultExpression);
        PgStoredFunction rebuilt = Build(emitted);
        Assert.Equal(parameter.DefaultExpression, Assert.Single(rebuilt.Parameters).DefaultExpression);
        Assert.Equal(original.Parameters, rebuilt.Parameters);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ToDefinition_ResolvesDirectedParameterDefaults(bool useExplicitDirection, bool useExpressionDefault)
    {
        var parsed = Assert.IsType<CreateFunction>(Assert.Single(ParseStatements("CREATE FUNCTION f(value INT) RETURNS INT RETURN 1")));
        StatementRoutineParameter original = Assert.Single(parsed.Parameters);
        var expression = new LiteralValue(new Value.Number("1", false));
        ParameterDefault parameterDefault = useExpressionDefault
            ? new ParameterDefault.ExpressionDefault(expression, true)
            : new ParameterDefault.ValueDefault(expression.Value, true);
        CreateFunction statement = parsed with
        {
            Parameters = [new StatementRoutineParameter.Directed(original.Name!, original.DataType,
                useExplicitDirection ? RoutineParameterDirection.In : null, parameterDefault)]
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 0);

        var parameter = Assert.IsType<RoutineParameter.Postgres>(Assert.Single(Assert.Single(builder.ToDefinition().Functions).Value.Parameters));

        Assert.Equal(RoutineParameterDirection.In, parameter.Direction);
        Assert.Equal("value", parameter.Name!.Name);
        Assert.Equal(expression, parameter.DefaultExpression);
    }

    [Fact]
    public void ToDefinition_UsesInParametersWhenNoDefaultDirectionIsConfigured()
    {
        PgConfig config = PgTestConfig.GetTestConfig();
        config = config with
        {
            AttributeDefaults = config.AttributeDefaults with
            {
                FunctionParameterDirection = null,
                ProcedureParameterDirection = null
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION f(value INT) RETURNS INT RETURN value;
            CREATE PROCEDURE p(value INT) LANGUAGE sql AS 'opaque'
            """), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(RoutineParameterDirection.In, Assert.Single(Assert.Single(definition.Functions).Value.Parameters).Direction);
        Assert.Equal(RoutineParameterDirection.In, Assert.Single(Assert.Single(definition.Procedures).Value.Parameters).Direction);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToDefinition_RejectsSqlServerParameterShapes(bool useGeneralParameter)
    {
        var parsed = Assert.IsType<CreateFunction>(Assert.Single(ParseStatements("CREATE FUNCTION f(value INT) RETURNS INT RETURN 1")));
        StatementRoutineParameter original = Assert.Single(parsed.Parameters);
        StatementRoutineParameter parameter = useGeneralParameter
            ? new StatementRoutineParameter.General(original.Name, original.DataType, null, null, new MsRoutineParameterOptions(ReadOnly: true))
            : new StatementRoutineParameter.Undirected(original.Name!, original.DataType);
        var builder = CreateBuilder();
        builder.ProcessStatements([parsed with { Parameters = [parameter] }], GetSchema(), 0);

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialect>(builder.ToDefinition);

        Assert.Equal("PostgreSQL", exception.Dialect);
        Assert.Contains("SQL Server routine parameter options", exception.Contents);
    }

    [Theory]
    [InlineData("value INT, VALUE INT")]
    [InlineData("\"value\" INT, value INT")]
    public void ToDefinition_RejectsDuplicateNormalizedParameterNames(string parameters)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE FUNCTION f({parameters}) RETURNS INT RETURN 1"), GetSchema(), 0);

        Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(builder.ToDefinition);
    }

    [Theory]
    [InlineData("IN renamed INT[]")]
    [InlineData("VARIADIC value INT[]")]
    public void RoutineParameters_KeepNamesAndModesSignificantOutsideIdentity(string declaration)
    {
        var originalBuilder = CreateBuilder();
        originalBuilder.ProcessStatements(ParseStatements("CREATE FUNCTION f(IN value INT[]) RETURNS INT RETURN 0"), GetSchema(), 0);
        PgStoredFunction original = Assert.Single(originalBuilder.ToDefinition().Functions).Value;
        var changedBuilder = CreateBuilder();
        changedBuilder.ProcessStatements(ParseStatements($"CREATE FUNCTION f({declaration}) RETURNS INT RETURN 0"), GetSchema(), 1);
        PgStoredFunction changed = Assert.Single(changedBuilder.ToDefinition().Functions).Value;

        Assert.Equal(original.Identity, changed.Identity);
        Assert.NotEqual(original.Parameters, changed.Parameters);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Routines_UseCoreContractsAndRoundTripResolvedSignatures(bool includeSchema)
    {
        const string types = "CREATE DOMAIN app.label AS TEXT; CREATE TYPE app.mood AS ENUM ('happy')";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"{types}; CREATE FUNCTION Echo(value app.label) RETURNS app.mood RETURN 'happy'; CREATE PROCEDURE save(IN value app.label) BEGIN ATOMIC SELECT value; END"), GetSchema(), 0);
        PgDefinition original = builder.ToDefinition();
        StoredFunction<RoutineParameter.Postgres> function = Assert.Single(original.Functions).Value;
        StoredProcedure<RoutineParameter.Postgres> procedure = Assert.Single(original.Procedures).Value;

        CreateFunction functionStatement = function.ToCreateStatement(includeSchema, PgTestConfig.GetDifferFormatManager());
        CreateProcedure procedureStatement = procedure.ToCreateStatement(includeSchema, PgTestConfig.GetDifferFormatManager());

        Assert.Equal(includeSchema ? 2 : 1, functionStatement.Name.Values.Count);
        Assert.Equal(includeSchema ? 2 : 1, procedureStatement.Name.Values.Count);
        Assert.Equal(ObjectType.Function, function.ObjectType);
        Assert.Equal(ObjectType.Procedure, procedure.ObjectType);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"{types}; {functionStatement.ToSql()}; {procedureStatement.ToSql()}"), GetSchema(), 1);
        PgDefinition result = rebuilt.ToDefinition();
        StoredFunction<RoutineParameter.Postgres> rebuiltFunction = Assert.Single(result.Functions).Value;
        StoredProcedure<RoutineParameter.Postgres> rebuiltProcedure = Assert.Single(result.Procedures).Value;
        Assert.Equal(function.Name, rebuiltFunction.Name);
        Assert.Equal(function.Parameters, rebuiltFunction.Parameters);
        Assert.Equal(function.ReturnType, rebuiltFunction.ReturnType);
        Assert.Equal(function.Body.ToSql(), rebuiltFunction.Body.ToSql());
        Assert.Equal(procedure.Name, rebuiltProcedure.Name);
        Assert.Equal(procedure.Parameters, rebuiltProcedure.Parameters);
        Assert.Equal(procedure.Body.ToSql(), rebuiltProcedure.Body.ToSql());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TablesAndCustomTypes_RoundTripThroughCoreStatementContracts(bool includeSchema)
    {
        const string sql = "CREATE TYPE \"Mood\" AS ENUM ('happy', 'it''s fine'); "
            + "CREATE DOMAIN label AS TEXT COLLATE \"C\" DEFAULT 'x' CONSTRAINT required NOT NULL CONSTRAINT valid CHECK (VALUE <> ''); "
            + "CREATE TYPE details AS (name label COLLATE \"C\", mood \"Mood\"); "
            + "CREATE TABLE items (payload details, id INT CONSTRAINT required_id NOT NULL CONSTRAINT default_id DEFAULT 1, note label DEFAULT NULL, calculated INT DEFAULT (1 + 2), nullable TEXT NULL)";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);
        PgDefinition original = builder.ToDefinition();
        PgTable table = Assert.Single(original.Tables).Value;
        CreateTable tableStatement = table.ToCreateStatement(includeSchema, PgTestConfig.GetDifferFormatManager());
        Assert.Equal(ObjectType.Table, table.ObjectType);
        Assert.Equal(includeSchema ? 2 : 1, tableStatement.Name.Values.Count);
        var statements = new List<Statement> { tableStatement };
        foreach (PgCustomType type in original.CustomTypes.Values)
        {
            Statement statement = type.ToCreateStatement(includeSchema, PgTestConfig.GetDifferFormatManager());
            Assert.Equal(ObjectType.Type, type.ObjectType);
            Assert.Equal(includeSchema ? 2 : 1, Assert.IsType<ICreateStatement>(statement, exactMatch: false).Name.Values.Count);
            statements.Add(statement);
        }
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", statements.Select(statement => statement.ToSql()))), GetSchema(), 1);

        PgDefinition result = rebuilt.ToDefinition();

        Assert.Equal(original.Tables, result.Tables);
        Assert.Equal(original.CustomTypes, result.CustomTypes);
        Assert.Equal(table.ToCreateStatement(includeSchema, PgTestConfig.GetDifferFormatManager()).ToSql(), Assert.Single(result.Tables).Value.ToCreateStatement(includeSchema, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Theory]
    [InlineData("CREATE OR REPLACE FUNCTION Echo() RETURNS INT RETURN 1; CREATE OR REPLACE PROCEDURE save() BEGIN ATOMIC SELECT 1; END")]
    [InlineData("CREATE FUNCTION IF NOT EXISTS Echo() RETURNS INT RETURN 1; CREATE PROCEDURE IF NOT EXISTS save() BEGIN ATOMIC SELECT 1; END")]
    public void Routines_DiscardCreationSyntaxAndPreserveCoreRawBodyContract(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);
        PgDefinition definition = builder.ToDefinition();
        PgStoredFunction function = Assert.Single(definition.Functions).Value;
        PgStoredProcedure procedure = Assert.Single(definition.Procedures).Value;

        CreateFunction functionStatement = function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        CreateProcedure procedureStatement = procedure.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());

        Assert.Null(functionStatement.CreateOrLabel);
        Assert.Null(procedureStatement.CreateOrLabel);
        Assert.False(functionStatement.IfNotExists);
        Assert.False(procedureStatement.IfNotExists);
        Assert.False(functionStatement.UseAsBeforeBody);
        Assert.False(procedureStatement.UseAsBeforeBody);
        var plainBuilder = CreateBuilder();
        plainBuilder.ProcessStatements(ParseStatements("CREATE FUNCTION Echo() RETURNS INT RETURN 1; CREATE PROCEDURE save() BEGIN ATOMIC SELECT 1; END"), GetSchema(), 0);
        PgDefinition plain = plainBuilder.ToDefinition();
        Assert.Equal(Assert.Single(plain.Functions).Value.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql(), functionStatement.ToSql());
        Assert.Equal(Assert.Single(plain.Procedures).Value.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql(), procedureStatement.ToSql());
        var functionWithRawBody = function with { RawBodyText = "RETURN 1 /* raw body */" };
        var procedureWithRawBody = procedure with { RawBodyText = "SELECT 1 /* raw body */" };
        Assert.Equal(function, functionWithRawBody);
        Assert.Equal(function.GetHashCode(), functionWithRawBody.GetHashCode());
        Assert.Equal(procedure, procedureWithRawBody);
        Assert.Equal(procedure.GetHashCode(), procedureWithRawBody.GetHashCode());
        Assert.Equal(functionWithRawBody.RawBodyText, functionWithRawBody.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).Meta.RawText);
        Assert.Equal(procedureWithRawBody.RawBodyText, procedureWithRawBody.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).Meta.RawText);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"{functionStatement.ToSql()}; {procedureStatement.ToSql()}"), GetSchema(), 1);
        PgDefinition result = rebuilt.ToDefinition();
        Assert.Equal(functionStatement.ToSql(), Assert.Single(result.Functions).Value.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());
        Assert.Equal(procedureStatement.ToSql(), Assert.Single(result.Procedures).Value.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Theory]
    [InlineData("CREATE FUNCTION echo(value missing) RETURNS TEXT RETURN value")]
    [InlineData("CREATE FUNCTION echo(value TEXT) RETURNS missing RETURN value")]
    [InlineData("CREATE PROCEDURE save(value missing) BEGIN ATOMIC SELECT value; END")]
    [InlineData("CREATE FUNCTION echo(value missing[]) RETURNS TEXT RETURN value")]
    [InlineData("CREATE FUNCTION echo(value TEXT) RETURNS missing[] RETURN value")]
    [InlineData("CREATE PROCEDURE save(value missing[]) BEGIN ATOMIC SELECT value; END")]
    public void ToDefinition_RejectsMissingRoutineSignatureTypes(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        Assert.Throws<SqlSyntaxException.TypeNotFound>(builder.ToDefinition);
    }

    [Theory]
    [InlineData("RETURN 1", "sql")]
    [InlineData("LANGUAGE SQL RETURN 1", "sql")]
    [InlineData("LANGUAGE PLPGSQL AS $$opaque body$$", "plpgsql")]
    [InlineData("AS 'opaque body' LANGUAGE plpgsql", "plpgsql")]
    public void RoutineOptions_AreNormalizedAndPreservedInGeneratedStatements(string tail, string language)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE FUNCTION f() RETURNS INT " + tail), GetSchema(), 0);
        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions).Value;
        Assert.NotNull(function.Options);
        Assert.Equal(language, function.Options.Language.Name);
        CreateFunction generated = function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        Assert.Equal(function.Options.ToStatementOptions(), generated.PgOptionsBeforeBody);
        Assert.NotNull(generated.PgOptionsAfterBody);
        Assert.Empty(generated.PgOptionsAfterBody);
        Assert.Equal(function.Body is RoutineBodyLiteral, generated.UseAsBeforeBody);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(generated.ToSql()), GetSchema(), 0);
        PgStoredFunction roundTrip = Assert.Single(rebuilt.ToDefinition().Functions).Value;
        Assert.Equal(function, roundTrip);
        Assert.Equal(function.GetHashCode(), roundTrip.GetHashCode());
        Assert.NotEqual(function, function with { Options = function.Options with { Language = new Identifier("other") } });
    }

    [Theory]
    [InlineData("AS $$opaque body$$ LANGUAGE plpgsql")]
    [InlineData("LANGUAGE SQL BEGIN ATOMIC SELECT 1; END")]
    public void ProcedureOptions_AndRawTail_ArePreservedWithoutDuplicateHeaders(string tail)
    {
        string sql = "CREATE PROCEDURE p() " + tail;
        var parsed = Assert.IsType<CreateProcedure>(ParseStatement(sql));
        var builder = CreateBuilder();
        builder.ProcessStatements([parsed], GetSchema(), 0);
        PgStoredProcedure procedure = Assert.Single(builder.ToDefinition().Procedures).Value;
        Assert.NotNull(procedure.Options);
        CreateProcedure generated = procedure.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        Assert.Equal(procedure.Options.ToStatementOptions(), generated.PgOptionsBeforeBody);
        Assert.NotNull(generated.PgOptionsAfterBody);
        Assert.Empty(generated.PgOptionsAfterBody);
        Assert.Equal(procedure.Body is RoutineBodyLiteral, generated.UseAsBeforeBody);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(generated.ToSql()), GetSchema(), 0);
        Assert.Equal(procedure, Assert.Single(rebuilt.ToDefinition().Procedures).Value);
        Assert.NotEqual(procedure, procedure with { Options = procedure.Options with { Language = new Identifier("other") } });

        string rawTail = SourceManager.GetText(sql, parsed.RoutineTailMeta)!;
        var withRaw = procedure with { RawBodyText = rawTail };
        string rawSql = withRaw.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql(new WriteOptions { PreferRawText = true });
        Assert.EndsWith(tail, rawSql);
        Assert.Equal(1, rawSql.Split("LANGUAGE", StringSplitOptions.None).Length - 1);
        Assert.Equal(generated.ToSql(), withRaw.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql(new WriteOptions { PreferRawText = false }));
    }

    [Theory]
    [InlineData("LANGUAGE sql AS 'SELECT 1'")]
    [InlineData("AS $$SELECT 1$$ LANGUAGE sql")]
    public void FunctionRawTail_ReplacesOptionsAndBodyTogether(string tail)
    {
        string sql = "CREATE FUNCTION f() RETURNS INT " + tail;
        var parsed = Assert.IsType<CreateFunction>(ParseStatement(sql));
        string rawTail = SourceManager.GetText(sql, parsed.RoutineTailMeta)!;
        parsed.Meta.RawText = rawTail;
        string rawSql = parsed.ToSql(new WriteOptions { PreferRawText = true });
        Assert.EndsWith(tail, rawSql);
        Assert.Equal(1, rawSql.Split("LANGUAGE", StringSplitOptions.None).Length - 1);
        Assert.Equal(parsed, ParseStatement(rawSql));
    }

    [Fact]
    public void ManuallyConstructedRoutine_WithoutOptions_RetainsBodyFallback()
    {
        var parsed = Assert.IsType<CreateProcedure>(ParseStatement("CREATE PROCEDURE p() BEGIN ATOMIC SELECT 1; END"));
        var statement = parsed with
        {
            Body = Assert.IsType<Statement>(ParseStatement("SELECT 1"), exactMatch: false),
            RoutineTailMeta = new MetaData(),
            PgOptionsBeforeBody = null,
            PgOptionsAfterBody = null
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 0);
        PgStoredProcedure procedure = Assert.Single(builder.ToDefinition().Procedures).Value;
        Assert.Null(procedure.Options);
        Assert.Same(statement.Body, procedure.Body);
        CreateProcedure generatedProcedure = procedure.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        Assert.Null(generatedProcedure.PgOptionsBeforeBody);
        Assert.Empty(generatedProcedure.PgOptionsAfterBody!);
        Assert.Same(statement.Body, generatedProcedure.Body);
        Assert.Contains("SELECT 1", generatedProcedure.ToSql());

        var function = Assert.IsType<CreateFunction>(ParseStatement("CREATE FUNCTION f() RETURNS INT RETURN 1")) with
        {
            Body = statement.Body,
            RoutineTailMeta = new MetaData(),
            PgOptionsBeforeBody = null,
            PgOptionsAfterBody = null
        };
        var functionBuilder = CreateBuilder();
        functionBuilder.ProcessStatements([function], GetSchema(), 0);
        PgStoredFunction definition = Assert.Single(functionBuilder.ToDefinition().Functions).Value;
        Assert.Null(definition.Options);
        Assert.Same(function.Body, definition.Body);
        CreateFunction generatedFunction = definition.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        Assert.Null(generatedFunction.PgOptionsBeforeBody);
        Assert.Empty(generatedFunction.PgOptionsAfterBody!);
        Assert.Same(function.Body, generatedFunction.Body);
        Assert.Contains("SELECT 1", generatedFunction.ToSql());

        var context = new ReferencedItemsManager { Filters = ObjectNameFilters.All };
        Assert.Empty(procedure.GetReferencedItems(context));
        Assert.Empty(definition.GetReferencedItems(context));
    }

    [Theory]
    [InlineData("BEGIN NULL; END", true)]
    [InlineData("<<outer>> BEGIN NULL; END", true)]
    [InlineData("<<outer>> LOOP EXIT; END LOOP", false)]
    public void ManuallyConstructedRoutine_QuotesOnlyProceduralBlockBodies(string bodySql, bool quoted)
    {
        var body = Assert.IsType<Statement>(ParseStatement(bodySql), exactMatch: false);
        var function = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION f() RETURNS INT LANGUAGE plpgsql AS 'opaque'")) with
        {
            Body = body
        };

        var procedure = Assert.IsType<CreateProcedure>(ParseStatement(
            "CREATE PROCEDURE p() LANGUAGE plpgsql AS 'opaque'")) with
        {
            Body = body
        };

        var builder = CreateBuilder();
        builder.ProcessStatements([function, procedure], GetSchema(), 0);
        PgDefinition definition = builder.ToDefinition();

        CreateFunction generatedFunction = Assert.Single(definition.Functions).Value.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        CreateProcedure generatedProcedure = Assert.Single(definition.Procedures).Value.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());

        Assert.Equal(body, generatedFunction.Body);
        Assert.Equal(quoted ? true : null, generatedFunction.PgQuoteBody);
        Assert.Equal(quoted, generatedFunction.UseAsBeforeBody);
        Assert.Equal(body, generatedProcedure.Body);
        Assert.Equal(quoted ? true : null, generatedProcedure.PgQuoteBody);
        Assert.Equal(quoted, generatedProcedure.UseAsBeforeBody);
    }

    [Fact]
    public void ManuallyConstructedRoutine_RejectsSqlStandardReturnWithoutExpression()
    {
        var function = Assert.IsType<CreateFunction>(ParseStatement("CREATE FUNCTION f() RETURNS INT RETURN 1"));
        var builder = CreateBuilder();
        builder.ProcessStatements([function with { Body = new Return(null) }], GetSchema(), 17);

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialect>(builder.ToDefinition);

        Assert.Equal("PostgreSQL", exception.Dialect);
        Assert.Contains("RETURN body without an expression", exception.Contents);
        Assert.Equal(17, exception.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("INT", "RETURN 1", "sql", 100f, 0f)]
    [InlineData("INT", "LANGUAGE SQL RETURN 1", "sql", 100f, 0f)]
    [InlineData("INT", "LANGUAGE c AS 'symbol'", "c", 1f, 0f)]
    [InlineData("INT", "LANGUAGE internal AS 'symbol'", "internal", 1f, 0f)]
    [InlineData("INT", "LANGUAGE plpgsql AS $$body$$", "plpgsql", 100f, 0f)]
    [InlineData("SETOF INT", "LANGUAGE sql AS $$body$$", "sql", 100f, 1000f)]
    [InlineData("TABLE(value INT)", "LANGUAGE sql AS $$body$$", "sql", 100f, 1000f)]
    public void FunctionOptions_ResolveEffectiveDefaults(string returnType, string tail, string language, float cost, float rows)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE FUNCTION f() RETURNS {returnType} {tail}"), GetSchema(), 0);
        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions).Value;

        Assert.NotNull(function.Options);
        Assert.Equal(language, function.Options.Language.Name);
        Assert.Equal(PgRoutineVolatility.Volatile, function.Options.Volatility);
        Assert.False(function.Options.Strict);
        Assert.Equal(SecurityContext.Invoker, function.Options.Security);
        Assert.Equal(PgRoutineParallel.Unsafe, function.Options.Parallel);
        Assert.Equal(cost, function.Options.Cost);
        Assert.Equal(rows, function.Options.Rows);
        Assert.Empty(function.Options.Settings);
        Assert.Equal(rows > 0, function.Options.ToStatementOptions().OfType<PgStatementRoutineOption.Rows>().Any());

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 1);
        Assert.Equal(function, Assert.Single(rebuilt.ToDefinition().Functions).Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ManuallyConstructedRoutine_PlacesWrappedBodiesBeforeOptionsOnlyWhenRequested(bool useAsBeforeBody)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION f() RETURNS INT LANGUAGE plpgsql AS 'opaque';
            CREATE PROCEDURE p() LANGUAGE plpgsql AS 'opaque'
            """), GetSchema(), 0);
        PgDefinition definition = builder.ToDefinition();
        var body = new PgRoutineBody.StatementBody(Assert.IsType<Statement>(ParseStatement("BEGIN NULL; END"), exactMatch: false),
            new Identifier("plpgsql"))
        {
            UseAsBeforeBody = useAsBeforeBody
        };

        CreateFunction function = (Assert.Single(definition.Functions).Value with { Body = body }).ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        CreateProcedure procedure = (Assert.Single(definition.Procedures).Value with { Body = body }).ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());

        Assert.Equal(useAsBeforeBody ? true : null, function.PgQuoteBody);
        Assert.Equal(useAsBeforeBody, function.UseAsBeforeBody);
        Assert.Equal(useAsBeforeBody ? true : null, procedure.PgQuoteBody);
        Assert.Equal(useAsBeforeBody, procedure.UseAsBeforeBody);

        var literal = new PgRoutineBody.Literal("'opaque'", new Identifier("plpgsql")) { UseAsBeforeBody = useAsBeforeBody };
        CreateFunction literalFunction = (Assert.Single(definition.Functions).Value with { Body = literal }).ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        CreateProcedure literalProcedure = (Assert.Single(definition.Procedures).Value with { Body = literal }).ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());

        Assert.Null(literalFunction.PgQuoteBody);
        Assert.Equal(useAsBeforeBody, literalFunction.UseAsBeforeBody);
        Assert.Null(literalProcedure.PgQuoteBody);
        Assert.Equal(useAsBeforeBody, literalProcedure.UseAsBeforeBody);
    }

    [Theory]
    [InlineData("LANGUAGE sql IMMUTABLE STRICT LEAKPROOF SECURITY DEFINER PARALLEL SAFE COST 2.5 ROWS 7 SET app.mode TO 'x'", "")]
    [InlineData("IMMUTABLE RETURNS NULL ON NULL INPUT EXTERNAL SECURITY DEFINER", "LANGUAGE sql LEAKPROOF PARALLEL SAFE COST 2.500 ROWS 7.0 SET app.mode = 'x'")]
    public void FunctionOptions_DiscardEquivalentSyntaxAndNormalizeEstimates(string before, string after)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE FUNCTION f() RETURNS SETOF INT {before} AS $$body$$ {after}"), GetSchema(), 0);
        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions).Value;
        Assert.NotNull(function.Options);
        Assert.Equal(PgRoutineVolatility.Immutable, function.Options.Volatility);
        Assert.True(function.Options.Strict);
        Assert.True(function.Options.Leakproof);
        Assert.Equal(SecurityContext.Definer, function.Options.Security);
        Assert.Equal(PgRoutineParallel.Safe, function.Options.Parallel);
        Assert.Equal(2.5f, function.Options.Cost);
        Assert.Equal(7f, function.Options.Rows);
        Assert.IsType<PgRoutineSetting.ToValues>(Assert.Single(function.Options.Settings));

        var plainBuilder = CreateBuilder();
        plainBuilder.ProcessStatements(ParseStatements("CREATE FUNCTION f() RETURNS SETOF INT LANGUAGE sql IMMUTABLE STRICT LEAKPROOF SECURITY DEFINER PARALLEL SAFE COST 2.5 ROWS 7 SET app.mode TO 'x' AS $$body$$"), GetSchema(), 0);
        Assert.Equal(Assert.Single(plainBuilder.ToDefinition().Functions).Value, function);
        string sql = function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();
        Assert.DoesNotContain("EXTERNAL", sql);
        Assert.Contains("SET app.mode TO 'x'", sql);
        Assert.DoesNotContain("RETURNS NULL ON NULL INPUT", sql);
    }

    [Theory]
    [InlineData("BEGIN ATOMIC SELECT 1; END")]
    [InlineData("LANGUAGE sql SECURITY INVOKER BEGIN ATOMIC SELECT 1; END")]
    public void ProcedureOptions_HaveOnlyEffectiveCommonAttributes(string tail)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE PROCEDURE p() " + tail), GetSchema(), 0);
        PgStoredProcedure procedure = Assert.Single(builder.ToDefinition().Procedures).Value;

        Assert.NotNull(procedure.Options);
        Assert.Equal(SecurityContext.Invoker, procedure.Options.Security);
        Assert.Empty(procedure.Options.Settings);
        Assert.Collection(procedure.Options.ToStatementOptions(),
            option => Assert.IsType<PgStatementRoutineOption.Language>(option),
            option => Assert.IsType<PgStatementRoutineOption.Security>(option));
    }

    [Fact]
    public void ProcedureOptions_RejectFunctionOnlyOptionsOnSuppliedAsts()
    {
        var statement = Assert.IsType<CreateProcedure>(ParseStatement("CREATE PROCEDURE p() LANGUAGE sql AS 'opaque'"));
        var builder = CreateBuilder();
        builder.ProcessStatements([statement with
        {
            PgOptionsAfterBody = [new PgStatementRoutineOption.Cost(new Value.Number("2", false))]
        }], GetSchema(), 7);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);

        Assert.Contains("procedure option", error.Message);
        Assert.Equal(7, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void ProcedureSettings_NormalizeDelimiterAndRoundTripThroughEmission()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            "CREATE PROCEDURE p() LANGUAGE sql SET app.mode = 'x' AS $$body$$ SET app.limit TO 2"), GetSchema(), 0);
        PgStoredProcedure procedure = Assert.Single(builder.ToDefinition().Procedures).Value;
        Assert.NotNull(procedure.Options);
        Assert.Collection(procedure.Options.Settings,
            setting => Assert.Equal("SET app.mode TO 'x'", setting.ToSql()),
            setting => Assert.Equal("SET app.limit TO 2", setting.ToSql()));

        string sql = procedure.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();

        Assert.Contains("SET app.mode TO 'x' SET app.limit TO 2", sql);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(sql), GetSchema(), 1);
        Assert.Equal(procedure, Assert.Single(rebuilt.ToDefinition().Procedures).Value);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void RoutineSettings_RejectFromCurrentDuringDefinitionConstruction(bool function, bool beforeBody)
    {
        string header = function ? "CREATE FUNCTION f() RETURNS INT" : "CREATE PROCEDURE p()";
        string tail = beforeBody ? "SET app.mode FROM CURRENT AS $$body$$" : "AS $$body$$ SET app.mode FROM CURRENT";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"{header} LANGUAGE sql {tail}"), GetSchema(), 7);

        var error = Assert.Throws<DefinitionException.RoutineSettingFromCurrent>(builder.ToDefinition);
        Assert.NotNull(error.ObjectSourceRef);
        Assert.Equal(7, error.ObjectSourceRef.Value.SourceId);
        Assert.Contains("app.mode", error.Message);
        Assert.Contains(function ? "f" : "p", error.Message);
    }

    [Fact]
    public void NullHandlingClause_DoesNotBecomeAnExplicitReturnType()
    {
        var statement = Assert.IsType<CreateFunction>(ParseStatement(
            "CREATE FUNCTION f(OUT value INT) RETURNS NULL ON NULL INPUT LANGUAGE sql AS $$body$$"));
        Assert.Null(statement.ReturnType);
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 0);
        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions).Value;

        var returnType = Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType);
        Assert.IsType<DataType.Int>(returnType.DataType);
        Assert.NotNull(function.Options);
        Assert.True(function.Options.Strict);
        Assert.Equal(0f, function.Options.Rows);
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("NaN", false)]
    [InlineData("Infinity", false)]
    [InlineData("not-a-number", false)]
    [InlineData("1e40", false)]
    [InlineData("1e-50", false)]
    [InlineData("0", true)]
    [InlineData("-1", true)]
    [InlineData("NaN", true)]
    [InlineData("1e40", true)]
    public void RoutineEstimates_RejectInvalidManualNumericValues(string value, bool rows)
    {
        var statement = Assert.IsType<CreateFunction>(ParseStatement("CREATE FUNCTION f() RETURNS SETOF INT RETURN 1"));
        var number = new Value.Number(value, false);
        PgStatementRoutineOption option = rows
            ? new PgStatementRoutineOption.Rows(number)
            : new PgStatementRoutineOption.Cost(number);
        statement = statement with { PgOptionsBeforeBody = [option] };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 0);

        Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
    }

    [Fact]
    public void RoutineOptions_RejectInapplicableManualAstOptions()
    {
        var scalar = Assert.IsType<CreateFunction>(ParseStatement("CREATE FUNCTION f() RETURNS INT RETURN 1")) with
        {
            PgOptionsBeforeBody = [new PgStatementRoutineOption.Rows(new Value.Number("1", false))]
        };
        var scalarBuilder = CreateBuilder();
        scalarBuilder.ProcessStatements([scalar], GetSchema(), 0);
        Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(scalarBuilder.ToDefinition);

        PgStatementRoutineOption[] functionOnly =
        [
            new PgStatementRoutineOption.Volatility(PgRoutineVolatility.Stable),
            new PgStatementRoutineOption.NullHandling(PgRoutineNullHandling.Strict),
            new PgStatementRoutineOption.Parallel(PgRoutineParallel.Safe),
            new PgStatementRoutineOption.Cost(new Value.Number("1", false)),
            new PgStatementRoutineOption.Rows(new Value.Number("1", false))
        ];
        var procedure = Assert.IsType<CreateProcedure>(ParseStatement("CREATE PROCEDURE p() BEGIN ATOMIC SELECT 1; END"));
        foreach (PgStatementRoutineOption option in functionOnly)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements([procedure with { PgOptionsAfterBody = [option] }], GetSchema(), 0);
            Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        }
    }

    [Fact]
    public void ToDefinition_PreservesSharedAcyclicDependenciesAndTableRowTypes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (payload details); CREATE TYPE details AS (first label, second label); CREATE DOMAIN label AS mood; CREATE TYPE mood AS ENUM ('happy')"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        Assert.Single(definition.Tables);
        Assert.Equal(3, definition.CustomTypes.Count);
        var table = Assert.Single(definition.Tables).Value;
        Assert.Equal("details", Assert.IsType<PgDataType.Custom>(Assert.Single(table.Columns).DataType).Name.Name);
    }

    [Fact]
    public void ToDefinition_ResolvesTableRowTypes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TYPE wrapper AS (row_value items); CREATE TABLE items (id INT)"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        var composite = Assert.IsType<PgCustomType.Composite>(Assert.Single(definition.CustomTypes).Value);
        Assert.Equal("items", Assert.IsType<PgDataType.Custom>(Assert.Single(composite.Attributes).DataType).Name.Name);
    }

    [Theory]
    [InlineData("CREATE TYPE details AS (Label TEXT, label TEXT)")]
    public void ToDefinition_RejectsDuplicateTypeMembers(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        Assert.ThrowsAny<SqlSyntaxException>(builder.ToDefinition);
    }

    [Theory]
    [InlineData("myattribute", QuoteStyle.None)]
    [InlineData("MyAttribute", QuoteStyle.Ansi)]
    public void ToDefinition_RejectsDuplicateCompositeAttributesInManuallyConstructedStatements(string name, QuoteStyle quoteStyle)
    {
        var builder = CreateBuilder();
        var parsed = Assert.IsType<CreateType.Composite>(ParseStatement("CREATE TYPE details AS (valid TEXT)"));
        var statement = parsed with
        {
            Attributes =
            [
                new CompositeTypeField(new Identifier(name, quoteStyle), new DataType.Text()),
                new CompositeTypeField(new Identifier(name, quoteStyle), new DataType.Int())
            ]
        };
        builder.ProcessStatements([statement], GetSchema(), 0);

        Assert.Throws<SqlSyntaxException.DuplicateColumn>(builder.ToDefinition);
    }

    [Theory]
    [InlineData("happy")]
    [InlineData("")]
    [InlineData("it's fine")]
    public void ToDefinition_RejectsDuplicateEnumLabelsInManuallyConstructedStatements(string label)
    {
        var builder = CreateBuilder();
        var parsed = Assert.IsType<CreateType.Enumerated>(ParseStatement("CREATE TYPE mood AS ENUM ('valid')"));
        var statement = parsed with { Labels = [label, label] };
        builder.ProcessStatements([statement], GetSchema(), 0);

        Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(builder.ToDefinition);
    }

    [Fact]
    public void ToDefinition_PreservesCaseDistinctEnumLabels()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TYPE mood AS ENUM ('happy', 'Happy')"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        var enumerated = Assert.IsType<PgCustomType.Enumerated>(Assert.Single(definition.CustomTypes).Value);
        Assert.Equal(new[] { "happy", "Happy" }, enumerated.Labels);
    }

    [Fact]
    public void ToDefinition_PreservesDistinctQuotedCompositeAttributes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TYPE details AS (\"MyAttribute\" TEXT, myattribute TEXT)"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        var composite = Assert.IsType<PgCustomType.Composite>(Assert.Single(definition.CustomTypes).Value);
        Assert.Equal(new[] { "MyAttribute", "myattribute" }, composite.Attributes.Select(attribute => attribute.Name.Name));
    }

    [Fact]
    public void ToDefinition_PreservesDomainAttributesAndCompositeCollations()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE DOMAIN Label AS TEXT COLLATE \"C\" DEFAULT 'x' CONSTRAINT Required NOT NULL CONSTRAINT \"Valid\" CHECK (VALUE <> ''); CREATE TYPE details AS (Label label COLLATE \"C\")"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        var domain = Assert.IsType<PgCustomType.Domain>(definition.CustomTypes[new ObjectHandle("catalog", "public", "label", PgNameScopes.Type)]);
        Assert.Equal("label", domain.Name.Name);
        Assert.Equal("\"C\"", domain.Collation?.ToSql());
        Assert.Equal("'x'", domain.Default?.ToSql());
        Assert.Equal(2, domain.Constraints.Count);
        var nullability = Assert.IsType<PgDomainConstraint.Nullability>(domain.Constraints[0]);
        Assert.True(nullability.NotNull);
        Assert.Equal("required", nullability.Name?.Name);
        var check = Assert.IsType<PgDomainConstraint.Check>(domain.Constraints[1]);
        Assert.Equal("Valid", check.Name?.Name);
        Assert.IsType<DomainValue>(Assert.IsType<Core.Expressions.BinaryOperator>(check.Expression).Left);
        var composite = Assert.IsType<PgCustomType.Composite>(definition.CustomTypes[new ObjectHandle("catalog", "public", "details", PgNameScopes.Type)]);
        PgCompositeTypeField field = Assert.Single(composite.Attributes);
        Assert.Equal("label", field.Name.Name);
        Assert.Equal(domain.Name, Assert.IsType<PgDataType.Custom>(field.DataType).Name);
        Assert.Equal("\"C\"", field.Collation?.ToSql());
    }

    [Fact]
    public void ToDefinition_ResolvesQuotedAndFoldedDeclarationsToDifferentTypes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (first mood, second \"Mood\"); CREATE TYPE Mood AS ENUM ('a'); CREATE TYPE \"Mood\" AS ENUM ('b')"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        var table = Assert.Single(definition.Tables).Value;
        Assert.Equal("mood", Assert.IsType<PgDataType.Custom>(table.Columns[0].DataType).Name.Name);
        Assert.Equal("Mood", Assert.IsType<PgDataType.Custom>(table.Columns[1].DataType).Name.Name);
    }

    [Fact]
    public void ToDefinition_HandlesLongAcyclicTypeChains()
    {
        const int length = 1024;
        string sql = string.Join("; ", Enumerable.Range(0, length).Select(index =>
            $"CREATE DOMAIN type_{index} AS {(index == length - 1 ? "TEXT" : $"type_{index + 1}")}"));
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(length, definition.CustomTypes.Count);
    }

    [Fact]
    public void ToDefinition_CycleDiagnosticExcludesAcyclicDependents()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE DOMAIN blocked AS first; CREATE DOMAIN first AS second; CREATE DOMAIN second AS first"), GetSchema(), 0);

        var exception = Assert.Throws<SqlSyntaxException.CyclicTypeDependency>(builder.ToDefinition);

        Assert.DoesNotContain("blocked", exception.Message);
        Assert.Contains("first", exception.Message);
        Assert.Contains("second", exception.Message);
        Assert.DoesNotContain(exception.Cycle, name => name.Name == "blocked");
    }

    [Fact]
    public void ToDefinition_CycleDiagnosticPreservesQuotedIdentityAndSourcedErrorContract()
    {
        const string sql = "CREATE DOMAIN \"Loop\" AS \"Loop\"";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 6);

        var exception = Assert.Throws<SqlSyntaxException.CyclicTypeDependency>(builder.ToDefinition);

        Assert.Equal("Loop", exception.Cycle[0].Name);
        Assert.Equal(QuoteStyle.Ansi, exception.Cycle[0].QuoteStyle);
        Assert.Equal(exception.Cycle[0], exception.Cycle[^1]);
        Assert.Contains("\"Loop\"", exception.Message);
        Assert.Equal(6, exception.ObjectSourceRef?.SourceId);
        Assert.Empty(exception.Data);
    }

    [Theory]
    [InlineData("CREATE DOMAIN label AS TEXT CONSTRAINT duplicate CHECK (VALUE <> '') CONSTRAINT Duplicate CHECK (VALUE <> 'x')")]
    public void ToDefinition_RejectsConflictingDomainConstraints(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        Assert.Throws<ValidationExceptionSet>(builder.ToDefinition);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ToDefinition_RejectsInvalidNullabilityInManuallyConstructedStatements(bool first, bool second)
    {
        var builder = CreateBuilder();
        var parsed = Assert.IsType<CreateDomain>(ParseStatement("CREATE DOMAIN label AS TEXT"));
        var statement = parsed with
        {
            Constraints =
            [
                new StatementDomainConstraint.Nullability(first),
                new StatementDomainConstraint.Nullability(second)
            ]
        };
        builder.ProcessStatements([statement], GetSchema(), 0);

        Assert.Throws<ValidationExceptionSet>(builder.ToDefinition);
    }

    [Fact]
    public void ToDefinition_AllowsRepeatedNullClauses()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE DOMAIN label AS TEXT CONSTRAINT optional NULL NULL CONSTRAINT optional CHECK (VALUE <> '')"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        var domain = Assert.IsType<PgCustomType.Domain>(Assert.Single(definition.CustomTypes).Value);
        Assert.Equal(3, domain.Constraints.Count);
    }

    [Fact]
    public void ProcessStatements_RejectsTemporaryTablesWithoutLosingTheirSemantics()
    {
        var builder = CreateBuilder();

        var exception = Assert.Throws<DefinitionException.TempTable>(() => builder.ProcessStatements(ParseStatements("CREATE TEMP TABLE items (id INT)"), GetSchema(), 0));
        Assert.Contains("Temporary table", exception.Message);
        Assert.NotNull(exception.ObjectSourceRef);
    }

    [Fact]
    public void ProcessStatements_RejectsTableQueriesRatherThanDroppingThem()
    {
        var builder = CreateBuilder();

        Assert.Throws<DefinitionException.CreateTableAsSelect>(() => builder.ProcessStatements(ParseStatements("CREATE TABLE items AS SELECT 1"), GetSchema(), 0));
    }

    [Fact]
    public void Arrays_RoundTripWithoutFlatteningDomainOrElementIdentity()
    {
        const string sql = "CREATE TYPE mood AS ENUM ('happy'); "
            + "CREATE DOMAIN labels AS TEXT[3][4]; CREATE DOMAIN label AS TEXT; "
            + "CREATE TYPE details AS (values label[], moods mood ARRAY[3]); "
            + "CREATE TABLE items (payload details[], first labels, second label[][], numbers INT ARRAY[4] DEFAULT '{1,2}'); "
            + "CREATE FUNCTION echo(values label[]) RETURNS labels[] RETURN values; "
            + "CREATE PROCEDURE save(IN values mood[]) BEGIN ATOMIC SELECT values; END";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        var domain = Assert.IsType<PgCustomType.Domain>(definition.CustomTypes[new ObjectHandle("catalog", "public", "labels", PgNameScopes.Type)]);
        Assert.IsType<DataType.Text>(Assert.IsType<PgDataType.Array>(domain.BaseType).ElementType);
        PgTable table = Assert.Single(definition.Tables).Value;
        Assert.Equal("labels", Assert.IsType<PgDataType.Custom>(table.Columns[1].DataType).Name.Name);
        Assert.Equal("label", Assert.IsType<PgDataType.Custom>(Assert.IsType<PgDataType.Array>(table.Columns[2].DataType).ElementType).Name.Name);
        PgStoredFunction function = Assert.Single(definition.Functions).Value;
        Assert.Equal("labels", Assert.IsType<PgDataType.Custom>(Assert.IsType<PgDataType.Array>(Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType).ElementType).Name.Name);
        var statements = new List<Statement> { table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()), function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()), Assert.Single(definition.Procedures).Value.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()) };
        statements.AddRange(definition.CustomTypes.Values.Select(type => type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager())));
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", statements.Select(statement => statement.ToSql()))), GetSchema(), 1);
        PgDefinition result = rebuilt.ToDefinition();
        Assert.Equal(definition.Tables, result.Tables);
        Assert.Equal(definition.CustomTypes, result.CustomTypes);
        Assert.Equal(function.Parameters, Assert.Single(result.Functions).Value.Parameters);
        Assert.Equal(function.ReturnType, Assert.Single(result.Functions).Value.ReturnType);
        Assert.Equal(Assert.Single(definition.Procedures).Value.Parameters, Assert.Single(result.Procedures).Value.Parameters);
    }

    [Fact]
    public void TableConstraints_ConstructNamedAndColumnLevelForms()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (Id INT CONSTRAINT pk_items PRIMARY KEY, label TEXT CONSTRAINT uq_label UNIQUE, amount INT CONSTRAINT ck_positive CHECK (amount > 0), CONSTRAINT uq_pair UNIQUE (label, amount), CONSTRAINT ck_amount CHECK (amount < 100))"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        PgTable table = Assert.Single(definition.Tables).Value;
        Assert.Equal(2, table.Checks.Count);
        Assert.Equal(2, table.UniqueConstraints.Count);
        Assert.Empty(table.Indexes);
        Assert.IsType<ColumnOption.Nullability.NotNull>(table.Columns[0].Nullability);
        Assert.Equal("id", Assert.Single(table.PrimaryKey!.Columns).Name);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", new[] { table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql() }
            .Concat(table.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager()).Select(statement => statement.ToSql())))), GetSchema(), 1);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT pk_items PRIMARY KEY (missing))")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT uq_missing UNIQUE (missing))")]
    public void TableConstraints_RejectUnknownColumns(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        Assert.Throws<SqlSyntaxException.IndexColumnNotFound>(builder.ToDefinition);
    }

    [Fact]
    public void ForeignKeys_ResolveForwardTablesAndPreserveReferentialActions()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE child (id INT, parent_id INT, CONSTRAINT fk_parent FOREIGN KEY (parent_id) REFERENCES parent(id) ON DELETE CASCADE ON UPDATE RESTRICT); CREATE TABLE parent (id INT CONSTRAINT pk_parent PRIMARY KEY)"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        PgTable child = definition.Tables[new ObjectHandle("catalog", "public", "child")];
        Assert.Empty(child.Checks);
        PgTableConstraint.ForeignKey foreignKey = Assert.Single(child.ForeignKeys.Values);
        Assert.Equal("parent", foreignKey.ReferencedTable.Name);
        Assert.Equal(ReferentialAction.Cascade, foreignKey.OnDelete);
        Assert.Equal(ReferentialAction.Restrict, foreignKey.OnUpdate);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", definition.Tables.Values.Select(table => table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()))), GetSchema(), 1);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Fact]
    public void Indexes_QueueForwardTablesAndEmitPostgresUsingPlacement()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE UNIQUE INDEX uq_parent ON parent USING BTREE (id); CREATE INDEX ix_child ON child (parent_id DESC) WHERE parent_id > 0; CREATE TABLE child (parent_id INT, CONSTRAINT fk_parent FOREIGN KEY (parent_id) REFERENCES parent(id)); CREATE TABLE parent (id INT)"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        PgTable parent = definition.Tables[new ObjectHandle("catalog", "public", "parent")];
        Assert.True(Assert.Single(parent.Indexes.Values).Definition.Unique);
        Assert.Contains("ON \"public\".\"parent\" USING BTREE", Assert.Single(parent.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager())).ToSql());
        var statements = new List<Statement>();
        foreach (PgTable table in definition.Tables.Values)
        {
            statements.AddRange(table.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager()));
            statements.Add(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()));
        }
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", statements.Select(statement => statement.ToSql()))), GetSchema(), 1);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT CONSTRAINT pk_items PRIMARY KEY, CONSTRAINT pk_second PRIMARY KEY (id))")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT key_name UNIQUE (id), CONSTRAINT Key_Name CHECK (id > 0))")]
    [InlineData("CREATE TABLE items (id INT CONSTRAINT same CHECK (id > 0) CONSTRAINT Same CHECK (id < 100))")]
    public void TableConstraints_RejectDuplicateKeysAndConstraintNames(string sql)
    {
        var builder = CreateBuilder();

        Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() => builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0));
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT PRIMARY KEY)")]
    [InlineData("CREATE TABLE items (id INT UNIQUE)")]
    [InlineData("CREATE TABLE items (id INT CHECK (id > 0))")]
    [InlineData("CREATE TABLE items (id INT, PRIMARY KEY (id))")]
    [InlineData("CREATE TABLE items (id INT, UNIQUE (id))")]
    [InlineData("CREATE TABLE items (id INT, FOREIGN KEY (id) REFERENCES items(id))")]
    [InlineData("CREATE TABLE items (id INT, CHECK (id > 0))")]
    [InlineData("CREATE TABLE items (id INT, EXCLUDE (id WITH =))")]
    public void TableConstraints_RequireExplicitNames(string sql)
    {
        var builder = CreateBuilder();
        var statements = ParseStatements(sql);

        var error = Assert.Throws<DefinitionException.TableConstraintNameRequired>(() =>
            builder.ProcessStatements(statements, GetSchema(), 56));

        Assert.Equal(new SourceRef(56, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
        Assert.Contains("items", error.Message);
        Assert.Contains("must be named", error.Message);
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT ck_missing CHECK (missing > 0))")]
    [InlineData("CREATE TABLE items (id INT); CREATE INDEX ix ON items ((missing + 1))")]
    [InlineData("CREATE TABLE items (id INT); CREATE INDEX ix ON items (id) WHERE missing > 0")]
    public void ConstraintAndIndexExpressions_RejectUnknownColumns(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(builder.ToDefinition);
    }

    [Theory]
    [InlineData("CREATE TABLE parent (id INT); CREATE TABLE child (id INT, CONSTRAINT fk_parent FOREIGN KEY (id) REFERENCES parent(id))")]
    [InlineData("CREATE TABLE parent (id INT); CREATE UNIQUE INDEX uq ON parent (id) WHERE id > 0; CREATE TABLE child (id INT, CONSTRAINT fk_parent FOREIGN KEY (id) REFERENCES parent(id))")]
    [InlineData("CREATE TABLE parent (id INT, other INT, CONSTRAINT uq UNIQUE (id, other)); CREATE TABLE child (id INT, CONSTRAINT fk_parent FOREIGN KEY (id) REFERENCES parent(id))")]
    [InlineData("CREATE TABLE parent (id INT, other INT, CONSTRAINT uq UNIQUE (other)); CREATE TABLE child (id INT, CONSTRAINT fk_parent FOREIGN KEY (id) REFERENCES parent(id))")]
    public void ForeignKeys_RejectMissingOrPartialBackingKeys(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        var exception = Assert.Throws<ValidationExceptionSet>(builder.ToDefinition);
        Assert.Contains(exception.Exceptions, error => error is DefinitionException.ForeignKeyNoReferencedBackingIndex);
    }

    [Theory]
    [InlineData("CREATE TABLE parent (id INT CONSTRAINT pk_parent PRIMARY KEY); CREATE TABLE child (id INT, CONSTRAINT fk_parent FOREIGN KEY (id) REFERENCES parent(missing))", typeof(SqlSyntaxException.ForeignKeyReferencedColumnNotFound))]
    [InlineData("CREATE TABLE parent (id INT CONSTRAINT pk_parent PRIMARY KEY); CREATE TABLE child (first INT, second INT, CONSTRAINT fk_parent FOREIGN KEY (first, second) REFERENCES parent(id))", typeof(SqlSyntaxException.ForeignKeyColumnCountMismatch))]
    public void ForeignKeys_ValidateReferencedColumnsAndCounts(string sql, Type expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        var exception = Assert.Throws<ValidationExceptionSet>(builder.ToDefinition);
        Assert.Contains(exception.Exceptions, error => error.GetType() == expected);
    }

    [Fact]
    public void ForeignKeys_RejectMissingReferencedTables()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE child (id INT, CONSTRAINT fk_missing FOREIGN KEY (id) REFERENCES missing(id))"), GetSchema(), 0);

        Assert.Throws<SqlSyntaxException.ForeignKeyReferencedTableNotFound>(builder.ToDefinition);
    }

    [Fact]
    public void ForeignKeys_RejectReferencesToNonTableTypesWithSources()
    {
        var sourceManager = new SourceManager();
        var builder = CreateBuilder(sourceManager);
        var statements = ParseStatements(
            "CREATE DOMAIN parent AS INT; CREATE TABLE child (id INT, CONSTRAINT fk_parent FOREIGN KEY (id) REFERENCES parent(id))");
        builder.ProcessStatements(statements, GetSchema(), 7);

        var errors = Assert.Throws<ValidationExceptionSet>(builder.ToDefinition);
        var error = Assert.IsType<SqlSyntaxException.ForeignKeyReferencedTableNotFound>(Assert.Single(errors.Exceptions));

        Assert.Equal(sourceManager.GetSourceRef(new ObjectHandle("catalog", "public", "child")), error.ObjectSourceRef);
    }

    [Fact]
    public void ForeignKeys_AcceptUniqueTargetsDifferentFromPrimaryKeyColumns()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            "CREATE TABLE parent (id INT CONSTRAINT pk_parent PRIMARY KEY, label TEXT, CONSTRAINT uq_label UNIQUE (label)); "
            + "CREATE TABLE child (label TEXT, CONSTRAINT fk_parent FOREIGN KEY (label) REFERENCES parent(label))"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        PgTableConstraint.ForeignKey foreignKey =
            Assert.Single(definition.Tables[new ObjectHandle("catalog", "public", "child")].ForeignKeys).Value;

        Assert.Equal("label", Assert.Single(foreignKey.ReferencedColumns).Name);
    }

    [Theory]
    [InlineData("PRIMARY KEY (id)")]
    [InlineData("UNIQUE (id)")]
    [InlineData("EXCLUDE (id WITH =)")]
    public void IndexBackedConstraints_RegisterNamedBackingRelationsInTheTableSchema(string constraint)
    {
        var sourceManager = new SourceManager();
        var builder = CreateBuilder(sourceManager);
        builder.ProcessStatements(ParseStatements(
            $"CREATE TABLE app.items (id INT, CONSTRAINT items_key {constraint})"), GetSchema(), 7);

        Assert.Equal(sourceManager.GetSourceRef(new ObjectHandle("catalog", "app", "items")),
            sourceManager.GetSourceRef(new ObjectHandle("catalog", "app", "items_key")));
        Assert.NotNull(sourceManager.GetSourceRef(new ObjectHandle("catalog", "app", "items_key")));
        Assert.Single(builder.ToDefinition().Tables);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Indexes_PreserveExpressionKeysAndQuotedColumns(bool descending)
    {
        var builder = CreateBuilder();
        string direction = descending ? " DESC" : "";
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (\"Label\" TEXT, id INT, CONSTRAINT ck_id CHECK (items.id > 0)); CREATE INDEX ix ON items ((lower(\"Label\")){direction}) WHERE id > 0"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        PgTable table = Assert.Single(definition.Tables).Value;
        var key = Assert.IsType<PgKeyPart.IndexExpression>(Assert.Single(Assert.Single(table.Indexes.Values).Definition.Columns));
        Assert.Equal(descending ? Direction.Descending : null, key.Direction);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"{table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()}; {Assert.Single(table.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager())).ToSql()}"), GetSchema(), 1);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("PRIMARY KEY (id)")]
    [InlineData("UNIQUE (id)")]
    [InlineData("EXCLUDE (id WITH =)")]
    public void IndexNames_PreserveSchemaAndQuotedCaseDistinctions(string constraint)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE public.first (id INT, CONSTRAINT key_name {constraint});
            CREATE TABLE app.second (id INT, CONSTRAINT key_name {constraint});
            CREATE TABLE public.third (id INT, CONSTRAINT "Key_Name" {constraint});
            CREATE TABLE other.fourth (id INT);
            CREATE INDEX key_name ON other.fourth (id);
            CREATE INDEX "KEY_NAME" ON public.first (id)
            """), GetSchema(), 72);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(4, definition.Tables.Count);
        Assert.Equal("key_name", Assert.Single(definition.Tables[new ObjectHandle("catalog", "other", "fourth")].Indexes.Values).Name.Name);
        Assert.Equal("KEY_NAME", Assert.Single(definition.Tables[new ObjectHandle("catalog", "public", "first")].Indexes.Values).Name.Name);
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT); CREATE INDEX ix ON items (id); CREATE INDEX IX ON items (id)")]
    [InlineData("CREATE TABLE items (id INT); CREATE INDEX items ON items (id)")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT ix UNIQUE (id)); CREATE INDEX ix ON items (id)")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT items UNIQUE (id))")]
    [InlineData("CREATE TABLE first (id INT, CONSTRAINT uq UNIQUE (id)); CREATE TABLE second (id INT, CONSTRAINT UQ UNIQUE (id))")]
    [InlineData("CREATE TABLE first (id INT, CONSTRAINT uq UNIQUE (id)); CREATE TABLE second (id INT); CREATE UNIQUE INDEX uq ON second (id)")]
    public void Indexes_RejectRelationNamespaceCollisions(string sql)
    {
        var builder = CreateBuilder();

        Assert.Throws<SqlSyntaxException.DuplicateObject>(() =>
        {
            builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);
            builder.ToDefinition();
        });
    }

    [Theory]
    [InlineData("PRIMARY KEY (id)", false)]
    [InlineData("PRIMARY KEY (id)", true)]
    [InlineData("UNIQUE (id)", false)]
    [InlineData("UNIQUE (id)", true)]
    [InlineData("EXCLUDE (id WITH =)", false)]
    [InlineData("EXCLUDE (id WITH =)", true)]
    public void IndexBackedConstraints_RejectTableNameCollisionsDuringRegistration(string constraint, bool tableFirst)
    {
        var builder = CreateBuilder();
        var table = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE app.key_name (id INT)"));
        var owner = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE app.items (id INT, CONSTRAINT key_name {constraint})"));
        Statement first = tableFirst ? table : owner;
        Statement second = tableFirst ? owner : table;
        builder.ProcessStatements([first], GetSchema(), 70);

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(() =>
            builder.ProcessStatements([second], GetSchema(), 71));

        Assert.Equal(new SourceRef(71, second.Meta.Start!.Value, second.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("PRIMARY KEY (id)", "UNIQUE (id)")]
    [InlineData("UNIQUE (id)", "PRIMARY KEY (id)")]
    [InlineData("PRIMARY KEY (id)", "EXCLUDE (id WITH =)")]
    [InlineData("EXCLUDE (id WITH =)", "PRIMARY KEY (id)")]
    [InlineData("UNIQUE (id)", "EXCLUDE (id WITH =)")]
    [InlineData("EXCLUDE (id WITH =)", "UNIQUE (id)")]
    public void IndexBackedConstraints_RejectCrossTableCollisionsDuringRegistration(string firstConstraint, string secondConstraint)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            $"CREATE TABLE app.first (id INT, CONSTRAINT key_name {firstConstraint})"), GetSchema(), 70);
        var second = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE app.second (id INT, CONSTRAINT Key_Name {secondConstraint})"));

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(() =>
            builder.ProcessStatements([second], GetSchema(), 71));

        Assert.Equal(new SourceRef(71, second.Meta.Start!.Value, second.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT); CREATE INDEX ix ON missing (id)", typeof(SqlSyntaxException.CreateIndexUnknownTable))]
    [InlineData("CREATE TABLE items (id INT); CREATE INDEX ix ON items (missing)", typeof(SqlSyntaxException.IndexColumnNotFound))]
    [InlineData("CREATE TABLE items (id INT); CREATE INDEX ix ON items USING HASH (id DESC)", typeof(SqlSyntaxException.IndexDirectionNotSupported))]
    public void Indexes_RejectInvalidTablesColumnsAndOrdering(string sql, Type expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        Exception exception = Assert.ThrowsAny<SqlSyntaxException>(builder.ToDefinition);
        Assert.Equal(expected, exception.GetType());
    }

    [Fact]
    public void Indexes_SupportBasicHashIndexes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE INDEX ix ON items USING HASH (id)"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        PgTable table = Assert.Single(definition.Tables).Value;
        Assert.Equal((BuiltInIndexMethod)BuiltInIndexMethod.Hash, Assert.Single(table.Indexes.Values).Definition.Method);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"{table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()}; {Assert.Single(table.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager())).ToSql()}"), GetSchema(), 1);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("UNIQUE", "(id)", "USING btree (id ASC NULLS LAST) NULLS DISTINCT WITH (fillfactor = 90, deduplicate_items = on)")]
    [InlineData("", "(id DESC)", "(id DESC NULLS FIRST)")]
    [InlineData("", "USING hash (id)", "USING hash (id) WITH (fillfactor = 75)")]
    [InlineData("", "USING gist (label)", "USING gist (label) WITH (fillfactor = 90, buffering = auto)")]
    [InlineData("", "USING spgist (label)", "USING spgist (label) WITH (fillfactor = 80)")]
    [InlineData("", "USING custom_method (id)", "USING CUSTOM_METHOD (id)")]
    public void Indexes_CompareOmittedAndExplicitDefaultsEqually(string kind, string omitted, string explicitDefaults)
    {
        var left = CreateBuilder();
        var right = CreateBuilder();
        const string table = "CREATE TABLE items (id INT, label BOX)";
        left.ProcessStatements(ParseStatements($"{table}; CREATE {kind} INDEX ix ON items {omitted}"), GetSchema(), 0);
        right.ProcessStatements(ParseStatements($"CREATE {kind} INDEX ix ON items {explicitDefaults}; {table}"), GetSchema(), 1);

        Assert.Equal(left.ToDefinition().Tables, right.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("CREATE UNIQUE INDEX ix ON items ((id + 1) DESC NULLS LAST) INCLUDE (label) NULLS NOT DISTINCT WITH (fillfactor = 80, deduplicate_items = off) TABLESPACE fast WHERE id > 0",
        "DESC NULLS LAST", "NULLS NOT DISTINCT", "TABLESPACE \"fast\"")]
    [InlineData("CREATE INDEX ix ON items (id) WITH (fillfactor = 80) WHERE id > 0",
        "(\"id\")", "FILLFACTOR", "80")]
    [InlineData("CREATE INDEX ix ON items USING gist (label pg_catalog.tsvector_ops (siglen = 32)) WITH (buffering = off)",
        "\"pg_catalog\".\"tsvector_ops\"", "siglen", "BUFFERING")]
    public void Indexes_PreserveNondefaultOptionsAndRoundTrip(string createIndex, string firstOption, string secondOption, string thirdOption)
    {
        const string createTable = "CREATE TABLE items (id INT, label TSVECTOR)";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"{createIndex}; {createTable}"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        PgTable table = Assert.Single(definition.Tables).Value;
        string emitted = Assert.Single(table.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager())).ToSql();
        Assert.Contains(firstOption, emitted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(secondOption, emitted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(thirdOption, emitted, StringComparison.OrdinalIgnoreCase);
        if (createIndex.Contains("WHERE", StringComparison.Ordinal))
        {
            int storagePosition = emitted.IndexOf("WITH (", StringComparison.Ordinal);
            Assert.True(storagePosition >= 0 && storagePosition < emitted.IndexOf("WHERE", StringComparison.Ordinal), emitted);
        }

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"{createTable}; {emitted}"), GetSchema(), 1);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("CREATE INDEX ix ON items (id)", null)]
    [InlineData("CREATE INDEX ix ON ONLY items (id)", "ON ONLY")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id)", null)]
    [InlineData("CREATE UNIQUE INDEX ix ON ONLY items (id)", "ON ONLY")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id) NULLS NOT DISTINCT", "NULLS NOT DISTINCT")]
    public void Indexes_OmitUnsetTablespacesWhenEmittingPostgresClauses(string createIndex, string? clause)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT); {createIndex}"), GetSchema(), 0);
        PgTable table = Assert.Single(builder.ToDefinition().Tables).Value;
        PgIndex index = Assert.Single(table.Indexes.Values);
        PgIndex serverDefault = index with { Definition = index.Definition with { Tablespace = null } };

        CreateIndex emitted = serverDefault.ToCreateStatement(table.Name, true, PgTestConfig.GetDifferFormatManager());

        Assert.DoesNotContain("TABLESPACE", emitted.ToSql(), StringComparison.Ordinal);
        if (clause == null)
        {
            Assert.Null(emitted.PgOptions);
        }
        else
        {
            Assert.Contains(clause, emitted.ToSql(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("(id) WITH (fillfactor = 9)", "fillfactor")]
    [InlineData("(id) WITH (fillfactor = 101)", "fillfactor")]
    [InlineData("USING bloom (id app.int_ops (bits = 4))", "bits")]
    public void Indexes_RejectInvalidOrUnrepresentedOptionsWithSource(string declaration, string clause)
    {
        var builder = CreateBuilder();
        CreateIndex index = Assert.IsType<CreateIndex.Standard>(ParseStatement($"CREATE INDEX ix ON items {declaration}"));
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT)"), GetSchema(), 0);
        builder.ProcessStatements([index], GetSchema(), 1);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Contains(clause, error.Clause);
        Assert.Equal(new SourceRef(1, index.Meta.Start!.Value, index.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Fact]
    public void Indexes_RejectManuallyConstructedBufferingOnNonGistMethods()
    {
        var parsed = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items USING gist (id) WITH (buffering = on)"));
        CreateIndex.Standard btree = parsed with { IndexMethod = IndexMethod.Default };
        var builder = CreateBuilder();
        builder.ProcessStatements([.. ParseStatements("CREATE TABLE items (id INT)"), btree], GetSchema(), 1);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);

        Assert.Contains("storage parameters", error.Clause);
    }

    [Fact]
    public void Indexes_PreserveExplicitFillFactorForCustomMethods()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE INDEX ix ON items USING custom_method (id) WITH (fillfactor = 70);
            """), GetSchema(), 1);

        var index = Assert.Single(builder.ToDefinition().Tables.GetEntry("items").Indexes.Values);
        Assert.Equal(70u, index.Definition.FillFactor);
    }

    [Theory]
    [InlineData("USING gist (id) WITH (buffering = auto)")]
    [InlineData("(id) WITH (deduplicate_items = on)")]
    public void Indexes_PreserveBuiltInDefaultStorageOptionsOnManuallyConstructedCustomMethods(string declaration)
    {
        var parsed = Assert.IsType<CreateIndex.Standard>(ParseStatement($"CREATE INDEX ix ON items {declaration}"));
        CreateIndex.Standard custom = parsed with { IndexMethod = new IndexMethod.Custom(new Identifier("custom_method")) };
        var builder = CreateBuilder();
        builder.ProcessStatements([.. ParseStatements("CREATE TABLE items (id INT)"), custom], GetSchema(), 1);

        PgIndex index = Assert.Single(builder.ToDefinition().Tables.GetEntry("items").Indexes.Values);
        Assert.Equal(declaration.Contains("buffering", StringComparison.Ordinal) ? PgIndexBufferingMode.Auto : null, index.Definition.Buffering);
        Assert.Equal(declaration.Contains("deduplicate", StringComparison.Ordinal) ? true : null, index.Definition.DeduplicateItems);
    }

    [Theory]
    [InlineData("CREATE UNIQUE INDEX ix ON ONLY items (id)", "ONLY")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id) TABLESPACE fast", "TABLESPACE")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id) NULLS NOT DISTINCT", "NULLS NOT DISTINCT")]
    [InlineData("CREATE INDEX ix ON ONLY items (id)", "ONLY")]
    [InlineData("CREATE INDEX ix ON items (id) TABLESPACE fast", "TABLESPACE")]
    public void Indexes_EmitPostgresSpecificClausesAndRoundTrip(string createIndex, string clause)
    {
        const string createTable = "CREATE TABLE items (id INT)";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"{createTable}; {createIndex}"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        string emitted = Assert.Single(Assert.Single(definition.Tables).Value
            .ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager())).ToSql();
        Assert.Contains(clause, emitted, StringComparison.Ordinal);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"{createTable}; {emitted}"), GetSchema(), 1);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("", "AS BIGINT INCREMENT 1 MINVALUE 1 MAXVALUE 9223372036854775807 START 1 CACHE 1 NO CYCLE OWNED BY NONE", 1, 1, long.MaxValue)]
    [InlineData("AS SMALLINT INCREMENT -2", "AS SMALLINT INCREMENT -2 NO MINVALUE NO MAXVALUE START -1 CACHE 1 NO CYCLE", -1, short.MinValue, -1)]
    [InlineData("AS INTEGER INCREMENT -1", "AS INTEGER INCREMENT -1 MINVALUE -2147483648 MAXVALUE -1 START -1", -1, int.MinValue, -1)]
    public void Sequences_NormalizeDefaultsAndRoundTrip(string omitted, string explicitOptions, long start, long min, long max)
    {
        var left = CreateBuilder();
        var right = CreateBuilder();
        left.ProcessStatements(ParseStatements($"CREATE SEQUENCE ids {omitted}"), GetSchema(), 0);
        right.ProcessStatements(ParseStatements($"CREATE SEQUENCE ids {explicitOptions}"), GetSchema(), 1);

        PgSequence sequence = Assert.Single(left.ToDefinition().Sequences.Values);
        Assert.Equal((start, min, max), (sequence.Start, sequence.MinValue, sequence.MaxValue));
        Assert.Equal(sequence, Assert.Single(right.ToDefinition().Sequences.Values));

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(sequence.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 2);
        Assert.Equal(sequence, Assert.Single(rebuilt.ToDefinition().Sequences.Values));
    }

    [Fact]
    public void Sequences_BindOwnershipAndDefaultUseIndependently()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT, other INT DEFAULT nextval('"Used"'), dynamic INT DEFAULT nextval('external'::text));
            CREATE UNLOGGED SEQUENCE owned OWNED BY items.id;
            CREATE SEQUENCE "Used" CACHE 5 CYCLE;
            COMMENT ON SEQUENCE "Used" IS 'used by a column default';
            """), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        PgTable table = Assert.Single(definition.Tables.Values);
        PgSequence owned = Assert.Single(definition.Sequences.Values, sequence => sequence.Name.Name == "owned");
        PgSequence used = Assert.Single(definition.Sequences.Values, sequence => sequence.Name.Name == "Used");
        Assert.True(owned.Unlogged);
        Assert.Equal(table.Columns[0].Name, owned.OwnedBy);
        Assert.Null(table.Columns[0].DefaultSequence);
        Assert.Null(used.OwnedBy);
        Assert.Equal(used.Name, table.Columns[1].DefaultSequence);
        Assert.Null(table.Columns[2].DefaultSequence);
        Assert.Equal(used.Name, Assert.IsType<PgCommentTarget.DatabaseObject>(Assert.Single(definition.Comments).Key).Name);

        var context = new ReferencedItemsManager { Filters = ObjectNameFilters.All };
        var ownerReference = Assert.IsType<ItemRef.ObjectNameRef>(Assert.Single(owned.GetReferencedItems(context)));
        Assert.Equal(["public", "items"], ownerReference.Name.Values.Select(part => part.Name));
        Assert.Empty(used.GetReferencedItems(context));
        Assert.Null(context.CurrentContext);

        var equivalent = CreateBuilder();
        equivalent.ProcessStatements(ParseStatements($"""
            {owned.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()};
            {used.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()};
            CREATE TABLE items (id INT, other INT DEFAULT pg_catalog.nextval('public."Used"'::pg_catalog.regclass),
                dynamic INT DEFAULT nextval('external'::text));
            """), GetSchema(), 1);
        PgDefinition rebuilt = equivalent.ToDefinition();
        Assert.Equal(definition.Sequences, rebuilt.Sequences);
        Assert.Equal(definition.Tables, rebuilt.Tables);
    }

    [Theory]
    [InlineData("AS SMALLINT MAXVALUE 32768", typeof(SqlSyntaxException.UnsupportedDialectClause))]
    [InlineData("INCREMENT 0", typeof(SqlSyntaxException.UnsupportedDialectClause))]
    [InlineData("START -1", typeof(SqlSyntaxException.UnsupportedDialectClause))]
    [InlineData("OWNED BY items.missing", typeof(SqlSyntaxException.TypeOfColumnNotFound))]
    [InlineData("OWNED BY missing.id", typeof(SqlSyntaxException.TypeOfRelationNotFound))]
    public void Sequences_RejectInvalidOptionsWithSource(string options, Type expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT)"), GetSchema(), 0);
        CreateSequence sequence = Assert.IsType<CreateSequence>(ParseStatement($"CREATE SEQUENCE ids {options}"));
        builder.ProcessStatements([sequence], GetSchema(), 1);

        var error = Assert.ThrowsAny<SqlSyntaxException>(builder.ToDefinition);
        Assert.Equal(expected, error.GetType());
        Assert.Equal(new SourceRef(1, sequence.Meta.Start!.Value, sequence.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Fact]
    public void Sequences_RejectOwnershipOfATableInAnotherSchema()
    {
        var config = PgTestConfig.GetTestConfig([new("public"), new("app")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("CREATE TABLE app.items (id INT)"), GetSchema(), 0);
        var sequence = Assert.IsType<CreateSequence>(ParseStatement("CREATE SEQUENCE ids OWNED BY items.id"));
        builder.ProcessStatements([sequence], GetSchema(), 1);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Contains("different schema", error.Clause);
        Assert.Equal(new SourceRef(1, sequence.Meta.Start!.Value, sequence.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("CREATE SEQUENCE app.ids OWNED BY items.id", "CREATE VIEW items AS SELECT 1 AS id; CREATE TABLE app.items (id INT)",
        typeof(SqlSyntaxException.TypeOfRelationNotFound))]
    [InlineData("CREATE TABLE consumer (id INT DEFAULT nextval('ids'))", "CREATE TABLE ids (id INT); CREATE SEQUENCE app.ids",
        typeof(SqlSyntaxException.SelectIdentifierNotFound))]
    public void Sequences_DoNotSkipShadowingRelations(string sql, string relations, Type errorType)
    {
        var config = PgTestConfig.GetTestConfig([new("public"), new("app")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements(relations), GetSchema(), 0);
        var statement = Assert.IsType<Statement>(ParseStatement(sql), exactMatch: false);
        builder.ProcessStatements([statement], GetSchema(), 1);

        var error = Assert.ThrowsAny<SqlSyntaxException>(builder.ToDefinition);
        Assert.IsType(errorType, error);
        Assert.Equal(new SourceRef(1, statement.Meta.Start!.Value, statement.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Fact]
    public void Sequences_RejectUnqualifiedOwnerColumnsOnSuppliedAsts()
    {
        var sequence = Assert.IsType<CreateSequence>(ParseStatement("CREATE SEQUENCE ids"));
        sequence = sequence with { Options = [new PgStatementSequenceOption.OwnedBy(new ObjectName([new Identifier("id")]))] };
        var builder = CreateBuilder();
        builder.ProcessStatements([sequence], GetSchema(), 1);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Contains("OWNED BY target", error.Clause);
        Assert.Equal(new SourceRef(1, sequence.Meta.Start!.Value, sequence.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Fact]
    public void Sequences_RejectTemporaryDeclarationsBeforeRegisteringNames()
    {
        var builder = CreateBuilder();
        var sequence = Assert.IsType<CreateSequence>(ParseStatement("CREATE TEMPORARY SEQUENCE ids"));

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.ProcessStatements([sequence], GetSchema(), 1));
        Assert.Equal(new SourceRef(1, sequence.Meta.Start!.Value, sequence.Meta.End!.Value), error.ObjectSourceRef);
        builder.ProcessStatements(ParseStatements("CREATE SEQUENCE ids"), GetSchema(), 2);
        Assert.Equal("ids", Assert.Single(builder.ToDefinition().Sequences.Values).Name.Name);
    }

    [Fact]
    public void Sequences_LeaveNoncanonicalNextvalArgumentsUnbound()
    {
        var config = PgTestConfig.GetTestConfig([new("public"), new("pg_catalog")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (
                unqualified INT DEFAULT nextval('missing'),
                user_function INT DEFAULT app.nextval('missing'),
                not_a_name INT DEFAULT pg_catalog.nextval('12345')
            );
            """), GetSchema(), 0);

        var columns = builder.ToDefinition().Tables.GetEntry("items").Columns;
        Assert.All(columns, column =>
        {
            Assert.IsType<ColumnOption.ColumnDefault.DefaultExpression>(column.Default);
            Assert.Null(column.DefaultSequence);
        });
    }

    [Fact]
    public void Sequences_DoNotAdoptAnExistingSequenceForIdentity()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY (SEQUENCE NAME ids));
            CREATE SEQUENCE ids;
            """), GetSchema(), 0);

        Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);
    }

    [Fact]
    public void Sequences_BindLiteralDefaultsToNamedIdentityBackingSequences()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE consumer (id INT DEFAULT nextval('ids'::regclass));
            CREATE TABLE owner (id INT GENERATED ALWAYS AS IDENTITY (SEQUENCE NAME ids));
            """), GetSchema(), 1);

        PgDefinition definition = builder.ToDefinition();
        Assert.Empty(definition.Sequences);
        var owner = Assert.Single(definition.Tables.GetEntry("owner").Columns);
        Assert.NotNull(owner.Identity!.BackingSequence.Name);
        Assert.Equal(owner.Identity.BackingSequence.Name, Assert.Single(definition.Tables.GetEntry("consumer").Columns).DefaultSequence);
    }

    [Fact]
    public void Sequences_ReportUnresolvedLiteralDefaultWithSource()
    {
        var builder = CreateBuilder();
        var table = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT DEFAULT nextval('missing'))"));
        builder.ProcessStatements([table], GetSchema(), 1);

        var error = Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(builder.ToDefinition);
        Assert.Equal(new SourceRef(1, table.Meta.Start!.Value, table.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Fact]
    public void ForeignKeys_AreStoredSeparatelyFromChecksAndRoundTrip()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT CONSTRAINT pk_items PRIMARY KEY, CONSTRAINT ck_id CHECK (id > 0), CONSTRAINT fk_self FOREIGN KEY (id) REFERENCES items(id))"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        PgTable table = Assert.Single(definition.Tables).Value;
        Assert.Equal("ck_id", Assert.Single(table.Checks.Values).Name!.Name);
        Assert.Equal("fk_self", Assert.Single(table.ForeignKeys.Values).Name!.Name);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 1);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("CONSTRAINT same CHECK (id > 0), CONSTRAINT SAME FOREIGN KEY (id) REFERENCES items(id)")]
    [InlineData("CONSTRAINT same FOREIGN KEY (id) REFERENCES items(id), CONSTRAINT SAME CHECK (id > 0)")]
    public void ForeignKeys_ShareConstraintNameValidationWithChecks(string constraints)
    {
        var builder = CreateBuilder();

        Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() => builder.ProcessStatements(
            ParseStatements($"CREATE TABLE items (id INT CONSTRAINT pk_items PRIMARY KEY, {constraints})"), GetSchema(), 0));
    }

    [Theory]
    [InlineData("CREATE TABLE items (Id INT CONSTRAINT uq UNIQUE, \"Payload\" TEXT)", false)]
    [InlineData("CREATE TABLE items (Id INT, \"Payload\" TEXT, CONSTRAINT uq UNIQUE (Id))", false)]
    [InlineData("CREATE TABLE items (Id INT, \"Payload\" TEXT, CONSTRAINT uq UNIQUE (Id) INCLUDE (\"Payload\"))", true)]
    public void UniqueConstraints_PreserveIdentityAndRoundTrip(string sql, bool includesPayload)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        PgTable table = Assert.Single(definition.Tables).Value;
        PgTableConstraint.Unique unique = Assert.Single(table.UniqueConstraints.Values);
        Assert.Equal("uq", unique.Name!.Name);
        Assert.Equal("id", Assert.Single(unique.Columns).Name);
        Assert.Empty(table.Indexes);
        Assert.Empty(table.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager()));
        CreateTable statement = table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        Assert.IsType<StatementTableConstraint.UniqueConstraint>(Assert.Single(statement.Constraints));
        if (includesPayload)
        {
            Assert.Equal("Payload", Assert.Single(unique.IncludedColumns!.Columns).Name);
            Assert.Contains("INCLUDE (\"Payload\")", statement.ToSql());
        }
        else
        {
            Assert.Null(unique.IncludedColumns);
        }
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(statement.ToSql()), GetSchema(), 1);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Fact]
    public void UniqueConstraints_AreDistinctFromEquivalentStandaloneIndexes()
    {
        var constraintBuilder = CreateBuilder();
        constraintBuilder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT, CONSTRAINT uq UNIQUE (id))"), GetSchema(), 0);
        var indexBuilder = CreateBuilder();
        indexBuilder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE UNIQUE INDEX uq ON items (id)"), GetSchema(), 0);

        PgTable constraintTable = Assert.Single(constraintBuilder.ToDefinition().Tables).Value;
        PgTable indexTable = Assert.Single(indexBuilder.ToDefinition().Tables).Value;
        Assert.NotEqual(constraintTable, indexTable);
        Assert.Single(constraintTable.UniqueConstraints);
        Assert.Empty(constraintTable.Indexes);
        Assert.Empty(indexTable.UniqueConstraints);
        Assert.True(Assert.Single(indexTable.Indexes.Values).Definition.Unique);
    }

    [Fact]
    public void UniqueConstraints_RejectRepeatedKeyColumns()
    {
        var builder = CreateBuilder();
        Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() => builder.ProcessStatements(
            ParseStatements("CREATE TABLE items (id INT, CONSTRAINT uq UNIQUE (id, ID))"), GetSchema(), 0));
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT, \"Payload\" TEXT); CREATE UNIQUE INDEX ix ON items (id) INCLUDE (\"Payload\")", true)]
    [InlineData("CREATE TABLE items (id INT, \"Payload\" TEXT); CREATE INDEX ix ON items (id) INCLUDE (\"Payload\")", false)]
    public void Indexes_PreserveIncludedColumnsAndRoundTrip(string sql, bool unique)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        PgTable table = Assert.Single(definition.Tables).Value;
        PgIndex index = Assert.Single(table.Indexes.Values);
        Assert.Equal(unique, index.Definition.Unique);
        Assert.Equal("id", Assert.IsType<PgKeyPart.Column>(Assert.Single(index.Definition.Columns)).Name.Name);
        Assert.Equal("Payload", Assert.Single(index.Definition.IncludedColumns!.Columns).Name);
        Assert.Contains("INCLUDE (\"Payload\")", Assert.Single(table.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager())).ToSql());
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"{table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()}; {Assert.Single(table.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager())).ToSql()}"), GetSchema(), 1);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("CONSTRAINT ix UNIQUE (id) INCLUDE (missing)", typeof(SqlSyntaxException.IndexColumnNotFound))]
    [InlineData("CONSTRAINT ix UNIQUE (id) INCLUDE (payload, PAYLOAD)", typeof(SqlSyntaxException.SpecifiedMoreThanOnce))]
    [InlineData("CONSTRAINT ix UNIQUE (id) INCLUDE (id)", typeof(SqlSyntaxException.SpecifiedMoreThanOnce))]
    public void Indexes_ValidateIncludedColumns(string constraint, Type expected)
    {
        var builder = CreateBuilder();
        Exception exception = Assert.ThrowsAny<SqlSyntaxException>(() =>
        {
            builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT, payload TEXT, {constraint})"), GetSchema(), 0);
            builder.ToDefinition();
        });
        Assert.Equal(expected, exception.GetType());
    }

    [Fact]
    public void Indexes_RejectIncludeOnHashIndexes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT, payload TEXT); CREATE INDEX ix ON items USING HASH (id) INCLUDE (payload)"), GetSchema(), 0);

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Equal("PostgreSQL", exception.Dialect);
        Assert.Equal("INCLUDE with HASH indexes", exception.Clause);
        Assert.NotNull(exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("id", true, true)]
    [InlineData("payload", false, true)]
    [InlineData("id", true, false)]
    [InlineData("payload", false, false)]
    public void ForeignKeys_UseOnlyKeyColumnsOfCoveringUniqueKeys(string referencedColumn, bool backed, bool constraint)
    {
        var builder = CreateBuilder();
        string parentSql = constraint
            ? "CREATE TABLE parent (id INT, payload INT, CONSTRAINT uq UNIQUE (id) INCLUDE (payload))"
            : "CREATE TABLE parent (id INT, payload INT); CREATE UNIQUE INDEX uq ON parent (id) INCLUDE (payload)";
        builder.ProcessStatements(ParseStatements($"{parentSql}; CREATE TABLE child (id INT, CONSTRAINT fk_parent FOREIGN KEY (id) REFERENCES parent({referencedColumn}))"), GetSchema(), 0);

        if (backed)
        {
            Assert.Single(builder.ToDefinition().Tables[new ObjectHandle("catalog", "public", "child")].ForeignKeys);
        }
        else
        {
            var exception = Assert.Throws<ValidationExceptionSet>(builder.ToDefinition);
            Assert.Contains(exception.Exceptions, error => error is DefinitionException.ForeignKeyNoReferencedBackingIndex);
        }
    }

    [Theory]
    [InlineData("method", "USING HASH")]
    [InlineData("organization", "CLUSTERED")]
    [InlineData("options", "PAD_INDEX")]
    [InlineData("storage", "ON filegroup")]
    [InlineData("comment", "inline COMMENT")]
    public void PrimaryKeys_ReportSpecificUnsupportedIndexFeatures(string feature, string message)
    {
        var builder = CreateBuilder();
        var table = Assert.IsType<CreateTable>(Assert.Single(ParseStatements("CREATE TABLE items (id INT, PRIMARY KEY (id))")));
        var primaryKey = Assert.IsType<StatementTableConstraint.PrimaryKey>(Assert.Single(table.Constraints));
        StatementTableConstraint.PrimaryKey invalid = feature switch
        {
            "method" => primaryKey with { IndexMethod = BuiltInIndexMethod.Hash },
            "organization" => primaryKey with { IndexOrganization = IndexOrganization.Clustered },
            "options" => primaryKey with { Options = [new StatementIndexOption.PadIndex(true)] },
            "storage" => primaryKey with { StorageLocation = new IndexStorageLocation.Filegroup(new Identifier("filegroup")) },
            "comment" => primaryKey with { Comment = new Comment("comment") },
            _ => throw new InvalidOperationException()
        };

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.ProcessStatements(
            [table with { Constraints = [invalid] }], GetSchema(), 0));
        Assert.Equal("PostgreSQL", exception.Dialect);
        Assert.Equal(new SourceRef(0, table.Meta.Start!.Value, table.Meta.End!.Value), exception.ObjectSourceRef);
        Assert.Contains(message, exception.Clause);
        Assert.Contains(message, exception.Message);
    }

    [Fact]
    public void UniqueConstraints_RejectSeparateIndexNamesSpecifically()
    {
        var builder = CreateBuilder();
        var table = Assert.IsType<CreateTable>(Assert.Single(ParseStatements("CREATE TABLE items (id INT, CONSTRAINT uq UNIQUE (id))")));
        var unique = Assert.IsType<StatementTableConstraint.UniqueConstraint>(Assert.Single(table.Constraints));

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.ProcessStatements(
            [table with { Constraints = [unique with { IndexName = new Identifier("ix") }] }], GetSchema(), 0));
        Assert.Equal("separate UNIQUE index name", exception.Clause);
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT, PRIMARY KEY (id) WITH (FILLFACTOR = 70))")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT uq UNIQUE (id) WITH (FILLFACTOR = 70))")]
    public void ConstraintIndexOptions_RejectUnrepresentedParametersWithSourcedError(string sql)
    {
        var builder = CreateBuilder();
        var statements = ParseStatements(sql);

        var exception = Assert.Throws<DefinitionException>(() => builder.ProcessStatements(statements, GetSchema(), 7));
        Assert.Equal(new SourceRef(7, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData(" USING GIN", "fastupdate = OFF")]
    [InlineData(" USING GIN", "gin_pending_list_limit = 4096")]
    [InlineData(" USING BRIN", "autosummarize = ON")]
    [InlineData(" USING BRIN", "pages_per_range = 128")]
    [InlineData(" USING bloom", "custom_parameter = 70")]
    public void IndexOptions_RejectUnrepresentedStorageParametersWithSourcedError(string method, string option)
    {
        var builder = CreateBuilder();
        var statements = ParseStatements($"CREATE TABLE items (id INT); CREATE INDEX ix ON items{method} (id) WITH ({option})");

        builder.ProcessStatements(statements, GetSchema(), 7);
        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);

        Assert.Contains("index option", exception.Clause);
        Assert.Equal(new SourceRef(7, statements[1].Meta.Start!.Value, statements[1].Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("PRIMARY KEY (id)")]
    [InlineData("CONSTRAINT uq UNIQUE (id)")]
    [InlineData("CONSTRAINT fk FOREIGN KEY (id) REFERENCES items(id)")]
    [InlineData("CONSTRAINT ck CHECK (id > 0)")]
    public void TableConstraints_RejectInlineCommentsWithDialectSyntaxError(string constraint)
    {
        var builder = CreateBuilder();
        var table = Assert.IsType<CreateTable>(Assert.Single(ParseStatements($"CREATE TABLE items (id INT, {constraint})")));
        var invalid = Assert.Single(table.Constraints) with { Comment = new Comment("description") };

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.ProcessStatements(
            [table with { Constraints = [invalid] }], GetSchema(), 0));
        Assert.Equal("inline COMMENT", exception.Clause);
        Assert.NotNull(exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("Mixed.Items", "mixed", "items")]
    [InlineData("\"Mixed\".\"Items\"", "Mixed", "Items")]
    public void GetAndValidateName_ReturnsCanonicalIdentifierAndOriginalHandle(string sqlName, string schemaName, string objectName)
    {
        var statement = Assert.IsType<CreateTable>(Assert.Single(ParseStatements($"CREATE TABLE {sqlName} (id INT)")));
        var builder = new NameInspectingBuilder(PgTestConfig.GetTestConfig());

        ObjectNameAndHandle result = builder.GetName(statement, GetSchema());

        Assert.Equal(schemaName, result.Id.Schema.Name);
        Assert.Equal(objectName, result.Id.Name);
        Assert.Equal(QuoteStyle.Ansi, result.Id.QuoteStyle);
        Assert.Equal(QuoteStyle.Ansi, result.Id.Schema.QuoteStyle);
        Assert.Equal(QuoteStyle.Ansi, result.Id.Schema.Catalog.QuoteStyle);
        Assert.Equal(statement.Name.Values, result.Id.OriginalIdentifiers);
        Assert.Equal(ObjectHandle.Create(statement.Name, GetSchema(), NameHandling.LowercaseUnlessQuoted), result.Key);
        Assert.Throws<SqlSyntaxException.DuplicateObject>(() => builder.GetName(statement, GetSchema()));
    }

    [Fact]
    public void GetAndValidateName_PreservesUnquotedAndQuotedCaseDistinctHandles()
    {
        var builder = new NameInspectingBuilder(PgTestConfig.GetTestConfig());
        var statements = ParseStatements("CREATE TABLE Items (id INT); CREATE TABLE \"Items\" (id INT)");

        ObjectNameAndHandle unquoted = builder.GetName(Assert.IsType<CreateTable>(statements[0]), GetSchema());
        ObjectNameAndHandle quoted = builder.GetName(Assert.IsType<CreateTable>(statements[1]), GetSchema());

        Assert.Equal("items", unquoted.Id.Name);
        Assert.Equal("Items", quoted.Id.Name);
        Assert.NotEqual(unquoted.Key, quoted.Key);
    }

    [Theory]
    [InlineData("INT", typeof(FunctionReturn.DataTypeReturn))]
    [InlineData("trigger", typeof(FunctionReturn.PseudoType))]
    [InlineData("void", typeof(FunctionReturn.PseudoType))]
    [InlineData("record", typeof(FunctionReturn.PseudoType))]
    [InlineData("SETOF INT", typeof(FunctionReturn.SetOf))]
    [InlineData("SETOF label[]", typeof(FunctionReturn.SetOf))]
    [InlineData("SETOF items", typeof(FunctionReturn.SetOf))]
    [InlineData("SETOF record", typeof(FunctionReturn.SetOf))]
    [InlineData("SETOF void", typeof(FunctionReturn.SetOf))]
    [InlineData("TABLE (Id INT, \"Label\" label[])", typeof(FunctionReturn.Table))]
    public void FunctionReturnShapes_ResolveAndRoundTrip(string returnClause, Type expectedType)
    {
        const string declarations = "CREATE DOMAIN label AS TEXT; CREATE TABLE items (id INT)";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"{declarations}; CREATE FUNCTION f() RETURNS {returnClause} LANGUAGE plpgsql AS $$opaque body$$"), GetSchema(), 0);

        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions).Value;
        Assert.IsType(expectedType, function.ReturnType);
        CreateFunction statement = function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        Assert.Equal(function.ReturnType.ToStatementReturn(), statement.ReturnType);
        Assert.Equal(statement.ReturnType!.ToSql(), function.ReturnType.ToSql());
        Assert.Equal("opaque body", Assert.IsType<RoutineBodyLiteral>(function.Body).Value);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"{declarations}; {statement.ToSql()}"), GetSchema(), 1);
        Assert.Equal(function.ReturnType, Assert.Single(rebuilt.ToDefinition().Functions).Value.ReturnType);
    }

    [Fact]
    public void SqlStandardReturnBodies_CompareUsingNormalizedExpressions()
    {
        static PgStoredFunction BuildFunction(string body)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements(ParseStatements(
                $"CREATE FUNCTION f(p INT) RETURNS INT {body}"), GetSchema(), 0);
            return Assert.Single(builder.ToDefinition().Functions).Value;
        }

        PgStoredFunction parenthesized = BuildFunction("RETURN (p)");
        PgStoredFunction unparenthesized = BuildFunction("RETURN p");
        PgStoredFunction different = BuildFunction("RETURN p + 1");

        Assert.IsType<Return>(parenthesized.NormalizedBody);
        Assert.Equal(parenthesized, unparenthesized);
        Assert.Equal(parenthesized.GetHashCode(), unparenthesized.GetHashCode());
        Assert.NotEqual(parenthesized, different);
    }

    [Fact]
    public void SqlStandardAtomicBodies_CompareUsingNormalizedRelationsAndColumns()
    {
        static PgStoredFunction BuildFunction(string body)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements(ParseStatements(
                $"CREATE TABLE items (id INT); CREATE FUNCTION f() RETURNS INT {body}"), GetSchema(), 0);
            return Assert.Single(builder.ToDefinition().Functions).Value;
        }

        PgStoredFunction unqualified = BuildFunction("BEGIN ATOMIC SELECT id FROM items; END");
        PgStoredFunction qualified = BuildFunction("BEGIN ATOMIC SELECT items.id FROM public.items; END");

        Assert.IsType<BeginAtomic>(unqualified.NormalizedBody);
        Assert.Equal(unqualified, qualified);
    }

    [Fact]
    public void SqlStandardAtomicBodies_KeepRoutineParametersBoundInsideCtes()
    {
        static PgStoredFunction BuildFunction(string body)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements(ParseStatements(
                $"CREATE FUNCTION f(p INT) RETURNS INT BEGIN ATOMIC {body}; END"), GetSchema(), 0);
            return Assert.Single(builder.ToDefinition().Functions).Value;
        }

        PgStoredFunction withParameter = BuildFunction("WITH q AS (SELECT p) SELECT p FROM q");

        Assert.IsType<BeginAtomic>(withParameter.NormalizedBody);
    }

    [Fact]
    public void SqlStandardAtomicBodies_ResolveViewsThroughTheConfiguredSearchPath()
    {
        PgConfig config = PgTestConfig.GetTestConfig(searchPath:
            [new Identifier("pg_catalog"), new Identifier("preferred"), new Identifier("public")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE VIEW public.report AS SELECT 1 AS id;
            CREATE VIEW preferred.report AS SELECT 2 AS id;
            CREATE FUNCTION get_report() RETURNS INT LANGUAGE sql
                BEGIN ATOMIC SELECT id FROM report; END;
            """), GetSchema(), 0);

        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions.Values);

        Assert.Contains("FROM \"preferred\".\"report\"", Assert.IsType<BeginAtomic>(function.NormalizedBody).ToSql());
        Assert.Contains("FROM report", function.Body.ToSql());
    }

    [Fact]
    public void SqlStandardAtomicBodies_NormalizeRowsFromWithRoutineParameters()
    {
        static PgStoredProcedure BuildProcedure(string name, string argument)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements(ParseStatements($"""
                CREATE PROCEDURE sample(p INT) LANGUAGE sql BEGIN ATOMIC
                    SELECT result.value FROM ROWS FROM (app.{name}({argument}) AS (value INT)) AS result (value);
                END;
                """), GetSchema(), 0);
            return Assert.Single(builder.ToDefinition().Procedures.Values);
        }

        PgStoredProcedure plain = BuildProcedure("fetch_rows", "p");
        PgStoredProcedure equivalent = BuildProcedure("FETCH_ROWS", "(P)");
        PgStoredProcedure distinct = BuildProcedure("fetch_rows", "p + 1");

        Assert.IsType<BeginAtomic>(plain.NormalizedBody);
        Assert.Equal(plain, equivalent);
        Assert.NotEqual(plain, distinct);
        Assert.NotEqual(plain.Body, equivalent.Body);
    }

    [Fact]
    public void SqlStandardProcedureBodies_UseNormalizedComparisonForms()
    {
        static PgStoredProcedure BuildProcedure(string body)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements(ParseStatements($"CREATE PROCEDURE p() {body}"), GetSchema(), 0);
            return Assert.Single(builder.ToDefinition().Procedures).Value;
        }

        PgStoredProcedure unparenthesized = BuildProcedure("BEGIN ATOMIC SELECT 1; END");
        PgStoredProcedure parenthesized = BuildProcedure("BEGIN ATOMIC SELECT (1); END");

        Assert.IsType<BeginAtomic>(unparenthesized.NormalizedBody);
        Assert.Equal(unparenthesized, parenthesized);
    }

    [Fact]
    public void OpaqueRoutineBodies_ContinueComparingAsSupplied()
    {
        static PgStoredFunction BuildFunction(string body)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements(ParseStatements(
                $"CREATE FUNCTION f() RETURNS INT LANGUAGE SQL AS $$ {body} $$"), GetSchema(), 0);
            return Assert.Single(builder.ToDefinition().Functions).Value;
        }

        PgStoredFunction first = BuildFunction("RETURN 1");
        PgStoredFunction second = BuildFunction("RETURN (1)");

        Assert.Null(first.NormalizedBody);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void FunctionTableReturn_NormalizesNamesAndPreservesResolvedArrayElements()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE DOMAIN label AS TEXT;
            CREATE FUNCTION f()
                RETURNS TABLE (Id VARCHAR(12), "Label" label[2][3])
                LANGUAGE plpgsql AS 'opaque'
            """), GetSchema(), 0);

        var result = Assert.IsType<FunctionReturn.Table>(Assert.Single(builder.ToDefinition().Functions).Value.ReturnType);

        Assert.Equal(["id", "Label"], result.Columns.Select(column => column.Name.Name));
        Assert.Equal(new PgDataType.PgVarchar(), result.Columns[0].DataType);
        Assert.Equal("label", Assert.IsType<PgDataType.Custom>(Assert.IsType<PgDataType.Array>(result.Columns[1].DataType).ElementType).Name.Name);
    }

    [Theory]
    [InlineData("Id INT, id TEXT")]
    [InlineData("id INT, \"id\" TEXT")]
    [InlineData("\"Id\" INT, \"Id\" TEXT")]
    public void FunctionTableReturn_DuplicateNames_AreRejectedWithSource(string columns)
    {
        string sql = $"CREATE FUNCTION f() RETURNS TABLE ({columns}) LANGUAGE plpgsql AS 'opaque'";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql, sourceId: 7), GetSchema(), 7);

        var exception = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(builder.ToDefinition);

        Assert.Equal(7, exception.ObjectSourceRef?.SourceId);
        Assert.Contains("return column", exception.Message);
        Assert.Contains("function", exception.Message);
        Assert.True(exception.ObjectSourceRef?.Start > sql.IndexOf(',', StringComparison.Ordinal));
    }

    [Fact]
    public void FunctionTableReturn_QuotedCaseDistinctNames_ArePreserved()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE FUNCTION f() RETURNS TABLE (id INT, \"Id\" TEXT) LANGUAGE plpgsql AS 'opaque'"), GetSchema(), 0);

        var result = Assert.IsType<FunctionReturn.Table>(Assert.Single(builder.ToDefinition().Functions).Value.ReturnType);

        Assert.Equal(["id", "Id"], result.Columns.Select(column => column.Name.Name));
    }

    [Fact]
    public void FunctionTableReturn_ManualDuplicateUsesRoutineSource()
    {
        var function = Assert.IsType<CreateFunction>(ParseStatement("CREATE FUNCTION f() RETURNS TABLE (id INT, id TEXT) LANGUAGE plpgsql AS 'opaque'"));
        var table = Assert.IsType<StatementFunctionReturn.Table>(function.ReturnType);
        function = function with
        {
            ReturnType = table with { Columns = [.. table.Columns.Select(column => column with { Name = column.Name with { Source = null } })] }
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([function], GetSchema(), 7);

        var exception = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(builder.ToDefinition);

        Assert.Equal(new SourceRef(7, function.Meta.Start!.Value, function.Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Fact]
    public void TriggerModel_EmitsCanonicalFunctionAndStringArguments()
    {
        ObjectIdentifier table = ObjectIdentifier.FromStrings("catalog", "app", "items");
        var trigger = new PgTrigger(ObjectIdentifier.FromStrings("catalog", "app", "audit"), table,
            TriggerTime.After, [new TriggerEvent.Insert()], ObjectIdentifier.FromStrings("catalog", "app", "audit_fn"), ["named", "1", "it's ok"]);

        Assert.Equal("CREATE TRIGGER audit AFTER INSERT ON app.items FOR EACH STATEMENT EXECUTE FUNCTION app.audit_fn('named', '1', 'it''s ok')",
            trigger.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());
        Assert.Equal("CREATE TRIGGER audit AFTER INSERT ON items FOR EACH STATEMENT EXECUTE FUNCTION audit_fn('named', '1', 'it''s ok')",
            trigger.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).ToSql());
        Assert.Equal(trigger, Serialization.FromJson<PgTrigger>(Serialization.ToJson(trigger)));
    }

    [Fact]
    public void ToDefinition_ResolvesForwardTriggerReferencesAndDefaults()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TRIGGER audit AFTER INSERT ON app.items EXECUTE PROCEDURE app.audit_fn(Named, \"Quoted\", 01, 1.5, 'it''s ok'); CREATE TABLE app.items (id INT); CREATE FUNCTION app.audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'"), GetSchema(), 8);

        PgTrigger trigger = Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values);

        Assert.Equal("app", trigger.Name.Schema.Name);
        Assert.Equal("items", trigger.OnTable.Name);
        Assert.Equal("audit_fn", trigger.FunctionName.Name);
        Assert.Equal(TriggerForEachType.Statement, trigger.ForEachType);
        Assert.Equal(["named", "Quoted", "1", "1.5", "it's ok"], trigger.Arguments);
        Assert.Null(trigger.ConstraintOptions);
        var body = Assert.IsType<PgTriggerExecute>(trigger.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).Body);
        Assert.False(body.UseProcedure);
    }

    [Theory]
    [InlineData("EXISTS (SELECT 1)")]
    [InlineData("NEW.id IN (SELECT 1)")]
    [InlineData("NEW.id = (SELECT 1)")]
    [InlineData("OLD.id > 0")]
    [InlineData("NEW.missing > 0")]
    [InlineData("other.id > 0")]
    [InlineData("NEW.id > 0 AND EXISTS (SELECT 1)")]
    [InlineData("coalesce((SELECT 1), 0) > 0")]
    [InlineData("EXISTS (SELECT 1 LIMIT 1) IS FALSE")]
    [InlineData("(EXISTS (SELECT 1)) IS TRUE")]
    [InlineData("(EXISTS (SELECT 1)) IS UNKNOWN")]
    [InlineData("NEW.id IS DISTINCT FROM (SELECT 1)")]
    [InlineData("NEW.id::INT = (SELECT 1)")]
    [InlineData("(NEW.id, (SELECT 1)) IS NOT NULL")]
    [InlineData("CASE WHEN TRUE THEN EXISTS (SELECT 1) ELSE FALSE END")]
    [InlineData("NEW.id = ANY((SELECT 1))")]
    [InlineData("NEW.id LIKE OLD.id")]
    [InlineData("NEW.id ILIKE OLD.id")]
    [InlineData("NEW.id SIMILAR TO OLD.id")]
    [InlineData("NEW.id AT TIME ZONE OLD.id IS NOT NULL")]
    [InlineData("POSITION(OLD.id IN NEW.id) > 0")]
    [InlineData("allowed(*)")]
    [InlineData("allowed(OLD.*)")]
    [InlineData("NEW.id.extra > 0")]
    [InlineData("allowed(public.NEW.*)")]
    [InlineData("sum(DISTINCT NEW.id) > 0")]
    [InlineData("sum(NEW.id ORDER BY NEW.id) > 0")]
    [InlineData("\"NEW\".id > 0")]
    public void ToDefinition_RejectsInvalidTriggerWhenWithSource(string when)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER audit AFTER INSERT ON items FOR ROW WHEN ({when}) EXECUTE FUNCTION audit_fn()"), GetSchema(), 12);

        var exception = Assert.Throws<SqlSyntaxException.InvalidTrigger>(builder.ToDefinition);

        Assert.Contains("WHEN", exception.Clause);
        Assert.Equal(12, exception.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void ToDefinition_ResolvesAndNormalizesTriggerWhenRows()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
        CREATE TABLE items (id INT);

        CREATE FUNCTION audit_fn()
            RETURNS trigger LANGUAGE plpgsql AS 'opaque';

        CREATE TRIGGER audit
            AFTER UPDATE ON items
            FOR EACH ROW WHEN (NEW.ID IS DISTINCT FROM OLD.ID)
            EXECUTE FUNCTION audit_fn()
        """), GetSchema(), 0);

        PgTrigger trigger = Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values);
        var when = Assert.IsType<IsDistinctFrom>(trigger.When);

        Assert.Equal(["new", "id"], Assert.IsType<CompoundIdentifier>(when.Left).Identifiers.Select(identifier => identifier.Name));
        Assert.Equal(["old", "id"], Assert.IsType<CompoundIdentifier>(when.Right).Identifiers.Select(identifier => identifier.Name));
    }

    [Theory]
    [InlineData("NOW() IS NOT NULL", "NOW() IS NOT NULL")]
    [InlineData("NEW.ID::INT > 0", "\"new\".\"id\"::INT > 0")]
    [InlineData("CAST(NEW.ID AS INT) > 0", "CAST(\"new\".\"id\" AS INT) > 0")]
    [InlineData("(NEW.ID + 1) > 0", "(\"new\".\"id\" + 1) > 0")]
    [InlineData("NEW.ID IS TRUE", "\"new\".\"id\" IS TRUE")]
    [InlineData("NEW.ID IS UNKNOWN", "\"new\".\"id\" IS UNKNOWN")]
    [InlineData("NEW.ID = ANY(NEW.ID)", "\"new\".\"id\" = ANY(\"new\".\"id\")")]
    [InlineData("(NEW.ID, NEW.ID) IS NOT NULL", "(\"new\".\"id\", \"new\".\"id\") IS NOT NULL")]
    [InlineData("allowed(NEW.*)", "allowed(\"new\".*)")]
    [InlineData("allowed(NEW)", "allowed(\"new\")")]
    [InlineData("NEW.ctid IS NOT NULL", "\"new\".\"ctid\" IS NOT NULL")]
    public void ToDefinition_NormalizesTriggerWhenUsingSharedTraversal(string expression, string expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id INT);

            CREATE FUNCTION audit_fn()
                RETURNS trigger
                LANGUAGE plpgsql
                AS 'opaque';

            CREATE TRIGGER audit
                AFTER INSERT ON items
                FOR ROW WHEN ({expression})
                EXECUTE FUNCTION audit_fn()
            """), GetSchema(), 0);

        PgTrigger trigger = Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values);

        Assert.Equal(expected, trigger.When!.ToSql());
    }

    [Fact]
    public void TriggerModel_CanonicalizesAllEventKindsInDeclarationOrderIndependentForm()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            CREATE TRIGGER audit AFTER TRUNCATE OR DELETE OR UPDATE OR INSERT ON items EXECUTE FUNCTION audit_fn()
            """), GetSchema(), 0);

        PgTrigger trigger = Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values);

        Assert.Collection(trigger.Events,
            item => Assert.IsType<TriggerEvent.Insert>(item),
            item => Assert.Null(Assert.IsType<TriggerEvent.Update>(item).Columns),
            item => Assert.IsType<TriggerEvent.Delete>(item),
            item => Assert.IsType<TriggerEvent.Truncate>(item));
    }

    [Theory]
    [InlineData("CREATE TRIGGER audit BEFORE INSERT ON items EXECUTE FUNCTION audit_fn()")]
    [InlineData("CREATE TRIGGER audit AFTER TRUNCATE ON items EXECUTE FUNCTION audit_fn()")]
    [InlineData("CREATE TRIGGER audit AFTER UPDATE OF id ON items FOR ROW EXECUTE PROCEDURE audit_fn()")]
    [InlineData("CREATE TRIGGER audit AFTER UPDATE ON items REFERENCING NEW TABLE new_rows OLD TABLE old_rows FOR STATEMENT EXECUTE FUNCTION audit_fn()")]
    [InlineData("CREATE TRIGGER audit AFTER INSERT ON items REFERENCING NEW TABLE new_rows FOR ROW EXECUTE FUNCTION audit_fn()")]
    [InlineData("CREATE TRIGGER audit AFTER DELETE ON items REFERENCING OLD TABLE old_rows EXECUTE FUNCTION audit_fn()")]
    [InlineData("CREATE TRIGGER audit BEFORE INSERT ON items FOR ROW WHEN (NEW.id > 0 AND NEW IS NOT NULL) EXECUTE FUNCTION audit_fn()")]
    [InlineData("CREATE CONSTRAINT TRIGGER audit AFTER UPDATE ON items FOR EACH ROW EXECUTE FUNCTION audit_fn()")]
    [InlineData("CREATE CONSTRAINT TRIGGER audit AFTER UPDATE ON items FROM other INITIALLY DEFERRED FOR ROW EXECUTE PROCEDURE audit_fn()")]
    public void ToDefinition_CanonicalTriggersRoundTrip(string sql)
    {
        const string declarations = "CREATE TABLE items (id INT); CREATE TABLE other (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; ";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(declarations + sql), GetSchema(), 0);
        PgTrigger trigger = Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values);

        var reloaded = CreateBuilder();
        reloaded.ProcessStatements(ParseStatements(declarations + trigger.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 0);

        Assert.Equal(trigger, Assert.Single(Assert.Single(reloaded.ToDefinition().Triggers.Values).Values));
    }

    [Theory]
    [InlineData("INSTEAD OF UPDATE OR INSERT ON app.\"Visible\" FOR ROW", true)]
    [InlineData("AFTER UPDATE OF \"Id\" ON app.\"Visible\" WHEN (1 > 0)", false)]
    public void ToDefinition_ViewTriggersResolveForwardReferencesAndRoundTrip(string clauses, bool row)
    {
        const string declarations = """
            CREATE VIEW app."Visible" AS SELECT 1 AS "Id";
            CREATE FUNCTION public.audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            """;

        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            COMMENT ON TRIGGER audit ON app."Visible" IS 'audits the view';
            CREATE TRIGGER audit {clauses} EXECUTE PROCEDURE audit_fn();
            {declarations}
            """), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        PgView view = Assert.Single(definition.Views.Values);
        PgTrigger trigger = Assert.Single(definition.Triggers[view.Name].Values);
        Assert.Equal(view.Name, trigger.OnTable);
        Assert.Equal(row ? TriggerForEachType.Row : TriggerForEachType.Statement, trigger.ForEachType);
        Assert.Equal(view.Name, Assert.IsType<PgCommentTarget.Trigger>(Assert.Single(definition.Comments).Key).Table);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"{declarations}\n{trigger.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()}"), GetSchema(), 1);
        Assert.Equal(definition.Triggers, rebuilt.ToDefinition().Triggers);
    }

    [Fact]
    public void ToDefinition_TriggerWhenComparesIndependentlyOfEmissionParentheses()
    {
        PgTrigger bare = BuildTrigger("NEW.id > 0");
        PgTrigger nested = BuildTrigger("(NEW.id) > 0");
        PgTrigger different = BuildTrigger("NEW.id >= 0");

        Assert.NotEqual(bare.When, nested.When);
        Expression comparisonWhen = Assert.IsType<Expression>(nested.NormalizedWhen, exactMatch: false);
        PgTrigger fallback = nested with { When = comparisonWhen, NormalizedWhen = null };
        Assert.Equal(bare, nested);
        Assert.Equal(bare.GetHashCode(), nested.GetHashCode());
        Assert.Equal(nested, fallback);
        Assert.Equal(nested.GetHashCode(), fallback.GetHashCode());
        Assert.NotEqual(bare, different);
        Assert.Contains("(\"new\".\"id\") > 0", nested.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());

        static PgTrigger BuildTrigger(string condition)
        {
            var builder = CreateBuilder();
            builder.ProcessStatements(ParseStatements($"""
                CREATE TABLE items (id INT);
                CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
                CREATE TRIGGER audit
                    AFTER INSERT ON items
                    FOR ROW WHEN ({condition})
                    EXECUTE FUNCTION audit_fn();
                """), GetSchema(), 0);
            return Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values);
        }
    }

    [Theory]
    [InlineData("INSTEAD OF INSERT ON visible")]
    [InlineData("INSTEAD OF UPDATE OF id ON visible FOR ROW")]
    [InlineData("INSTEAD OF UPDATE ON visible FOR ROW WHEN (TRUE)")]
    [InlineData("AFTER INSERT ON visible FOR ROW")]
    [InlineData("AFTER TRUNCATE ON visible")]
    [InlineData("AFTER UPDATE OF missing ON visible")]
    [InlineData("AFTER INSERT ON visible REFERENCING NEW TABLE new_rows")]
    public void ToDefinition_RejectsInvalidViewTriggersWithSource(string clauses)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE VIEW visible AS SELECT 1 AS id;
            CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            """), GetSchema(), 0);
        var trigger = Assert.IsType<CreateTrigger>(ParseStatement($"CREATE TRIGGER audit {clauses} EXECUTE FUNCTION audit_fn()"));
        builder.ProcessStatements([trigger], GetSchema(), 1);

        var error = Assert.Throws<SqlSyntaxException.InvalidTrigger>(builder.ToDefinition);
        Assert.Equal(new SourceRef(1, trigger.Meta.Start!.Value, trigger.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("parent")]
    [InlineData("child")]
    public void ToDefinition_RejectsRowTransitionTablesOnPartitionedRelations(string relation)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE parent (id INT) PARTITION BY RANGE (id);
            CREATE TABLE child PARTITION OF parent FOR VALUES FROM (0) TO (10);
            CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            CREATE TRIGGER audit AFTER INSERT ON {relation} REFERENCING NEW TABLE rows FOR ROW EXECUTE FUNCTION audit_fn();
            """), GetSchema(), 0);

        Assert.Throws<SqlSyntaxException.InvalidTrigger>(builder.ToDefinition);
    }

    [Fact]
    public void ToDefinition_TriggerDoesNotSkipAnUnsupportedRelationEarlierInSearchPath()
    {
        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier("public"), new Identifier("app")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        const string sql = """
            CREATE MATERIALIZED VIEW items AS SELECT 1 AS id;
            CREATE TABLE app.items (id INT);
            CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            CREATE TRIGGER audit AFTER INSERT ON items EXECUTE FUNCTION audit_fn();
            """;
        builder.ProcessStatements(ParseStatements(sql, sourceId: 2), GetSchema(), 2);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Equal(2, error.ObjectSourceRef?.SourceId);
        Assert.Contains("trigger ON target", error.Clause);
    }

    [Theory]
    [InlineData("INSTEAD OF INSERT ON items FOR ROW")]
    [InlineData("AFTER TRUNCATE ON items FOR ROW")]
    [InlineData("AFTER INSERT ON items REFERENCING OLD TABLE old_rows")]
    [InlineData("AFTER DELETE ON items REFERENCING NEW TABLE new_rows")]
    [InlineData("AFTER TRUNCATE ON items REFERENCING NEW TABLE new_rows")]
    [InlineData("BEFORE INSERT ON items REFERENCING NEW TABLE new_rows")]
    [InlineData("AFTER INSERT OR UPDATE ON items REFERENCING NEW TABLE new_rows")]
    [InlineData("AFTER UPDATE OF id ON items REFERENCING NEW TABLE new_rows")]
    [InlineData("AFTER UPDATE ON items REFERENCING OLD TABLE same_rows NEW TABLE same_rows")]
    [InlineData("AFTER UPDATE ON items REFERENCING OLD TABLE old_rows OLD TABLE other_rows")]
    [InlineData("AFTER UPDATE ON items REFERENCING NEW TABLE new_rows NEW TABLE other_rows")]
    [InlineData("AFTER UPDATE OF missing ON items")]
    [InlineData("AFTER INSERT ON items WHEN (NEW.id > 0)")]
    [InlineData("AFTER DELETE ON items FOR ROW WHEN (NEW.id > 0)")]
    [InlineData("BEFORE INSERT ON items FOR ROW WHEN (NEW.ctid IS NOT NULL)")]
    [InlineData("BEFORE INSERT ON items FOR ROW WHEN (NEW.generated > 0)")]
    [InlineData("BEFORE INSERT ON items FOR ROW WHEN (NEW IS NOT NULL)")]
    [InlineData("AFTER INSERT ON items FOR ROW WHEN (TRUE IN (SELECT TRUE))")]
    [InlineData("AFTER UPDATE ON items FOR ROW WHEN (sum(NEW.id) OVER () > 0)")]
    [InlineData("AFTER UPDATE ON items FOR ROW WHEN (sum(NEW.id) FILTER (WHERE NEW.id > 0) > 0)")]
    [InlineData("AFTER UPDATE ON items FOR ROW WHEN (percentile_cont(0.5) WITHIN GROUP (ORDER BY NEW.id) > 0)")]
    public void ToDefinition_RejectsInvalidTriggerCombinations(string clauses)
    {
        var builder = CreateBuilder();
        var statements = ParseStatements("CREATE TABLE items (id INT, generated INT GENERATED ALWAYS AS (id + 1) STORED); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER audit " + clauses + " EXECUTE FUNCTION audit_fn()");
        builder.ProcessStatements(statements, GetSchema(), 21);

        var exception = Assert.Throws<SqlSyntaxException.InvalidTrigger>(builder.ToDefinition);

        Assert.Equal("audit", exception.Trigger.Name);
        Assert.Equal(new SourceRef(21, statements[^1].Meta.Start!.Value, statements[^1].Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("BEFORE INSERT ON items FOR ROW")]
    [InlineData("AFTER INSERT ON items")]
    [InlineData("AFTER TRUNCATE ON items FOR ROW")]
    [InlineData("AFTER UPDATE ON items NOT DEFERRABLE INITIALLY DEFERRED FOR ROW")]
    [InlineData("AFTER UPDATE ON items REFERENCING NEW TABLE new_rows FOR ROW")]
    public void ToDefinition_RejectsInvalidConstraintTriggers(string clauses)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE CONSTRAINT TRIGGER audit " + clauses + " EXECUTE FUNCTION audit_fn()"), GetSchema(), 22);

        var exception = Assert.Throws<SqlSyntaxException.InvalidTrigger>(builder.ToDefinition);

        Assert.Equal(22, exception.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("AFTER INSERT OR INSERT ON items")]
    [InlineData("AFTER UPDATE OF id, ID ON items")]
    public void ToDefinition_RejectsDuplicateTriggerAttributes(string clauses)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER audit " + clauses + " EXECUTE FUNCTION audit_fn()"), GetSchema(), 23);

        var exception = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(builder.ToDefinition);

        Assert.Equal(23, exception.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void ToDefinition_TriggerNamesAreScopedToTablesNotSchemas()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE audit (id INT); CREATE TABLE other (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER audit AFTER INSERT ON audit EXECUTE FUNCTION audit_fn(); CREATE TRIGGER audit AFTER INSERT ON other EXECUTE FUNCTION audit_fn(); CREATE TRIGGER \"Audit\" AFTER INSERT ON audit EXECUTE FUNCTION audit_fn()"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(2, definition.Triggers.Count);
        ObjectIdentifier auditTable = Assert.Single(definition.Tables.Values, table => table.Name.Name == "audit").Name;
        ObjectIdentifier otherTable = Assert.Single(definition.Tables.Values, table => table.Name.Name == "other").Name;
        DatabaseComponentDict<PgTrigger> auditTriggers = definition.Triggers[auditTable];
        Assert.Same(auditTriggers, definition.Triggers[new ObjectIdentifier("AUDIT", auditTable.Schema, QuoteStyle.None)]);
        Assert.Equal(2, auditTriggers.Count);
        Assert.Equal("audit", auditTriggers[new Identifier("AUDIT")].Name.Name);
        Assert.Equal("Audit", auditTriggers[new Identifier("Audit", QuoteStyle.Ansi)].Name.Name);
        Assert.Equal("audit", Assert.Single(definition.Triggers[otherTable].Values).Name.Name);
    }

    [Fact]
    public void ToDefinition_TriggerGroupsAreOrderIndependentAndOmitTablesWithoutTriggers()
    {
        const string declarations = "CREATE TABLE items (id INT); CREATE TABLE other (id INT); CREATE TABLE unused (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; ";
        string[] statements =
        [
            "CREATE TRIGGER first AFTER INSERT ON items EXECUTE FUNCTION audit_fn()",
            "CREATE TRIGGER second AFTER UPDATE ON items EXECUTE FUNCTION audit_fn()",
            "CREATE TRIGGER first AFTER INSERT ON other EXECUTE FUNCTION audit_fn()"
        ];
        var builder = CreateBuilder();
        var reversed = CreateBuilder();
        builder.ProcessStatements(ParseStatements(declarations + string.Join("; ", statements)), GetSchema(), 0);
        reversed.ProcessStatements(ParseStatements(declarations + string.Join("; ", statements.Reverse())), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(definition.Triggers, reversed.ToDefinition().Triggers);
        Assert.Equal(2, definition.Triggers.Count);
        ObjectIdentifier unusedTable = Assert.Single(definition.Tables.Values, table => table.Name.Name == "unused").Name;
        Assert.False(definition.Triggers.ContainsKey(unusedTable));
    }

    [Fact]
    public void ToDefinition_RejectsDuplicateTriggerNamesOnSameTable()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER audit AFTER INSERT ON items EXECUTE FUNCTION audit_fn(); CREATE TRIGGER AUDIT AFTER UPDATE ON items EXECUTE FUNCTION audit_fn()"), GetSchema(), 24);

        var exception = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Equal(24, exception.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE FUNCTION audit_fn() RETURNS INT RETURN 1")]
    [InlineData("CREATE FUNCTION audit_fn(value INT) RETURNS trigger LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION audit_fn() RETURNS SETOF trigger LANGUAGE plpgsql AS 'opaque'")]
    [InlineData("CREATE FUNCTION audit_fn() RETURNS void LANGUAGE plpgsql AS 'opaque'")]
    public void ToDefinition_RejectsInvalidTriggerFunctionSignatures(string function)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id INT);

            {function};

            CREATE TRIGGER audit
            AFTER INSERT ON items
            EXECUTE FUNCTION audit_fn()
            """), GetSchema(), 25);

        Assert.Throws<SqlSyntaxException.InvalidTrigger>(builder.ToDefinition);
    }

    [Fact]
    public void ToDefinition_ReportsMissingTriggerFunctionWithLocation()
    {
        const string sql = "CREATE TABLE items (id INT); CREATE TRIGGER audit AFTER INSERT ON items EXECUTE FUNCTION missing()";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql, sourceId: 26), GetSchema(), 26);

        var exception = Assert.Throws<SqlSyntaxException.TriggerFunctionNotFound>(builder.ToDefinition);

        Assert.Equal("missing", exception.Function.ToSql());
        Assert.Equal(26, exception.ObjectSourceRef?.SourceId);
        Assert.Equal(sql.IndexOf("missing", StringComparison.Ordinal), exception.ObjectSourceRef?.Start);
    }

    [Theory]
    [InlineData("CREATE TRIGGER audit AFTER INSERT ON missing EXECUTE FUNCTION audit_fn()")]
    [InlineData("CREATE CONSTRAINT TRIGGER audit AFTER INSERT ON items FROM missing FOR ROW EXECUTE FUNCTION audit_fn()")]
    public void ToDefinition_ReportsMissingTriggerRelationsWithLocation(string trigger)
    {
        string sql = "CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; " + trigger;
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql, sourceId: 27), GetSchema(), 27);

        var exception = Assert.Throws<SqlSyntaxException.TriggerRelationNotFound>(builder.ToDefinition);

        Assert.Equal("missing", exception.Relation.ToSql());
        Assert.Equal(27, exception.ObjectSourceRef?.SourceId);
        Assert.Equal(sql.IndexOf("missing", StringComparison.Ordinal), exception.ObjectSourceRef?.Start);
    }

    [Fact]
    public void ToDefinition_RejectsAViewAsTheReferencedRelationOfAConstraintTrigger()
    {
        const string sql = """
            CREATE TABLE items (id INT);
            CREATE VIEW visible AS SELECT id FROM items;
            CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            CREATE CONSTRAINT TRIGGER audit AFTER INSERT ON items FROM visible FOR ROW EXECUTE FUNCTION audit_fn()
            """;
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql, sourceId: 27), GetSchema(), 27);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Contains("trigger FROM target", error.Clause);
        Assert.Equal(sql.LastIndexOf("visible", StringComparison.Ordinal), error.ObjectSourceRef?.Start);
    }

    [Fact]
    public void ToDefinition_TriggersFollowConfiguredSearchPathAndQuotedCase()
    {
        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier("app"), new Identifier("public")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("CREATE TABLE public.items (other INT); CREATE TABLE app.items (id INT); CREATE FUNCTION public.audit_fn() RETURNS INT RETURN 1; CREATE FUNCTION app.audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER \"Audit\" AFTER UPDATE OF id ON items EXECUTE FUNCTION audit_fn()"), GetSchema(), 0);

        PgTrigger trigger = Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values);

        Assert.Equal("Audit", trigger.Name.Name);
        Assert.Equal("app", trigger.Name.Schema.Name);
        Assert.Equal("app", trigger.OnTable.Schema.Name);
        Assert.Equal("app", trigger.FunctionName.Schema.Name);
    }

    [Fact]
    public void ToDefinition_TriggersLookUpOnlyTheZeroInputOverload()
    {
        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier("app"), new Identifier("public")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE app.items (id INT);
            CREATE TRIGGER audit AFTER INSERT ON items EXECUTE FUNCTION audit_fn('trigger argument');
            CREATE FUNCTION app.audit_fn(value INT DEFAULT 1) RETURNS INT LANGUAGE sql AS 'opaque';
            CREATE FUNCTION public.audit_fn(value TEXT) RETURNS TEXT LANGUAGE sql AS 'opaque';
            CREATE FUNCTION public.audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'
            """), GetSchema(), 0);

        PgTrigger trigger = Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values);

        Assert.Equal("public", trigger.FunctionName.Schema.Name);
        Assert.Equal("trigger argument", Assert.Single(trigger.Arguments));
    }

    [Fact]
    public void ToDefinition_ConstraintTriggerResolvesDefaultDeferrability()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE CONSTRAINT TRIGGER immediate AFTER UPDATE ON items FOR EACH ROW EXECUTE FUNCTION audit_fn(); CREATE CONSTRAINT TRIGGER deferred AFTER UPDATE ON items INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION audit_fn()"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        DatabaseComponentDict<PgTrigger> triggers = Assert.Single(definition.Triggers.Values);
        Assert.Equal(new PgTriggerConstraintOptions(null, false, false), triggers[new Identifier("immediate")].ConstraintOptions);
        Assert.Equal(new PgTriggerConstraintOptions(null, true, true), triggers[new Identifier("deferred")].ConstraintOptions);
    }

    [Fact]
    public void ToDefinition_TriggerArgumentQuotingIsLosslessAndSafe()
    {
        ObjectIdentifier table = ObjectIdentifier.FromStrings("catalog", "public", "items");
        string[] arguments = ["", "''", "x'); DROP TABLE items; --", "a\\'b", "MixedCase"];
        var original = new PgTrigger(ObjectIdentifier.FromStrings("catalog", "public", "audit"), table,
            TriggerTime.After, [new TriggerEvent.Insert()], ObjectIdentifier.FromStrings("catalog", "public", "audit_fn"), [.. arguments]);
        var builder = CreateBuilder();
        var statements = ParseStatements("CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; " + original.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());

        builder.ProcessStatements(statements, GetSchema(), 0);

        Assert.Equal(3, statements.Count);
        Assert.Equal(arguments, Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values).Arguments);
    }

    [Theory]
    [InlineData("empty events")]
    [InlineData("empty UPDATE OF")]
    [InlineData("empty REFERENCING")]
    [InlineData("OR REPLACE CONSTRAINT")]
    [InlineData("OR ALTER")]
    [InlineData("wrong body")]
    [InlineData("qualified name")]
    [InlineData("IF NOT EXISTS")]
    [InlineData("long argument")]
    [InlineData("boolean argument")]
    [InlineData("unsupported WHEN")]
    [InlineData("function without argument list")]
    public void ToDefinition_ValidatesManuallyConstructedTriggerSyntax(string scenario)
    {
        var statements = ParseStatements("CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER audit AFTER INSERT ON items EXECUTE FUNCTION audit_fn()");
        var original = Assert.IsType<CreateTrigger>(statements[^1]);
        var execute = Assert.IsType<PgTriggerExecute>(original.Body);
        CreateTrigger trigger = scenario switch
        {
            "empty events" => original with { Events = [] },
            "empty UPDATE OF" => original with { Events = [new TriggerEvent.Update([])] },
            "empty REFERENCING" => original with { PgOptions = new PgStatementTriggerOptions { TransitionRelations = [] } },
            "OR REPLACE CONSTRAINT" => original with
            {
                PgOptions = new PgStatementTriggerOptions { ConstraintOptions = new PgTriggerConstraint(null, null, null) },
                CreateOrLabel = CreateOrLabel.OrReplace,
                ExecutionQuantifier = new TriggerExecutionQuantifier.ForEach(TriggerForEachType.Row)
            },
            "OR ALTER" => original with { CreateOrLabel = CreateOrLabel.OrAlter },
            "wrong body" => original with { Body = new Return(new LiteralValue(new Value.Number("1", false))) },
            "qualified name" => original with { Name = new ObjectName([new Identifier("public"), new Identifier("audit")]) },
            "IF NOT EXISTS" => original with { IfNotExists = true },
            "long argument" => original with { Body = execute with { Arguments = [new PgStatementTriggerArgument.Literal(new Value.Number("1", true))] } },
            "boolean argument" => original with { Body = execute with { Arguments = [new PgStatementTriggerArgument.Literal(new Value.Boolean(true))] } },
            "unsupported WHEN" => original with { PgOptions = new PgStatementTriggerOptions { When = new Wildcard() } },
            "function without argument list" => original with
            {
                PgOptions = new PgStatementTriggerOptions
                {
                    When = new FunctionCall(new ObjectName(new Identifier("allowed"))) { Arguments = new FunctionArguments.None() }
                }
            },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        statements[^1] = trigger;
        var builder = CreateBuilder();
        builder.ProcessStatements(statements, GetSchema(), 28);

        var exception = Assert.Throws<SqlSyntaxException.InvalidTrigger>(builder.ToDefinition);

        Assert.Equal(28, exception.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void ToDefinition_MissingManualTriggerReferencesUseStatementSource(bool missingFunction, bool qualified)
    {
        var statements = ParseStatements("CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER audit AFTER INSERT ON items EXECUTE FUNCTION audit_fn()");
        var original = Assert.IsType<CreateTrigger>(statements[^1]);
        var missing = new ObjectName(qualified ? [new Identifier("public"), new Identifier("missing")] : [new Identifier("missing")]);
        statements[^1] = missingFunction
            ? original with { Body = Assert.IsType<PgTriggerExecute>(original.Body) with { FunctionName = missing } }
            : original with { TableName = missing };
        var builder = CreateBuilder();
        builder.ProcessStatements(statements, GetSchema(), 29);

        var exception = Assert.ThrowsAny<SourcedException>(builder.ToDefinition);

        Assert.Equal(missingFunction ? typeof(SqlSyntaxException.TriggerFunctionNotFound) : typeof(SqlSyntaxException.TriggerRelationNotFound), exception.GetType());
        Assert.Equal(new SourceRef(29, original.Meta.Start!.Value, original.Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("$arg$it's unchanged$arg$", "it's unchanged")]
    [InlineData("E'it\\'s\\n\\u00e9'", "it's\n\u00e9")]
    [InlineData("U&'it''s!000a!00e9' UESCAPE '!'", "it's\n\u00e9")]
    [InlineData("U&\"it\\0027s\"", "it's")]
    public void ToDefinition_ResolvesQuotedTriggerArguments(string literal, string expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER audit AFTER INSERT ON items EXECUTE FUNCTION audit_fn({literal})"), GetSchema(), 0);

        PgTrigger trigger = Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values);

        Assert.Equal([expected], trigger.Arguments);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE FUNCTION audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; " + trigger.ToCreateStatement(includeSchema: true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 0);
        Assert.Equal(trigger.Arguments, Assert.Single(Assert.Single(rebuilt.ToDefinition().Triggers.Values).Values).Arguments);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void TriggerModel_ReportsRelationAndFunctionDependenciesWithoutPseudoRows(bool hasFrom, bool includeReferences, bool hasWhen)
    {
        ObjectIdentifier table = ObjectIdentifier.FromStrings("catalog", "public", "items");
        var trigger = new PgTrigger(ObjectIdentifier.FromStrings("catalog", "public", "audit"), table,
            TriggerTime.After, [new TriggerEvent.Update()], ObjectIdentifier.FromStrings("catalog", "public", "audit_fn"), [])
        {
            ForEachType = TriggerForEachType.Row,
            ConstraintOptions = hasFrom ? new PgTriggerConstraintOptions(ObjectIdentifier.FromStrings("catalog", "public", "parent"), false, false) : null,
            When = hasWhen ? ParseExpression("util.allowed(NEW.id)") : null
        };
        var context = new ReferencedItemsManager { Filters = includeReferences ? ObjectNameFilters.All : ObjectNameFilters.None };

        var references = trigger.GetReferencedItems(context).OfType<ItemRef.ObjectNameRef>().ToArray();

        string[] expected = includeReferences
            ? hasFrom ? ["public.items", "public.parent", "public.audit_fn"] : ["public.items", "public.audit_fn"]
            : [];
        Assert.Equal(hasWhen && includeReferences ? [.. expected, "util.allowed"] : expected, references.Select(reference => reference.Name.ToSql()));
        Assert.Equal(expected, trigger.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).GetReferencedItems(context).OfType<ItemRef.ObjectNameRef>().Select(reference => reference.Name.ToSql()));
        if (hasFrom)
        {
            Assert.Equal("parent", trigger.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).PgOptions!.ConstraintOptions!.FromTable!.ToSql());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProcessStatements_RejectsIncompleteStatementMetadata(bool hasStart)
    {
        Statement statement = Assert.Single(ParseStatements("CREATE TABLE items (id INT)"));
        statement = statement with { Meta = new MetaData { Start = hasStart ? 0 : null, End = hasStart ? null : 27 } };
        var builder = CreateBuilder();

        var exception = Assert.Throws<InvalidOperationException>(() => builder.ProcessStatements([statement], GetSchema(), 0));

        Assert.Contains("missing source position metadata", exception.Message);
    }

    [Theory]
    [InlineData("CREATE TYPE mood AS ENUM ('happy')")]
    [InlineData("CREATE DOMAIN mood AS INT")]
    public void ToDefinition_RejectsIndexOnCustomType(string declaration)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(declaration + "; CREATE INDEX ix ON mood (id)"), GetSchema(), 30);

        var exception = Assert.Throws<SqlSyntaxException.CreateIndexUnknownTable>(builder.ToDefinition);

        Assert.Equal(30, exception.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void Indexes_DoNotSkipAnUnsupportedRelationEarlierInSearchPath()
    {
        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier("public"), new Identifier("app")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE VIEW items AS SELECT 1 AS id;
            CREATE TABLE app.items (id INT);
            """), GetSchema(), 0);
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items (id)"));
        builder.ProcessStatements([index], GetSchema(), 1);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Equal(new SourceRef(1, index.Meta.Start!.Value, index.Meta.End!.Value), error.ObjectSourceRef);
        Assert.Contains("CREATE INDEX on unsupported relation", error.Clause);
    }

    [Fact]
    public void ToDefinition_ResolvesCommentsAfterTheirTargetsAcrossFiles()
    {
        var builder = CreateBuilder();
        string body1 = """
        COMMENT ON TABLE items IS 'table';
        COMMENT ON COLUMN items.id IS 'column';
        COMMENT ON FUNCTION f(IN arg INTEGER, OUT result TEXT) IS 'function';
        COMMENT ON PROCEDURE p() IS 'procedure';
        COMMENT ON INDEX ix IS 'index';
        COMMENT ON TYPE mood IS 'type';
        COMMENT ON DOMAIN label IS 'domain';
        COMMENT ON TRIGGER audit ON items IS 'trigger';
        COMMENT ON MATERIALIZED VIEW totals IS 'materialized view'
        """;
        builder.ProcessStatements(ParseStatements(body1), GetSchema(), 31);
        string body2 = """
        CREATE TABLE items (id INT);
        CREATE INDEX ix ON items (id);
        CREATE TYPE mood AS ENUM ('happy');
        CREATE DOMAIN label AS TEXT;
        CREATE FUNCTION f(IN arg INT, OUT result TEXT) LANGUAGE SQL AS 'opaque';
        CREATE PROCEDURE p() LANGUAGE SQL AS 'opaque';
        CREATE FUNCTION fire() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
        CREATE TRIGGER audit AFTER INSERT ON items EXECUTE FUNCTION fire();
        CREATE MATERIALIZED VIEW totals AS SELECT 1 AS id
        """;
        builder.ProcessStatements(ParseStatements(body2), GetSchema(), 32);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(9, definition.Comments.Count);
        var materializedView = Assert.IsType<PgCommentTarget.DatabaseObject>(
            Assert.Single(definition.Comments, comment => comment.Value == "materialized view").Key);
        Assert.Equal(PgCommentObjectType.MaterializedView, materializedView.ObjectType);
        Assert.Equal("totals", materializedView.Name.Name);
        KeyValuePair<PgCommentTarget, string> column = Assert.Single(definition.Comments, comment => comment.Key is PgCommentTarget.Column);
        Assert.Equal("column", column.Value);
        Assert.Equal("COMMENT ON COLUMN \"public\".\"items\".\"id\" IS 'column'", new CommentOn(column.Key.ToStatementTarget(), new Value.SingleQuotedString(column.Value)).ToSql());
    }

    [Theory]
    [InlineData("COMMENT ON TABLE items IS 'one'", "COMMENT ON TABLE public.items IS 'two'")]
    [InlineData("COMMENT ON COLUMN items.id IS 'one'", "COMMENT ON COLUMN public.items.id IS 'one'")]
    [InlineData("COMMENT ON VIEW visible IS 'one'", "COMMENT ON VIEW public.visible IS NULL")]
    [InlineData("COMMENT ON TABLE items IS NULL", "COMMENT ON TABLE items IS 'two'")]
    [InlineData("COMMENT ON TABLE items IS NULL", "COMMENT ON TABLE public.items IS NULL")]
    [InlineData("COMMENT ON TABLE items IS ''", "COMMENT ON TABLE public.items IS NULL")]
    [InlineData("COMMENT ON TABLE items IS ''", "COMMENT ON TABLE items IS 'two'")]
    [InlineData("COMMENT ON FUNCTION f IS 'one'", "COMMENT ON FUNCTION public.f(INT) IS 'two'")]
    [InlineData("COMMENT ON DOMAIN label IS 'one'", "COMMENT ON TYPE label IS 'two'")]
    public void ToDefinition_RejectsDuplicateResolvedCommentTargets(string first, string second)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id INT);
            CREATE VIEW visible AS SELECT 1 AS id;
            CREATE FUNCTION f(arg INT) RETURNS INT RETURN arg;
            CREATE DOMAIN label AS TEXT;
            {first}
            """), GetSchema(), 33);
        builder.ProcessStatements(ParseStatements(second), GetSchema(), 34);

        var exception = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Equal(34, exception.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("COMMENT ON TABLE absent IS NULL")]
    [InlineData("COMMENT ON TABLE absent IS ''")]
    [InlineData("COMMENT ON COLUMN items.absent IS 'missing'")]
    [InlineData("COMMENT ON COLUMN absent.id IS 'missing'")]
    [InlineData("COMMENT ON VIEW absent IS 'missing'")]
    [InlineData("COMMENT ON VIEW items IS 'wrong kind'")]
    [InlineData("COMMENT ON MATERIALIZED VIEW absent IS 'missing'")]
    [InlineData("COMMENT ON MATERIALIZED VIEW items IS 'wrong kind'")]
    [InlineData("COMMENT ON FUNCTION absent() IS 'missing'")]
    [InlineData("COMMENT ON FUNCTION f(TEXT) IS 'wrong signature'")]
    [InlineData("COMMENT ON PROCEDURE f(INT) IS 'wrong kind'")]
    [InlineData("COMMENT ON TYPE absent IS 'missing'")]
    [InlineData("COMMENT ON DOMAIN items IS 'wrong kind'")]
    [InlineData("COMMENT ON INDEX absent IS 'missing'")]
    [InlineData("COMMENT ON TRIGGER absent ON items IS 'missing'")]
    public void ToDefinition_RejectsMissingCommentTargetsWithSource(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE FUNCTION f(arg INT) RETURNS INT RETURN arg;", sourceId: 35), GetSchema(), 35);
        builder.ProcessStatements(ParseStatements(sql, sourceId: 36), GetSchema(), 36);

        var exception = Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(builder.ToDefinition);

        Assert.Equal(36, exception.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void ToDefinition_NullAndEmptyCommentsAreAbsentButWhitespaceIsPreserved()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("COMMENT ON TABLE items IS NULL; COMMENT ON COLUMN items.id IS ''; COMMENT ON COLUMN items.label IS ' '; CREATE TABLE items (id INT, label TEXT)"), GetSchema(), 37);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(" ", Assert.Single(definition.Comments).Value);
        Assert.IsType<PgCommentTarget.Column>(Assert.Single(definition.Comments).Key);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("it\\'s\\n\\xC3\\xA9", "it's\n\u00e9")]
    [InlineData("it\\'; DROP TABLE items; --", "it'; DROP TABLE items; --")]
    public void ToDefinition_ResolvesEscapeStringComments(string raw, string expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT); COMMENT ON TABLE items IS E'{raw}'"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        Assert.Single(definition.Tables.Values);
        if (expected.Length == 0)
        {
            Assert.Empty(definition.Comments);
        }
        else
        {
            Assert.Equal(expected, Assert.Single(definition.Comments).Value);
        }
    }

    [Theory]
    [InlineData("U&''", "")]
    [InlineData("U&'it''s!000a!00e9' UESCAPE '!'", "it's\n\u00e9")]
    [InlineData("U&'it\\0027; DROP TABLE items; --'", "it'; DROP TABLE items; --")]
    public void ToDefinition_ResolvesUnicodeStringCommentsAndIdentifierTargets(string literal, string expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT); COMMENT ON TABLE U&\"it\\0065ms\" IS {literal}"), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();

        Assert.Single(definition.Tables.Values);
        if (expected.Length == 0)
        {
            Assert.Empty(definition.Comments);
        }
        else
        {
            Assert.Equal(expected, Assert.Single(definition.Comments).Value);
            var comment = new CommentOn(Assert.Single(definition.Comments).Key.ToStatementTarget(), new Value.SingleQuotedString(expected.Replace("'", "''", StringComparison.Ordinal)));
            var rebuilt = CreateBuilder();
            rebuilt.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); " + comment.ToSql()), GetSchema(), 0);
            Assert.Equal(expected, Assert.Single(rebuilt.ToDefinition().Comments).Value);
        }
    }

    [Fact]
    public void ToDefinition_CommentsFollowSearchPathAndPreserveQuotedCase()
    {
        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier("app"), new Identifier("public")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("COMMENT ON TABLE items IS 'app'; COMMENT ON TABLE public.items IS 'public'; COMMENT ON COLUMN items.ID IS 'lower'; COMMENT ON COLUMN items.\"ID\" IS 'upper'; CREATE TABLE public.items (other INT); CREATE TABLE app.items (id INT, \"ID\" INT)"), GetSchema(), 38);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(4, definition.Comments.Count);
        Assert.Equal("app", Assert.IsType<PgCommentTarget.DatabaseObject>(Assert.Single(definition.Comments, comment => comment.Value == "app").Key).Name.Schema.Name);
        Assert.Equal("id", Assert.IsType<PgCommentTarget.Column>(Assert.Single(definition.Comments, comment => comment.Value == "lower").Key).Name.Name);
        Assert.Equal("ID", Assert.IsType<PgCommentTarget.Column>(Assert.Single(definition.Comments, comment => comment.Value == "upper").Key).Name.Name);
    }

    [Theory]
    [InlineData("VARCHAR(20)", "VARCHAR")]
    [InlineData("NUMERIC(10,2)", "DECIMAL")]
    [InlineData("CHAR(10)", "BPCHAR")]
    [InlineData("BIT(8)", "BIT")]
    [InlineData("BIT VARYING(8)", "BIT VARYING")]
    [InlineData("TIME", "TIME WITHOUT TIME ZONE")]
    [InlineData("TIMESTAMP WITH TIME ZONE", "TIMESTAMP WITH TIME ZONE")]
    [InlineData("TIMESTAMP(3)", "TIMESTAMP WITHOUT TIME ZONE")]
    [InlineData("TIME(3) WITH TIME ZONE", "TIME WITH TIME ZONE")]
    [InlineData("INTERVAL DAY TO SECOND(3)", "INTERVAL")]
    [InlineData("INT[][]", "INT[]")]
    [InlineData("label[]", "public.label[]")]
    [InlineData("anyelement", "ANYELEMENT")]
    [InlineData("anyarray", "ANYARRAY")]
    [InlineData("anycompatiblearray", "ANYCOMPATIBLEARRAY")]
    public void ToDefinition_CommentRoutineSignaturesUseInputTypeIdentity(string declared, string requested)
    {
        string statements = $"""
        COMMENT ON FUNCTION f(IN ignored {requested}, OUT ignored TEXT) IS 'routine';
        CREATE DOMAIN label AS INT;
        CREATE FUNCTION f(IN value {declared}, OUT result TEXT)
        LANGUAGE SQL AS 'opaque'
        """;
        var builder = CreateBuilder();

        builder.ProcessStatements(ParseStatements(statements), GetSchema(), 39);

        PgDefinition definition = builder.ToDefinition();
        KeyValuePair<PgCommentTarget, string> comment = Assert.Single(definition.Comments);

        var routine = Assert.IsType<PgCommentTarget.Routine>(comment.Key);
        Assert.Single(routine.ArgumentTypes);
        var roundTripBuilder = CreateBuilder();
        roundTripBuilder.ProcessStatements(ParseStatements($"CREATE DOMAIN label AS INT; CREATE FUNCTION f(IN value {declared}, OUT result TEXT) LANGUAGE SQL AS 'opaque'; " + new CommentOn(routine.ToStatementTarget(), new Value.SingleQuotedString(comment.Value)).ToSql()), GetSchema(), 40);
        Assert.Equal(definition.Comments, roundTripBuilder.ToDefinition().Comments);
    }

    [Fact]
    public void ToDefinition_CommentsDistinguishZeroInputAndTypedOverloads()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            COMMENT ON FUNCTION f() IS 'zero inputs';
            COMMENT ON FUNCTION f(IN arg INTEGER, OUT result TEXT) IS 'integer input';
            CREATE FUNCTION f(value INT DEFAULT 1) RETURNS INT LANGUAGE sql AS 'opaque';
            CREATE FUNCTION f() RETURNS INT LANGUAGE sql AS 'opaque'
            """), GetSchema(), 39);

        PgDefinition definition = builder.ToDefinition();

        var zero = Assert.IsType<PgCommentTarget.Routine>(Assert.Single(definition.Comments, entry => entry.Value == "zero inputs").Key);
        var typed = Assert.IsType<PgCommentTarget.Routine>(Assert.Single(definition.Comments, entry => entry.Value == "integer input").Key);
        Assert.Empty(zero.ArgumentTypes);
        Assert.IsType<DataType.Int>(Assert.Single(typed.ArgumentTypes));
    }

    [Theory]
    [InlineData("public")]
    [InlineData("app")]
    public void ToDefinition_ReportsAmbiguousCommentOnOverloadedRoutineWithoutSignature(string secondSchema)
    {
        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier("app"), new Identifier("public")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION app.f(value INT) RETURNS INT LANGUAGE sql AS 'opaque';
            CREATE FUNCTION {secondSchema}.f(value TEXT) RETURNS INT LANGUAGE sql AS 'opaque'
            """), GetSchema(), 0);
        builder.ProcessStatements(ParseStatements("COMMENT ON FUNCTION f IS 'ambiguous'", sourceId: 39), GetSchema(), 39);

        var exception = Assert.Throws<SqlSyntaxException.AmbiguousRoutine>(builder.ToDefinition);

        Assert.Equal(39, exception.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void ToDefinition_CommentsOnSameNamedTriggersOnDifferentTablesAreDistinct()
    {
        string statements = """
        COMMENT ON TRIGGER audit ON first IS 'first';
        COMMENT ON TRIGGER audit ON second IS 'second';

        CREATE TABLE first (id INT);
        CREATE TABLE second (id INT);

        CREATE FUNCTION fire()
            RETURNS trigger LANGUAGE plpgsql AS 'opaque';
        CREATE TRIGGER audit
            AFTER INSERT ON first
            EXECUTE FUNCTION fire();
        CREATE TRIGGER audit
            AFTER INSERT ON second
            EXECUTE FUNCTION fire()
        """;
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(statements), GetSchema(), 41);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(2, definition.Comments.Count);
        Assert.All(definition.Comments, comment => Assert.Equal(comment.Value, Assert.IsType<PgCommentTarget.Trigger>(comment.Key).Table.Name));
    }

    [Theory]
    [InlineData("VIEW app.\"Visible\"", "VIEW \"app\".\"Visible\"", "CREATE VIEW app.\"Visible\" AS SELECT 1 AS id")]
    [InlineData("COLUMN app.\"Visible\".\"Id\"", "COLUMN \"app\".\"Visible\".\"Id\"", "CREATE VIEW app.\"Visible\" (\"Id\") AS SELECT 1")]
    [InlineData("COLUMN app.summary.total", "COLUMN \"app\".\"summary\".\"total\"", "CREATE MATERIALIZED VIEW app.summary AS SELECT 1 AS total")]
    [InlineData("COLUMN app.pair.\"Right\"", "COLUMN \"app\".\"pair\".\"Right\"", "CREATE TYPE app.pair AS (\"Right\" INT)")]
    public void ToDefinition_ResolvesViewAndCompositeCommentsBeforeDeclarations(string target, string canonicalTarget, string declaration)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"COMMENT ON {target} IS 'it''s documented'"), GetSchema(), 42);
        builder.ProcessStatements(ParseStatements(declaration), GetSchema(), 43);

        PgDefinition definition = builder.ToDefinition();
        KeyValuePair<PgCommentTarget, string> comment = Assert.Single(definition.Comments);
        string emitted = new CommentOn(comment.Key.ToStatementTarget(), Value.SingleQuotedString.FromDecoded(comment.Value)).ToSql();
        Assert.Equal($"COMMENT ON {canonicalTarget} IS 'it''s documented'", emitted);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"{declaration}; {emitted}"), GetSchema(), 44);
        Assert.Equal(definition.Comments, rebuilt.ToDefinition().Comments);
    }

    [Theory]
    [InlineData("COMMENT ON VIEW item IS 'wrong kind'", "CREATE TABLE item (id INT); CREATE VIEW app.item AS SELECT 1 AS id")]
    [InlineData("COMMENT ON COLUMN item.id IS 'wrong relation'", "CREATE VIEW item AS SELECT 1 AS other; CREATE TABLE app.item (id INT)")]
    [InlineData("COMMENT ON DOMAIN item IS 'wrong kind'", "CREATE TYPE item AS ENUM ('other'); CREATE DOMAIN app.item AS INT")]
    public void ToDefinition_CommentTargetsDoNotSkipEarlierSearchPathMatches(string comment, string declarations)
    {
        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier("public"), new Identifier("app")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements(comment), GetSchema(), 42);
        builder.ProcessStatements(ParseStatements(declarations), GetSchema(), 43);

        var error = Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(builder.ToDefinition);
        Assert.Equal(42, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("'it''s'", "it's")]
    [InlineData("'it''''s'", "it''s")]
    [InlineData("$tag$it''s; opaque$tag$", "it''s; opaque")]
    [InlineData("$$NULL$$", "NULL")]
    [InlineData("$$text$$", "text")]
    public void ToDefinition_DecodesCommentLiteralValues(string literal, string expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"COMMENT ON TABLE items IS {literal}; CREATE TABLE items (id INT)"), GetSchema(), 43);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(expected, Assert.Single(definition.Comments).Value);
    }

    [Theory]
    [InlineData("number")]
    [InlineData("boolean")]
    [InlineData("national string")]
    [InlineData("hex string")]
    public void ToDefinition_RejectsInvalidManualCommentValues(string scenario)
    {
        Value value = scenario switch
        {
            "number" => new Value.Number("1", false),
            "boolean" => new Value.Boolean(true),
            "national string" => new Value.NationalStringLiteral("text"),
            "hex string" => new Value.HexString("1234"),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        var comment = Assert.IsType<CommentOn>(ParseStatement("COMMENT ON TABLE items IS NULL")) with { Comment = value };
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT)"), GetSchema(), 44);
        builder.ProcessStatements([comment], GetSchema(), 45);

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);

        Assert.Equal(45, exception.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void ToDefinition_ResolvesCommentsOnTableRowTypesAndIndexesPastOtherEntries()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE INDEX first_ix ON items (id); CREATE INDEX second_ix ON items (id); COMMENT ON TYPE items IS 'row type'; COMMENT ON INDEX second_ix IS 'index'"), GetSchema(), 46);

        PgDefinition definition = builder.ToDefinition();

        var type = Assert.IsType<PgCommentTarget.DatabaseObject>(Assert.Single(definition.Comments, comment => comment.Value == "row type").Key);
        Assert.Equal(PgCommentObjectType.Type, type.ObjectType);
        Assert.Equal("items", type.Name.Name);
        var index = Assert.IsType<PgCommentTarget.DatabaseObject>(Assert.Single(definition.Comments, comment => comment.Value == "index").Key);
        Assert.Equal(PgCommentObjectType.Index, index.ObjectType);
        Assert.Equal("second_ix", index.Name.Name);
    }

    [Theory]
    [InlineData("COMMENT ON TABLE absent IS 'missing'")]
    [InlineData("COMMENT ON COLUMN id IS 'unqualified'")]
    [InlineData("COMMENT ON INDEX missing_ix IS 'missing'")]
    [InlineData("COMMENT ON DOMAIN mood IS 'not a domain'")]
    [InlineData("COMMENT ON TRIGGER absent ON items IS 'missing'")]
    public void ToDefinition_RejectsUnresolvedCommentTargetsAfterSearchingExistingObjects(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE INDEX ix ON items (id); CREATE TYPE mood AS ENUM ('happy'); CREATE FUNCTION fire() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER audit AFTER INSERT ON items EXECUTE FUNCTION fire()"), GetSchema(), 47);
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 48);

        var exception = Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(builder.ToDefinition);

        Assert.Equal(48, exception.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void ToDefinition_RejectsNonRoutineKindOnManuallyConstructedRoutineCommentTarget()
    {
        var parsed = Assert.IsType<CommentOn>(ParseStatement("COMMENT ON FUNCTION f() IS 'routine'"));
        var target = Assert.IsType<PgStatementCommentTarget.Routine>(parsed.Target);
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE FUNCTION f() RETURNS INT RETURN 0"), GetSchema(), 47);
        builder.ProcessStatements([parsed with { Target = target with { ObjectType = PgCommentObjectType.Table } }], GetSchema(), 48);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);

        Assert.Equal("COMMENT ON routine kind TABLE", error.Clause);
        Assert.Equal(48, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void ToDefinition_RejectsRoutineCommentsSuppliedWithoutARoutineTarget()
    {
        var parsed = Assert.IsType<CommentOn>(ParseStatement("COMMENT ON FUNCTION f() IS 'routine'"));
        var target = new PgStatementCommentTarget.DatabaseObject(PgCommentObjectType.Function, new ObjectName([new Identifier("f")]));
        var builder = CreateBuilder();
        builder.ProcessStatements([parsed with { Target = target }], GetSchema(), 48);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Contains("COMMENT ON FUNCTION", error.Clause);
        Assert.Equal(48, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void CommentTargets_EmitCanonicalTriggerTargets()
    {
        var target = new PgCommentTarget.Trigger(ObjectIdentifier.FromStrings("catalog", "app", "items", QuoteStyle.Ansi),
            new Identifier("Audit", QuoteStyle.Ansi));

        var statementTarget = Assert.IsType<PgStatementCommentTarget.Trigger>(target.ToStatementTarget());

        Assert.Equal("TRIGGER \"Audit\" ON \"app\".\"items\"", statementTarget.ToSql());
        Assert.Equal("COMMENT ON TRIGGER \"Audit\" ON \"app\".\"items\" IS 'trigger'",
            new CommentOn(statementTarget, new Value.SingleQuotedString("trigger")).ToSql());
    }

    [Fact]
    public void ToDefinition_CommentSignaturesFlattenNestedManualArrayReferences()
    {
        var parsed = Assert.IsType<CommentOn>(ParseStatement("COMMENT ON FUNCTION f(INT[]) IS 'array routine'"));
        var target = Assert.IsType<PgStatementCommentTarget.Routine>(parsed.Target);
        var parameter = Assert.IsType<StatementRoutineParameter.General>(Assert.Single(target.Parameters!));
        var arrayReference = Assert.IsType<DataTypeReference.Array>(parameter.DataType);
        var nested = new DataTypeReference.Array(arrayReference, arrayReference.Dimensions);
        var comment = parsed with { Target = target with { Parameters = [parameter with { DataType = nested }] } };
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE FUNCTION f(value INT[]) RETURNS INT LANGUAGE SQL AS 'opaque'"), GetSchema(), 51);
        builder.ProcessStatements([comment], GetSchema(), 52);

        var routine = Assert.IsType<PgCommentTarget.Routine>(Assert.Single(builder.ToDefinition().Comments).Key);

        var array = Assert.IsType<PgDataType.Array>(Assert.Single(routine.ArgumentTypes));
        Assert.IsType<DataType.Int>(array.ElementType);
        Assert.Equal("FUNCTION \"public\".\"f\"(INT[])", routine.ToStatementTarget().ToSql());
    }

    [Theory]
    [InlineData("B'00101'")]
    [InlineData("X'0aF'")]
    [InlineData("B''")]
    [InlineData("X''")]
    public void BitStrings_TableDefaultsSurviveCanonicalDefinitionRoundTrips(string literal)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (flags BIT VARYING(16) DEFAULT {literal})"), GetSchema(), 0);
        var table = Assert.Single(builder.ToDefinition().Tables.Values);
        string canonical = table.ToCreateStatement(includeSchema: true, PgTestConfig.GetDifferFormatManager()).ToSql();

        Assert.Contains("DEFAULT " + literal, canonical);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(canonical), GetSchema(), 0);
        Assert.Equal(canonical, Assert.Single(rebuilt.ToDefinition().Tables.Values).ToCreateStatement(includeSchema: true, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Theory]
    [InlineData("0x_Ff_01", "65281")]
    [InlineData("0o7_5_5", "493")]
    [InlineData("0b1_0_1", "5")]
    [InlineData("1_000.2_5", "1000.25")]
    public void ExtendedNumbers_TableDefaultsSurviveCanonicalDefinitionRoundTrips(string literal, string expectedDecimalText)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (amount NUMERIC DEFAULT {literal})"), GetSchema(), 0);
        var table = Assert.Single(builder.ToDefinition().Tables.Values);
        string canonical = table.ToCreateStatement(includeSchema: true, PgTestConfig.GetDifferFormatManager()).ToSql();

        decimal expected = decimal.Parse(expectedDecimalText, CultureInfo.InvariantCulture);
        var defaultValue = Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(Assert.Single(table.Columns).Default);
        var number = Assert.IsType<Value.Number>(defaultValue.Value);
        Assert.Equal(expected, decimal.Parse(number.DecimalText, NumberStyles.Float, CultureInfo.InvariantCulture));

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(canonical), GetSchema(), 0);
        var rebuiltTable = Assert.Single(rebuilt.ToDefinition().Tables.Values);
        var rebuiltDefault = Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(Assert.Single(rebuiltTable.Columns).Default);
        var rebuiltNumber = Assert.IsType<Value.Number>(rebuiltDefault.Value);
        Assert.Equal(expected, decimal.Parse(rebuiltNumber.DecimalText, NumberStyles.Float, CultureInfo.InvariantCulture));
        Assert.Equal(canonical, rebuiltTable.ToCreateStatement(includeSchema: true, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Theory]
    [InlineData("0x10", "0b10", 16f, 2f)]
    [InlineData("2_5.0", "0o7", 25f, 7f)]
    public void ExtendedNumbers_RoutineEstimatesResolveNumericMeaning(string cost, string rows, float expectedCost, float expectedRows)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE FUNCTION f() RETURNS SETOF INT LANGUAGE SQL COST {cost} ROWS {rows} AS 'opaque'"), GetSchema(), 0);
        var function = Assert.Single(builder.ToDefinition().Functions).Value;

        Assert.NotNull(function.Options);
        Assert.Equal(expectedCost, function.Options.Cost);
        Assert.Equal(expectedRows, function.Options.Rows);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 0);
        Assert.Equal(function, Assert.Single(rebuilt.ToDefinition().Functions).Value);
    }

    [Fact]
    public void ExtendedNumbers_IdentityClausesResolveRadixAndSeparators()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY (START WITH 0x10 INCREMENT BY 0b10 CACHE 1_0))"), GetSchema(), 0);
        var table = Assert.Single(builder.ToDefinition().Tables.Values);
        string canonical = table.ToCreateStatement(includeSchema: true, PgTestConfig.GetDifferFormatManager()).ToSql();

        Assert.Contains("START WITH 16", canonical);
        Assert.Contains("INCREMENT BY 2", canonical);
        Assert.Contains("CACHE 10", canonical);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(canonical), GetSchema(), 0);
        Assert.Equal(canonical, Assert.Single(rebuilt.ToDefinition().Tables.Values).ToCreateStatement(includeSchema: true, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Theory]
    [InlineData("0x10", "16")]
    [InlineData("0o20", "16")]
    [InlineData("0b1_0000", "16")]
    [InlineData("1_6", "16")]
    [InlineData("0xFFFFFFFF", "0xFFFFFFFF")]
    public void ExtendedNumbers_TriggerArgumentsFollowIntegerVersusNumericTextRules(string literal, string expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT); CREATE FUNCTION fire() RETURNS trigger LANGUAGE plpgsql AS 'opaque'; CREATE TRIGGER audit BEFORE INSERT ON items FOR EACH ROW EXECUTE FUNCTION fire({literal})"), GetSchema(), 0);
        var trigger = Assert.Single(Assert.Single(builder.ToDefinition().Triggers.Values).Values);

        Assert.Equal(expected, Assert.Single(trigger.Arguments));
    }

    [Fact]
    public void ConstructionPasses_ResolveDeclarationsAcrossSourcesInEitherOrder()
    {
        var statements = ParseStatements("""
            COMMENT ON INDEX app.parent_key IS 'lookup';
            COMMENT ON TRIGGER audit ON app.child IS 'audit';
            CREATE TRIGGER audit AFTER INSERT ON app.child EXECUTE FUNCTION app.audit_fn();
            CREATE UNIQUE INDEX parent_key ON app.parent (id);
            CREATE TABLE app.child (id INT, label app.label, CONSTRAINT fk_parent FOREIGN KEY (id) REFERENCES app.parent(id));
            CREATE FUNCTION app.audit_fn() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            CREATE PROCEDURE app.save(IN value app.label) BEGIN ATOMIC SELECT value; END;
            CREATE TABLE app.parent (id INT);
            CREATE DOMAIN app.label AS app.mood;
            CREATE TYPE app.mood AS ENUM ('happy')
            """);
        var sourceManager = new SourceManager();
        var builder = CreateBuilder(sourceManager);
        var reversed = CreateBuilder();
        for (int index = 0; index < statements.Count; index++)
        {
            builder.ProcessStatements([statements[index]], GetSchema(), index + 10);
            int reverseIndex = statements.Count - index - 1;
            reversed.ProcessStatements([statements[reverseIndex]], GetSchema(), reverseIndex + 10);
        }

        PgDefinition definition = builder.ToDefinition();
        PgDefinition reverseDefinition = reversed.ToDefinition();

        Assert.Equal(definition.Tables, reverseDefinition.Tables);
        Assert.Equal(definition.CustomTypes, reverseDefinition.CustomTypes);
        Assert.Equal(definition.Functions, reverseDefinition.Functions);
        Assert.Equal(definition.Procedures, reverseDefinition.Procedures);
        Assert.Equal(definition.Triggers, reverseDefinition.Triggers);
        Assert.Equal(definition.Comments, reverseDefinition.Comments);
        Assert.Equal(new SourceRef(13, statements[3].Meta.Start!.Value, statements[3].Meta.End!.Value),
            sourceManager.GetSourceRef(new ObjectHandle("catalog", "app", "parent_key")));
    }

    [Fact]
    public void ConstructionPasses_ReportIndexNamespaceCollisionsAtTheIndexSource()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE app.items (id INT)"), GetSchema(), 10);
        builder.ProcessStatements(ParseStatements("CREATE TABLE app.items_key (id INT)"), GetSchema(), 11);
        var statement = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX items_key ON app.items (id)"));
        builder.ProcessStatements([statement], GetSchema(), 12);

        var exception = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Equal(new SourceRef(12, statement.Meta.Start!.Value, statement.Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StoredNames_ResolveLongNamesAcrossObjectsAndReferences(bool quoted)
    {
        string schemaName = "S" + new string('s', 62);
        string tableName = "T" + new string('t', 62);
        string columnName = "C" + new string('c', 62);
        string typeName = "D" + new string('d', 62);
        string routineName = "F" + new string('f', 62);
        string parameterName = "P" + new string('p', 62);
        string indexName = "I" + new string('i', 62);
        string constraintName = "K" + new string('k', 62);
        string triggerName = "R" + new string('r', 62);

        QuoteStyle quoteStyle = quoted ? QuoteStyle.Ansi : QuoteStyle.None;

        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier(schemaName + "path", quoteStyle)]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        string schema = SqlName(schemaName, "declaration");

        var statements = ParseStatements($"""
            COMMENT ON COLUMN {SqlName(tableName, "reference")}.{SqlName(columnName, "reference")} IS 'column';
            COMMENT ON FUNCTION {SqlName(routineName, "reference")}({SqlName(typeName, "reference")}) IS 'routine';
            COMMENT ON INDEX {SqlName(indexName, "reference")} IS 'index';
            COMMENT ON TRIGGER {SqlName(triggerName, "reference")} ON {SqlName(tableName, "reference")} IS 'trigger';
            CREATE TRIGGER {SqlName(triggerName, "declaration")} AFTER UPDATE OF {SqlName(columnName, "reference")}
                ON {SqlName(tableName, "reference")} FOR EACH ROW
                WHEN (NEW.{SqlName(columnName, "reference")} IS NOT NULL) EXECUTE FUNCTION fire();
            CREATE UNIQUE INDEX {SqlName(indexName, "declaration")} ON {SqlName(tableName, "reference")} ({SqlName(columnName, "reference")});
            CREATE FUNCTION {schema}.{SqlName(routineName, "declaration")}({SqlName(parameterName, "declaration")} {SqlName(typeName, "reference")})
                RETURNS {SqlName(typeName, "reference")} RETURN {SqlName(parameterName, "reference")};
            CREATE FUNCTION {schema}.fire() RETURNS trigger LANGUAGE plpgsql AS 'opaque';
            CREATE TABLE {schema}.{SqlName(tableName, "declaration")} (
                {SqlName(columnName, "declaration")} {SqlName(typeName, "reference")},
                CONSTRAINT {SqlName(constraintName, "declaration")} UNIQUE ({SqlName(columnName, "reference")}),
                CONSTRAINT fk_self FOREIGN KEY ({SqlName(columnName, "reference")})
                    REFERENCES {SqlName(tableName, "reference")} ({SqlName(columnName, "reference")})
            );
            CREATE DOMAIN {schema}.{SqlName(typeName, "declaration")} AS TEXT
            """);

        builder.ProcessStatements(statements, GetSchema(), 51);

        PgDefinition definition = builder.ToDefinition();

        string storedSchema = StoredName(schemaName);

        PgTable table = definition.Tables[new ObjectHandle("catalog", storedSchema, StoredName(tableName))];
        PgColumn column = Assert.Single(table.Columns);
        Assert.Equal(StoredName(columnName), column.Name.Name);

        PgCustomType type = definition.CustomTypes[new ObjectHandle("catalog", storedSchema, StoredName(typeName), PgNameScopes.Type)];
        Assert.Equal(type.Name, Assert.IsType<PgDataType.Custom>(column.DataType).Name);

        Assert.Equal(StoredName(constraintName), Assert.Single(table.UniqueConstraints.Values).Name?.Name);
        Assert.Equal(StoredName(indexName), Assert.Single(table.Indexes.Values).Name.Name);
        PgTableConstraint.ForeignKey foreignKey = Assert.Single(table.ForeignKeys.Values);
        Assert.Equal(table.Name, foreignKey.ReferencedTable);
        Assert.Equal(column.Name.Name, Assert.Single(foreignKey.ReferencedColumns).Name);

        PgStoredFunction routine = Assert.Single(definition.Functions.Values, function => function.Name.Name == StoredName(routineName));
        Assert.Equal(storedSchema, routine.Name.Schema.Name);
        Assert.Equal(StoredName(parameterName), Assert.Single(routine.Parameters).Name?.Name);
        Assert.Equal(type.Name, Assert.IsType<PgDataType.Custom>(
            Assert.IsType<FunctionReturn.DataTypeReturn>(routine.ReturnType).DataType).Name);

        PgTrigger trigger = Assert.Single(Assert.Single(definition.Triggers.Values).Values);
        Assert.Equal(StoredName(triggerName), trigger.Name.Name);
        Assert.Equal(table.Name, trigger.OnTable);
        Assert.Equal(column.Name.Name, Assert.Single(Assert.IsType<TriggerEvent.Update>(Assert.Single(trigger.Events)).Columns!).Name);
        Assert.Equal(4, definition.Comments.Count);
        Assert.Equal(column.Name, Assert.IsType<PgCommentTarget.Column>(
            Assert.Single(definition.Comments, comment => comment.Value == "column").Key).Name);
        Assert.Equal(routine.Name, Assert.IsType<PgCommentTarget.Routine>(
            Assert.Single(definition.Comments, comment => comment.Value == "routine").Key).Name);

        var tableStatement = Assert.IsType<CreateTable>(statements[8]);
        Assert.Equal(tableName + "declaration", tableStatement.Name.Values[^1].Name);
        Assert.Equal(tableStatement.Name.Values, table.Name.OriginalIdentifiers);

        string SqlName(string name, string suffix)
        {
            return quoted ? $"\"{name}{suffix}\"" : name + suffix;
        }

        string StoredName(string name)
        {
            return quoted ? name : name.ToLowerInvariant();
        }
    }

    [Fact]
    public void StoredNames_PreserveNonAsciiCaseInUnquotedNames()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            "CREATE TABLE \u00c9CHO (\u00c9X INT, \u00e9x INT); " +
            "CREATE TABLE \u00e9cho (id INT)"), GetSchema(), 52);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(2, definition.Tables.Count);
        PgTable table = definition.Tables[new ObjectHandle("catalog", "public", "\u00c9cho")];
        Assert.Equal(["\u00c9x", "\u00e9x"], table.Columns.Select(column => column.Name.Name));
    }

    [Fact]
    public void StoredNames_NormalizeCollationsOnDomainsCompositeFieldsAndColumns()
    {
        string schema = new('S', 63);
        string collation = new('C', 63);
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE DOMAIN label AS TEXT COLLATE {schema}domain.{collation}domain;
            CREATE TYPE details AS (value TEXT COLLATE {schema}field.{collation}field);
            CREATE TABLE items (value TEXT COLLATE {schema}column.{collation}column)
            """), GetSchema(), 53);

        PgDefinition definition = builder.ToDefinition();

        ObjectName? domainCollation = Assert.IsType<PgCustomType.Domain>(
            definition.CustomTypes[new ObjectHandle("catalog", "public", "label", PgNameScopes.Type)]).Collation;
        Assert.Equal([schema.ToLowerInvariant(), collation.ToLowerInvariant()], domainCollation!.Values.Select(name => name.Name));
        ObjectName? fieldCollation = Assert.Single(Assert.IsType<PgCustomType.Composite>(
            definition.CustomTypes[new ObjectHandle("catalog", "public", "details", PgNameScopes.Type)]).Attributes).Collation;
        Assert.Equal(domainCollation, fieldCollation);
        Assert.Equal(domainCollation, Assert.Single(Assert.Single(definition.Tables.Values).Columns).Collation);
    }

    [Theory]
    [InlineData("table", typeof(SqlSyntaxException.DuplicateObject))]
    [InlineData("column", typeof(SqlSyntaxException.DuplicateColumn))]
    [InlineData("constraint", typeof(SqlSyntaxException.SpecifiedMoreThanOnce))]
    [InlineData("index", typeof(SqlSyntaxException.DuplicateObject))]
    [InlineData("table-index", typeof(SqlSyntaxException.DuplicateObject))]
    [InlineData("backing-index", typeof(SqlSyntaxException.DuplicateObject))]
    public void StoredNames_DiagnoseCollisionsAfterTruncation(string kind, Type expectedType)
    {
        string name = new('n', 63);
        string sql = kind switch
        {
            "table" => $"CREATE TABLE {name}first (id INT); CREATE TABLE {name}second (id INT)",
            "column" => $"CREATE TABLE items ({name}first INT, {name}second INT)",
            "constraint" => $"CREATE TABLE items (id INT, CONSTRAINT {name}first UNIQUE (id), CONSTRAINT {name}second CHECK (id > 0))",
            "index" => $"CREATE TABLE first (id INT); CREATE TABLE second (id INT); CREATE INDEX {name}first ON first (id); CREATE INDEX {name}second ON second (id)",
            "table-index" => $"CREATE TABLE {name}first (id INT); CREATE INDEX {name}second ON {name}reference (id)",
            "backing-index" => $"CREATE TABLE first (id INT, CONSTRAINT {name}first PRIMARY KEY (id)); CREATE TABLE second (id INT, CONSTRAINT {name}second UNIQUE (id))",
            _ => throw new InvalidOperationException()
        };
        var builder = CreateBuilder();

        var exception = Assert.ThrowsAny<SourcedException>(() =>
        {
            builder.ProcessStatements(ParseStatements(sql), GetSchema(), 54);
            builder.ToDefinition();
        });

        Assert.IsType(expectedType, exception);
        Assert.Equal(54, exception.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TargetDefaults_ApplyConfiguredDefaultsOnlyWhenAttributesAreOmitted(bool explicitAttributes)
    {
        PgConfig config = PgTestConfig.GetTestConfig();
        config = config with
        {
            AttributeDefaults = config.AttributeDefaults with
            {
                FunctionSecurityContext = SecurityContext.Definer,
                ProcedureSecurityContext = SecurityContext.Definer,
                FunctionParameterDirection = RoutineParameterDirection.InOut,
                ProcedureParameterDirection = RoutineParameterDirection.Out,
                PgFunctionVolatility = PgRoutineVolatility.Immutable,
                PgFunctionStrict = true,
                PgFunctionParallel = PgRoutineParallel.Safe,
                PgFunctionCost = 27,
                PgNativeFunctionCost = 3,
                PgFunctionRows = 13,
                GeneratedColumnMode = GenerationMode.Stored,
                IndexMethod = BuiltInIndexMethod.Hash
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        string direction = explicitAttributes ? "IN " : "";
        string functionOptions = explicitAttributes
            ? "VOLATILE CALLED ON NULL INPUT SECURITY INVOKER PARALLEL UNSAFE COST 5 ROWS 9"
            : "";
        string procedureOptions = explicitAttributes ? "SECURITY INVOKER" : "";
        string generationMode = explicitAttributes ? "VIRTUAL" : "";
        string indexMethod = explicitAttributes ? "USING btree" : "";
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION f({direction}x INT) RETURNS SETOF INT LANGUAGE sql {functionOptions} AS 'opaque';
            CREATE FUNCTION native() RETURNS INT LANGUAGE internal AS 'symbol';
            CREATE PROCEDURE p({direction}x INT) LANGUAGE sql {procedureOptions} AS 'opaque';
            CREATE TABLE items (x INT, y INT GENERATED ALWAYS AS (x + 1) {generationMode});
            CREATE INDEX ix ON items {indexMethod} (x)
            """), GetSchema(), 55);

        PgDefinition definition = builder.ToDefinition();

        PgStoredFunction function = definition.Functions[new ObjectHandle("catalog", "public", "f", Parameters: new ValueArray<string>(["INT"]))];
        Assert.Equal(explicitAttributes ? RoutineParameterDirection.In : RoutineParameterDirection.InOut,
            Assert.Single(function.Parameters).Direction);
        Assert.NotNull(function.Options);
        Assert.Equal(explicitAttributes ? SecurityContext.Invoker : SecurityContext.Definer, function.Options.Security);
        Assert.Equal(explicitAttributes ? PgRoutineVolatility.Volatile : PgRoutineVolatility.Immutable, function.Options.Volatility);
        Assert.Equal(!explicitAttributes, function.Options.Strict);
        Assert.Equal(explicitAttributes ? PgRoutineParallel.Unsafe : PgRoutineParallel.Safe, function.Options.Parallel);
        Assert.Equal(explicitAttributes ? 5 : 27, function.Options.Cost);
        Assert.Equal(explicitAttributes ? 9 : 13, function.Options.Rows);
        PgStoredFunction native = definition.Functions[new ObjectHandle("catalog", "public", "native", Parameters: new ValueArray<string>([]))];
        Assert.NotNull(native.Options);
        Assert.Equal(3, native.Options.Cost);
        Assert.Equal(0, native.Options.Rows);
        PgStoredProcedure procedure = Assert.Single(definition.Procedures.Values);
        Assert.Equal(explicitAttributes ? RoutineParameterDirection.In : RoutineParameterDirection.Out,
            Assert.Single(procedure.Parameters).Direction);
        Assert.NotNull(procedure.Options);
        Assert.Equal(explicitAttributes ? SecurityContext.Invoker : SecurityContext.Definer, procedure.Options.Security);
        PgTable table = Assert.Single(definition.Tables.Values);
        Assert.Equal(explicitAttributes ? GenerationMode.Virtual : GenerationMode.Stored,
            Assert.IsType<ColumnOption.Generated.AsExpression>(table.Columns[1].Generated).Mode);
        Assert.Equal(explicitAttributes ? BuiltInIndexMethod.Btree : BuiltInIndexMethod.Hash,
            Assert.IsType<IndexMethod.BuiltIn>(Assert.Single(table.Indexes.Values).Definition.Method).Method);
    }

    [Theory]
    [InlineData("id INT CONSTRAINT Items_PK PRIMARY KEY", "items_pk")]
    [InlineData("id INT CONSTRAINT \"Items PK\" PRIMARY KEY", "Items PK")]
    [InlineData("id INT, CONSTRAINT Items_PK PRIMARY KEY (id)", "items_pk")]
    [InlineData("id INT, CONSTRAINT \"Items PK\" PRIMARY KEY (id)", "Items PK")]
    public void ExplicitNames_PrimaryKeysNormalizeAndRoundTrip(string columns, string expectedName)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items ({columns})"), GetSchema(), 57);

        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);

        Assert.NotNull(table.PrimaryKey);
        Assert.Equal(expectedName, table.PrimaryKey.Name.Name);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 58);
        Assert.Equal(table, Assert.Single(rebuilt.ToDefinition().Tables.Values));
    }

    [Theory]
    [InlineData("Valid_Label", "valid_label")]
    [InlineData("\"Valid Label\"", "Valid Label")]
    public void ExplicitNames_DomainChecksNormalizeAndRoundTrip(string constraintName, string expectedName)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            $"CREATE DOMAIN label AS TEXT CONSTRAINT {constraintName} CHECK (VALUE <> '')"), GetSchema(), 57);

        var domain = Assert.IsType<PgCustomType.Domain>(Assert.Single(builder.ToDefinition().CustomTypes.Values));

        Assert.Equal(expectedName, Assert.IsType<PgDomainConstraint.Check>(Assert.Single(domain.Constraints)).Name!.Name);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(domain.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 58);
        Assert.Equal(domain, Assert.Single(rebuilt.ToDefinition().CustomTypes.Values));
    }

    [Fact]
    public void ExplicitNames_AllowUnnamedNullabilityParametersAndIdentitySequences()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE DOMAIN label AS TEXT NOT NULL;
            CREATE FUNCTION f(INT) RETURNS INT RETURN 1;
            CREATE PROCEDURE p(INT) LANGUAGE sql AS 'opaque';
            CREATE TABLE items (
                id INT GENERATED ALWAYS AS IDENTITY CONSTRAINT items_pk PRIMARY KEY,
                label TEXT NOT NULL
            )
            """), GetSchema(), 57);

        PgDefinition definition = builder.ToDefinition();

        var domain = Assert.IsType<PgCustomType.Domain>(Assert.Single(definition.CustomTypes.Values));
        Assert.Null(Assert.IsType<PgDomainConstraint.Nullability>(Assert.Single(domain.Constraints)).Name);
        Assert.Null(Assert.Single(Assert.Single(definition.Functions.Values).Parameters).Name);
        Assert.Null(Assert.Single(Assert.Single(definition.Procedures.Values).Parameters).Name);
        PgTable table = Assert.Single(definition.Tables.Values);
        Assert.IsType<PgIdentity>(table.Columns[0].Identity);
        Assert.All(table.Columns, column => Assert.Null(Assert.IsType<ColumnOption.Nullability.NotNull>(column.Nullability).Name));
    }

    [Theory]
    [InlineData("CREATE INDEX ON items (id)")]
    [InlineData("CREATE UNIQUE INDEX ON items (id)")]
    public void ExplicitNames_UnnamedIndexesReportTheirOwnSource(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT)"), GetSchema(), 57);
        var statements = ParseStatements(sql);

        var error = Assert.Throws<DefinitionException.TableConstraintNameRequired>(() =>
            builder.ProcessStatements(statements, GetSchema(), 58));

        Assert.Equal(new SourceRef(58, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
        Assert.Contains("INDEX", error.Message);
        Assert.Contains("items", error.Message);
    }

    [Fact]
    public void ExplicitNames_UnnamedDomainChecksReportTheirDeclarationSource()
    {
        var builder = CreateBuilder();
        var statements = ParseStatements("CREATE DOMAIN app.label AS TEXT CHECK (VALUE <> '')");
        builder.ProcessStatements(statements, GetSchema(), 59);

        var error = Assert.Throws<DefinitionException.DomainConstraintNameRequired>(builder.ToDefinition);

        Assert.Equal(new SourceRef(59, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
        Assert.Contains("CHECK constraint", error.Message);
        Assert.Contains("domain", error.Message);
        Assert.Contains("label", error.Message);
        Assert.Contains("must be named", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TableProperties_PreserveAttributesAcrossForwardTypeResolutionAndRoundTrip(bool reverseDeclarations)
    {
        const string tableSql = """
            CREATE UNLOGGED TABLE items (
                id INT CONSTRAINT items_nn NOT NULL NO INHERIT,
                parent_id INT,
                payload label,
                amount INT CONSTRAINT amount_positive CHECK (amount > 0) NO INHERIT,
                CONSTRAINT items_pk PRIMARY KEY (id) INCLUDE (payload) DEFERRABLE INITIALLY IMMEDIATE,
                CONSTRAINT payload_uq UNIQUE NULLS NOT DISTINCT (payload) DEFERRABLE INITIALLY DEFERRED,
                CONSTRAINT parent_fk FOREIGN KEY (parent_id) REFERENCES parent (id) DEFERRABLE INITIALLY DEFERRED,
                CONSTRAINT id_positive CHECK (id > 0) NO INHERIT
            )
            """;
        const string dependencies = "CREATE DOMAIN label AS TEXT; CREATE TABLE parent (id INT CONSTRAINT parent_pk PRIMARY KEY)";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(reverseDeclarations ? dependencies : tableSql), GetSchema(), 60);
        builder.ProcessStatements(ParseStatements(reverseDeclarations ? tableSql : dependencies), GetSchema(), 61);

        PgDefinition definition = builder.ToDefinition();

        PgTable table = definition.Tables[new ObjectHandle("catalog", "public", "items")];
        Assert.True(table.Unlogged);
        Assert.True(table.Columns[0].NullabilityOptions.NoInherit);
        Assert.IsType<PgDataType.Custom>(table.Columns[2].DataType);
        Assert.IsType<ColumnOption.Nullability.Null>(table.Columns[2].Nullability);
        Assert.NotNull(table.PrimaryKey);
        Assert.True(table.PrimaryKey.Options.Deferrable);
        Assert.False(table.PrimaryKey.Options.InitiallyDeferred);
        Assert.Equal("payload", Assert.Single(table.PrimaryKey.IncludedColumns!.Columns).Name);
        PgTableConstraint.Unique unique = Assert.Single(table.UniqueConstraints.Values);
        Assert.False(unique.NullsDistinct);
        Assert.True(unique.Options.Deferrable);
        Assert.True(unique.Options.InitiallyDeferred);
        PgTableConstraint.ForeignKey foreignKey = Assert.Single(table.ForeignKeys.Values);
        Assert.True(foreignKey.Options.Deferrable);
        Assert.True(foreignKey.Options.InitiallyDeferred);
        Assert.All(table.Checks.Values, check => Assert.True(check.Options.NoInherit));
        var rebuilt = CreateBuilder();
        IEnumerable<Statement> statements = definition.CustomTypes.Values.Select(type => type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()))
            .Concat(definition.Tables.Values.Select(item => item.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager())));
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", statements.Select(statement => statement.ToSql()))), GetSchema(), 62);
        PgDefinition roundTrip = rebuilt.ToDefinition();
        Assert.Equal(definition.Tables, roundTrip.Tables);
        Assert.Equal(definition.CustomTypes, roundTrip.CustomTypes);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" NULLS DISTINCT")]
    [InlineData(" NULLS NOT DISTINCT")]
    public void TableProperties_ColumnAndTableConstraintFormsHaveTheSameCanonicalAttributes(string nulls)
    {
        var columnBuilder = CreateBuilder();
        columnBuilder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (
                id INT CONSTRAINT pk PRIMARY KEY DEFERRABLE INITIALLY DEFERRED,
                value INT CONSTRAINT uq UNIQUE{nulls} DEFERRABLE,
                amount INT CONSTRAINT ck CHECK (amount > 0) NO INHERIT
            )
            """), GetSchema(), 60);
        var tableBuilder = CreateBuilder();
        tableBuilder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (
                id INT, value INT, amount INT,
                CONSTRAINT pk PRIMARY KEY (id) INITIALLY DEFERRED,
                CONSTRAINT uq UNIQUE{nulls} (value) DEFERRABLE INITIALLY IMMEDIATE,
                CONSTRAINT ck CHECK (amount > 0) NO INHERIT
            )
            """), GetSchema(), 61);

        Assert.Equal(columnBuilder.ToDefinition().Tables, tableBuilder.ToDefinition().Tables);
    }

    [Fact]
    public void TableProperties_OmittedConstraintAttributesEqualExplicitDefaults()
    {
        var implicitBuilder = CreateBuilder();
        implicitBuilder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (
                id INT CONSTRAINT pk PRIMARY KEY,
                value INT CONSTRAINT uq UNIQUE,
                CONSTRAINT ck CHECK (value > 0),
                CONSTRAINT fk FOREIGN KEY (id) REFERENCES items (id)
            )
            """), GetSchema(), 60);
        var explicitBuilder = CreateBuilder();
        explicitBuilder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (
                id INT CONSTRAINT pk PRIMARY KEY NOT DEFERRABLE INITIALLY IMMEDIATE,
                value INT CONSTRAINT uq UNIQUE NULLS DISTINCT NOT DEFERRABLE INITIALLY IMMEDIATE,
                CONSTRAINT ck CHECK (value > 0) NOT DEFERRABLE INITIALLY IMMEDIATE,
                CONSTRAINT fk FOREIGN KEY (id) REFERENCES items (id) NOT DEFERRABLE INITIALLY IMMEDIATE
            )
            """), GetSchema(), 61);

        Assert.Equal(implicitBuilder.ToDefinition().Tables, explicitBuilder.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("CREATE UNLOGGED TABLE items (id INT)")]
    [InlineData("CREATE TABLE items (id INT CONSTRAINT pk PRIMARY KEY DEFERRABLE)")]
    [InlineData("CREATE TABLE items (id INT CONSTRAINT pk PRIMARY KEY INITIALLY DEFERRED)")]
    [InlineData("CREATE TABLE items (id INT CONSTRAINT uq UNIQUE NULLS NOT DISTINCT)")]
    [InlineData("CREATE TABLE items (id INT CONSTRAINT ck CHECK (id > 0) NO INHERIT)")]
    [InlineData("CREATE TABLE items (id INT NOT NULL NO INHERIT)")]
    public void TableProperties_ComparisonRetainsMeaningfulAttributeDifferences(string sql)
    {
        string plain = sql.Replace("UNLOGGED ", "", StringComparison.Ordinal)
            .Replace(" DEFERRABLE", "", StringComparison.Ordinal)
            .Replace(" INITIALLY DEFERRED", "", StringComparison.Ordinal)
            .Replace(" NULLS NOT DISTINCT", "", StringComparison.Ordinal)
            .Replace(" NO INHERIT", "", StringComparison.Ordinal);
        var changedBuilder = CreateBuilder();
        changedBuilder.ProcessStatements(ParseStatements(sql), GetSchema(), 60);
        var plainBuilder = CreateBuilder();
        plainBuilder.ProcessStatements(ParseStatements(plain), GetSchema(), 61);

        Assert.NotEqual(Assert.Single(plainBuilder.ToDefinition().Tables.Values),
            Assert.Single(changedBuilder.ToDefinition().Tables.Values));
    }

    [Fact]
    public void TableProperties_PreserveMultipleNamedChecksOnOneColumn()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (
                amount INT CONSTRAINT positive CHECK (amount > 0)
                    CONSTRAINT bounded CHECK (amount < 100) NO INHERIT
            )
            """), GetSchema(), 60);

        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);

        Assert.Equal(2, table.Checks.Count);
        Assert.False(table.Checks[new Identifier("positive")].Options.NoInherit);
        Assert.True(table.Checks[new Identifier("bounded")].Options.NoInherit);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 61);
        Assert.Equal(table, Assert.Single(rebuilt.ToDefinition().Tables.Values));
    }

    [Theory]
    [InlineData("CONSTRAINT pk PRIMARY KEY (id)")]
    [InlineData("CONSTRAINT uq UNIQUE (id)")]
    [InlineData("CONSTRAINT fk FOREIGN KEY (id) REFERENCES items (id)")]
    public void TableProperties_RejectConflictingConstraintTimingWithSource(string constraint)
    {
        var statements = ParseStatements($"CREATE TABLE items (id INT, {constraint} NOT DEFERRABLE INITIALLY DEFERRED)");
        var builder = CreateBuilder();

        var error = Assert.Throws<SqlSyntaxException.MutuallyExclusive>(() =>
            builder.ProcessStatements(statements, GetSchema(), 60));

        Assert.Equal(new SourceRef(60, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("PRIMARY KEY", false)]
    [InlineData("UNIQUE", false)]
    [InlineData("PRIMARY KEY", true)]
    public void TableProperties_ForeignKeysRequireANondeferrableBackingKey(string kind, bool alternativeKey)
    {
        var builder = CreateBuilder();
        string alternative = alternativeKey ? ", CONSTRAINT usable UNIQUE (id)" : "";
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE parent (id INT, CONSTRAINT delayed {kind} (id) DEFERRABLE {alternative});
            CREATE TABLE child (id INT, CONSTRAINT fk FOREIGN KEY (id) REFERENCES parent (id))
            """), GetSchema(), 60);

        if (alternativeKey)
        {
            Assert.Single(builder.ToDefinition().Tables[new ObjectHandle("catalog", "public", "child")].ForeignKeys);
        }
        else
        {
            var error = Assert.Throws<ValidationExceptionSet>(builder.ToDefinition);
            Assert.Contains(error.Exceptions, exception => exception is DefinitionException.ForeignKeyNoReferencedBackingIndex);
        }
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT NOT NULL DEFERRABLE)")]
    [InlineData("CREATE TABLE items (id INT CONSTRAINT ck CHECK (id > 0) INITIALLY DEFERRED)")]
    public void TableProperties_RejectDeferredNondeferrableConstraintKinds(string sql)
    {
        var statements = ParseStatements(sql);
        var builder = CreateBuilder();

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            builder.ProcessStatements(statements, GetSchema(), 65));

        Assert.Equal(new SourceRef(65, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData(false, typeof(SqlSyntaxException.SpecifiedMoreThanOnce))]
    [InlineData(true, typeof(SqlSyntaxException.UnsupportedDialectClause))]
    public void TableProperties_RejectDuplicateOrUnsupportedOptionsInConstructedAst(bool unsupported, Type errorType)
    {
        var table = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT CONSTRAINT pk PRIMARY KEY)"));
        var column = Assert.IsType<StatementColumn.Typed>(Assert.Single(table.Columns));
        var key = Assert.IsType<StatementColumnOption.PrimaryKey>(Assert.Single(column.Options));
        SqlValueList<PgConstraintOption> options = unsupported
            ? [new PgConstraintOption.NotValid()]
            : [new PgConstraintOption.Deferrable(true), new PgConstraintOption.Deferrable(false)];
        table = table with { Columns = [column with { Options = [key with { PgOptions = options }] }] };
        var builder = CreateBuilder();

        var error = Assert.ThrowsAny<SourcedException>(() => builder.ProcessStatements([table], GetSchema(), 65));

        Assert.IsType(errorType, error);
        Assert.Equal(new SourceRef(65, table.Meta.Start!.Value, table.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("RANGE (Id)")]
    [InlineData("LIST (Label COLLATE \"C\" App.Text_Ops)")]
    [InlineData("HASH (Id, Label)")]
    [InlineData("RANGE ((Id + 1) App.Int_Ops)")]
    public void Partitioning_RetainsCanonicalMetadataAndRoundTrips(string partitionBy)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE UNLOGGED TABLE items (Id INT, Label TEXT) PARTITION BY {partitionBy}"), GetSchema(), 70);

        PgTable table = Assert.Single(builder.ToDefinition().Tables).Value;

        Assert.True(table.Unlogged);
        Assert.NotNull(table.PartitionBy);
        CreateTable emitted = table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        Assert.NotNull(emitted.PgOptions?.PartitionBy);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(emitted.ToSql()), GetSchema(), 71);
        PgTable other = Assert.Single(rebuilt.ToDefinition().Tables).Value;
        Assert.Equal(table, other);
        Assert.Equal(table.GetHashCode(), other.GetHashCode());
    }

    [Theory]
    [InlineData("RANGE (Id)", "RANGE (id)")]
    [InlineData("LIST (Label COLLATE App.Locale App.Text_Ops)", "LIST (label COLLATE app.locale app.text_ops)")]
    public void Partitioning_NormalizesStoredNames(string left, string right)
    {
        var first = CreateBuilder();
        var second = CreateBuilder();
        first.ProcessStatements(ParseStatements($"CREATE TABLE items (Id INT, Label TEXT) PARTITION BY {left}"), GetSchema(), 70);
        second.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT, label TEXT) PARTITION BY {right}"), GetSchema(), 71);

        PgTable firstTable = Assert.Single(first.ToDefinition().Tables).Value;
        PgTable secondTable = Assert.Single(second.ToDefinition().Tables).Value;

        Assert.Equal(firstTable, secondTable);
        Assert.Equal(firstTable.GetHashCode(), secondTable.GetHashCode());
    }

    [Theory]
    [InlineData("RANGE (id)", "LIST (id)")]
    [InlineData("HASH (id, label)", "HASH (label, id)")]
    [InlineData("RANGE (id)", "RANGE ((id + 1))")]
    [InlineData("LIST (label COLLATE \"C\")", "LIST (label COLLATE \"POSIX\")")]
    [InlineData("RANGE (id app.first_ops)", "RANGE (id app.second_ops)")]
    public void Partitioning_PreservesMeaningfulDifferences(string left, string right)
    {
        var first = CreateBuilder();
        var second = CreateBuilder();
        first.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT, label TEXT) PARTITION BY {left}"), GetSchema(), 70);
        second.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT, label TEXT) PARTITION BY {right}"), GetSchema(), 71);

        Assert.NotEqual(Assert.Single(first.ToDefinition().Tables).Value, Assert.Single(second.ToDefinition().Tables).Value);
    }

    [Theory]
    [InlineData("DEFAULT")]
    [InlineData("FOR VALUES IN (1)")]
    [InlineData("FOR VALUES FROM (1) TO (2)")]
    [InlineData("FOR VALUES WITH (MODULUS 4, REMAINDER 1)")]
    [InlineData("(id DEFAULT 1) DEFAULT PARTITION BY HASH (id)")]
    public void Partitioning_ReportsMissingParentsWithDeclarationSource(string suffix)
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE child PARTITION OF parent {suffix}"));
        var builder = CreateBuilder();

        builder.ProcessStatements([statement], GetSchema(), 72);

        var error = Assert.Throws<SqlSyntaxException.PartitionParentNotFound>(builder.ToDefinition);
        Assert.Contains("parent", error.Message);
        Assert.Equal(new SourceRef(72, statement.Meta.Start!.Value, statement.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("id INT", "id INT STORAGE PLAIN NULL DEFAULT NULL")]
    [InlineData("label TEXT", "label TEXT STORAGE DEFAULT COMPRESSION default COLLATE pg_catalog.\"default\" NULL")]
    [InlineData("label TEXT", "label TEXT STORAGE EXTENDED COLLATE \"default\" NULL")]
    [InlineData("amount NUMERIC", "amount NUMERIC STORAGE MAIN NULL")]
    [InlineData("address INET", "address INET STORAGE MAIN NULL")]
    [InlineData("period INT4RANGE", "period INT4RANGE STORAGE EXTENDED NULL")]
    [InlineData("period INT4MULTIRANGE", "period INT4MULTIRANGE STORAGE EXTENDED NULL")]
    public void Defaults_OmittedAndExplicitColumnDefaultsCompareEqually(string omitted, string explicitDefaults)
    {
        var first = CreateBuilder();
        var second = CreateBuilder();
        first.ProcessStatements(ParseStatements($"CREATE TABLE items ({omitted})"), GetSchema(), 80);
        second.ProcessStatements(ParseStatements($"CREATE TABLE items ({explicitDefaults}) USING heap TABLESPACE pg_default"), GetSchema(), 81);

        PgTable expected = Assert.Single(first.ToDefinition().Tables).Value;
        PgTable actual = Assert.Single(second.ToDefinition().Tables).Value;

        Assert.Equal(expected, actual);
        Assert.Equal(expected.GetHashCode(), actual.GetHashCode());
    }

    [Fact]
    public void IndexAdoptions_CanonicalizeBothKindsAndRoundTripAfterIndexCreation()
    {
        const string declarations = """
            CREATE TABLE items (
                id INT,
                label TEXT,
                payload TEXT,
                CONSTRAINT inline_uq UNIQUE (payload)
            );
            CREATE UNIQUE INDEX staging_pk ON items (id ASC NULLS LAST) WITH (fillfactor = 70) TABLESPACE key_space;
            CREATE UNIQUE INDEX label_idx ON items (label) INCLUDE (payload) NULLS NOT DISTINCT
            """;
        const string adoptions = """
            ALTER TABLE items
                ADD CONSTRAINT "ItemsKey" PRIMARY KEY USING INDEX staging_pk,
                ADD UNIQUE USING INDEX label_idx DEFERRABLE INITIALLY DEFERRED
            """;

        var forward = CreateBuilder();
        forward.ProcessStatements(ParseStatements(adoptions), GetSchema(), 0);
        forward.ProcessStatements(ParseStatements(declarations), GetSchema(), 1);

        var reverse = CreateBuilder();
        reverse.ProcessStatements(ParseStatements(declarations), GetSchema(), 1);
        reverse.ProcessStatements(ParseStatements(adoptions), GetSchema(), 0);

        PgTable table = Assert.Single(forward.ToDefinition().Tables).Value;
        Assert.Equal(table, Assert.Single(reverse.ToDefinition().Tables).Value);

        var primary = Assert.IsType<PgPrimaryKey>(table.PrimaryKey);
        Assert.Equal("ItemsKey", primary.Name.Name);
        Assert.Equal(primary.Name, primary.BackingIndex.Name);

        Assert.True(primary.BackingIndex.AdoptionHasExplicitConstraintName);
        Assert.Null(primary.BackingIndex.FillFactor);
        Assert.Null(primary.BackingIndex.Tablespace);

        Assert.IsType<ColumnOption.Nullability.NotNull>(Assert.Single(table.Columns, column => column.Name.Name == "id").Nullability);
        Assert.DoesNotContain(table.Indexes.Values, index => index.Name.Name == "staging_pk");

        PgIndex primaryIndex = table.Indexes[primary.Name];
        Assert.Equal(70u, primaryIndex.Definition.FillFactor);
        Assert.Equal("key_space", primaryIndex.Definition.Tablespace?.Name);

        PgTableConstraint.Unique adopted = Assert.Single(table.UniqueConstraints.Values, unique => unique.BackingIndex.Name != null);
        Assert.Equal("label_idx", adopted.Name.Name);
        Assert.False(adopted.BackingIndex.AdoptionHasExplicitConstraintName);
        Assert.Null(adopted.IncludedColumns);
        Assert.Null(adopted.NullsDistinct);
        Assert.True(adopted.Options.InitiallyDeferred);

        PgIndex uniqueIndex = table.Indexes[adopted.Name];
        Assert.True(uniqueIndex.Definition.NullsNotDistinct);
        Assert.Equal("payload", Assert.Single(uniqueIndex.Definition.IncludedColumns!.Columns).Name);
        PgTableConstraint.Unique inline = Assert.Single(table.UniqueConstraints.Values, unique => unique.Name.Name == "inline_uq");
        Assert.Equal(new PgBackingIndex(), inline.BackingIndex);

        var manager = PgTestConfig.GetDifferFormatManager();
        CreateTable create = table.ToCreateStatement(true, manager);
        Assert.Equal("inline_uq", Assert.Single(create.Constraints).Name?.Name);
        AlterTable[] alters = [.. table.ToAddIndexConstraintStatements(true)];
        Assert.Equal(2, alters.Length);
        Assert.Contains("ADD CONSTRAINT \"ItemsKey\" PRIMARY KEY USING INDEX \"ItemsKey\"", alters[0].ToSql());
        Assert.Contains("ADD UNIQUE USING INDEX \"label_idx\"", alters[1].ToSql());

        var rebuilt = CreateBuilder();
        string sql = string.Join("; ", new Statement[] { create }.Concat(table.ToCreateIndexStatements(true, manager))
            .Concat(alters).Select(statement => statement.ToSql()));
        rebuilt.ProcessStatements(ParseStatements(sql), GetSchema(), 2);
        Assert.Equal(table, Assert.Single(rebuilt.ToDefinition().Tables).Value);
    }

    [Fact]
    public void IndexAdoptions_PreserveExplicitConstraintNameIntentWhenTheEffectiveNamesMatch()
    {
        const string declarations = "CREATE TABLE items (id INT); CREATE UNIQUE INDEX ix ON items (id); ";

        var implicitName = CreateBuilder();
        implicitName.ProcessStatements(ParseStatements(declarations + "ALTER TABLE items ADD UNIQUE USING INDEX ix"), GetSchema(), 0);
        PgTable implicitTable = Assert.Single(implicitName.ToDefinition().Tables).Value;

        var explicitName = CreateBuilder();
        explicitName.ProcessStatements(ParseStatements(declarations + "ALTER TABLE items ADD CONSTRAINT ix UNIQUE USING INDEX ix"), GetSchema(), 0);
        PgTable explicitTable = Assert.Single(explicitName.ToDefinition().Tables).Value;

        Assert.Equal(implicitTable.Indexes, explicitTable.Indexes);
        Assert.NotEqual(implicitTable.UniqueConstraints, explicitTable.UniqueConstraints);

        Assert.DoesNotContain("ADD CONSTRAINT", Assert.Single(implicitTable.ToAddIndexConstraintStatements(true)).ToSql());
        Assert.Contains("ADD CONSTRAINT", Assert.Single(explicitTable.ToAddIndexConstraintStatements(true)).ToSql());
    }

    [Fact]
    public void IndexAdoptions_ReconstructionRequiresTheAdoptedIndexName()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT NOT NULL);
            CREATE UNIQUE INDEX ix ON items (id);
            ALTER TABLE items ADD PRIMARY KEY USING INDEX ix
            """), GetSchema(), 0);
        PgTable table = Assert.Single(builder.ToDefinition().Tables).Value;
        PgPrimaryKey primaryKey = table.PrimaryKey!;
        PgTable invalid = table with { PrimaryKey = primaryKey with { BackingIndex = primaryKey.BackingIndex with { Name = null } } };

        var error = Assert.Throws<InvalidOperationException>(() => invalid.ToAddIndexConstraintStatements(true).ToList());

        Assert.Contains("must have a name", error.Message);
    }

    [Theory]
    [InlineData("CREATE INDEX ix ON items (id)", "UNIQUE", "unique B-tree")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id) WHERE id > 0", "UNIQUE", "unique B-tree")]
    [InlineData("CREATE UNIQUE INDEX ix ON items ((id + 1))", "UNIQUE", "simple columns")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id DESC)", "UNIQUE", "default key options")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id int4_ops)", "UNIQUE", "default key options")]
    [InlineData("CREATE UNIQUE INDEX ix ON items (id) NULLS NOT DISTINCT", "PRIMARY KEY", "NULLS NOT DISTINCT")]
    [InlineData("CREATE UNIQUE INDEX ix ON other_items (id)", "UNIQUE", "not declared on this table")]
    public void IndexAdoptions_RejectIneligibleIndexesAtTheReference(string createIndex, string kind, string message)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT); CREATE TABLE other_items (id INT); {createIndex}"), GetSchema(), 0);
        string sql = $"ALTER TABLE items ADD {kind} USING INDEX ix";
        builder.ProcessStatements(ParseStatements(sql, sourceId: 12), GetSchema(), 12);

        var error = Assert.Throws<DefinitionException.InvalidIndexAdoption>(builder.ToDefinition);

        Assert.Contains(message, error.Message);
        Assert.Equal(12, error.ObjectSourceRef?.SourceId);
        Assert.Equal(sql.LastIndexOf("ix", StringComparison.Ordinal), error.ObjectSourceRef?.Start);
    }

    [Fact]
    public void IndexAdoptions_RejectRepeatedOwnershipThroughTheOriginalIndexName()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE UNIQUE INDEX ix ON items (id);
            ALTER TABLE items ADD CONSTRAINT adopted UNIQUE USING INDEX ix
            """), GetSchema(), 0);
        builder.ProcessStatements(ParseStatements("ALTER TABLE items ADD PRIMARY KEY USING INDEX ix", sourceId: 12), GetSchema(), 12);

        var error = Assert.Throws<DefinitionException.InvalidIndexAdoption>(builder.ToDefinition);

        Assert.Contains("already backs a constraint", error.Message);
        Assert.Equal(12, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("CREATE VIEW items AS SELECT 1 AS id")]
    [InlineData("CREATE MATERIALIZED VIEW items AS SELECT 1 AS id")]
    [InlineData("CREATE SEQUENCE items")]
    public void IndexAdoptions_RequireAnExistingTableNotAnotherRelation(string create)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(create), GetSchema(), 51);
        builder.ProcessStatements(ParseStatements("ALTER TABLE items ADD UNIQUE USING INDEX ix", sourceId: 52), GetSchema(), 52);

        var error = Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(builder.ToDefinition);

        Assert.Contains("items", error.Message);
        Assert.Equal(52, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT) PARTITION BY RANGE (id)", "ADD UNIQUE USING INDEX ix",
        "partitioned", typeof(DefinitionException.InvalidIndexAdoption))]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT pk PRIMARY KEY (id))", "ADD PRIMARY KEY USING INDEX ix",
        "PRIMARY KEY", typeof(SqlSyntaxException.SpecifiedMoreThanOnce))]
    public void IndexAdoptions_RejectConstraintsTheTableCannotAccept(string create, string operation, string diagnostic, Type exceptionType)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"{create}; CREATE UNIQUE INDEX ix ON items (id)"), GetSchema(), 51);
        builder.ProcessStatements(ParseStatements($"ALTER TABLE items {operation}", sourceId: 52), GetSchema(), 52);

        var error = Assert.ThrowsAny<SourcedException>(builder.ToDefinition);

        Assert.IsType(exceptionType, error);
        Assert.Contains(diagnostic, error.Message);
        Assert.Equal(52, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void IndexAdoptions_RejectRenamingToAnOccupiedRelationName()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE TABLE taken (id INT);
            CREATE UNIQUE INDEX ix ON items (id)
            """), GetSchema(), 0);
        builder.ProcessStatements(ParseStatements("ALTER TABLE items ADD CONSTRAINT taken UNIQUE USING INDEX ix", sourceId: 12), GetSchema(), 12);

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Contains("taken", error.Message);
        Assert.Equal(12, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("UNIQUE")]
    [InlineData("PRIMARY KEY")]
    public void IndexAdoptions_DeferrableBackingIndexesDoNotSupportForeignKeys(string kind)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id INT, other INT);
            CREATE UNIQUE INDEX ix ON items (id);
            CREATE UNIQUE INDEX unrelated ON items (other);
            ALTER TABLE items ADD {kind} USING INDEX ix DEFERRABLE;
            CREATE TABLE child (id INT, CONSTRAINT fk FOREIGN KEY (id) REFERENCES items (id))
            """), GetSchema(), 0);

        var error = Assert.Throws<ValidationExceptionSet>(builder.ToDefinition);

        Assert.Contains(error.Exceptions, exception => exception is DefinitionException.ForeignKeyNoReferencedBackingIndex);
    }

    [Fact]
    public void Defaults_ServerInputsApplyToStandaloneIndexesButOnlyExplicitBackingSettingsAreManaged()
    {
        var config = PgTestConfig.GetTestConfig();
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                TableAccessMethod = new Identifier("custom_heap"),
                Tablespace = new Identifier("session_space")
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY, label TEXT,
                CONSTRAINT pk PRIMARY KEY (id), CONSTRAINT uq UNIQUE (label) USING INDEX TABLESPACE key_space)
                TABLESPACE table_space;
            CREATE INDEX label_idx ON items (label);
            CREATE INDEX explicit_idx ON items (id) TABLESPACE index_space
            """), GetSchema(), 82);

        PgTable table = Assert.Single(builder.ToDefinition().Tables).Value;

        Assert.Equal("custom_heap", table.AccessMethod!.Name);
        Assert.Equal("table_space", table.Tablespace!.Name);
        Assert.Null(table.PrimaryKey!.BackingIndex.Tablespace);
        Assert.Equal("key_space", Assert.Single(table.UniqueConstraints.Values).BackingIndex!.Tablespace!.Name);
        Assert.Equal("session_space", table.Indexes[new Identifier("label_idx")].Definition.Tablespace!.Name);
        Assert.Equal("index_space", table.Indexes[new Identifier("explicit_idx")].Definition.Tablespace!.Name);
        Assert.Null(table.PrimaryKey.BackingIndex.Name);
        Assert.Equal("id", Assert.Single(table.PrimaryKey.Columns).Name);
        var rebuilt = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        rebuilt.ProcessStatements(ParseStatements(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 83);
        foreach (CreateIndex index in table.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager()))
        {
            rebuilt.ProcessStatements(ParseStatements(index.ToSql()), GetSchema(), 83);
        }
        Assert.Equal(table, Assert.Single(rebuilt.ToDefinition().Tables).Value);
    }

    [Fact]
    public void Defaults_EmptySessionTablespaceUsesCatalogDefaultForIndexes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT, CONSTRAINT pk PRIMARY KEY (id)) TABLESPACE fast;
            CREATE INDEX ix ON items (id)
            """), GetSchema(), 83);

        PgTable table = Assert.Single(builder.ToDefinition().Tables).Value;

        Assert.Equal("fast", table.Tablespace!.Name);
        Assert.Null(table.PrimaryKey!.BackingIndex.Tablespace);
        Assert.Equal("pg_default", Assert.Single(table.Indexes.Values).Definition.Tablespace!.Name);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("session_space", null, "session_space")]
    [InlineData("session_space", "explicit_space", "explicit_space")]
    public void Defaults_PartitionedParentsPreserveExplicitOrSessionTablespaces(string? session, string? explicitName, string? expected)
    {
        var config = PgTestConfig.GetTestConfig();
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                Tablespace = session == null ? null : new Identifier(session)
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        string tablespace = explicitName == null ? "" : $" TABLESPACE {explicitName}";
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT) PARTITION BY HASH (id){tablespace}"), GetSchema(), 83);

        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);

        Assert.Equal(expected, table.Tablespace?.Name);
        Assert.Null(table.AccessMethod);
    }

    [Fact]
    public void Defaults_ForeignKeyActionsMaterializeNoAction()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE parent (id INT CONSTRAINT pk PRIMARY KEY);
            CREATE TABLE items (id INT, CONSTRAINT fk FOREIGN KEY (id) REFERENCES parent (id))
            """), GetSchema(), 83);

        PgTable table = builder.ToDefinition().Tables[new ObjectHandle("catalog", "public", "items")];
        PgTableConstraint.ForeignKey foreignKey = Assert.Single(table.ForeignKeys.Values);

        Assert.Equal(ReferentialAction.NoAction, foreignKey.OnDelete);
        Assert.Equal(ReferentialAction.NoAction, foreignKey.OnUpdate);
    }

    [Theory]
    [InlineData("COMPRESSION pglz", "COMPRESSION lz4")]
    [InlineData("STORAGE MAIN", "STORAGE EXTERNAL")]
    [InlineData("COMPRESSION default", "COMPRESSION pglz")]
    public void Defaults_StorageAndCompressionDifferencesRemainSignificant(string firstOptions, string secondOptions)
    {
        var first = CreateBuilder();
        var second = CreateBuilder();
        first.ProcessStatements(ParseStatements($"CREATE TABLE items (label TEXT {firstOptions})"), GetSchema(), 80);
        second.ProcessStatements(ParseStatements($"CREATE TABLE items (label TEXT {secondOptions})"), GetSchema(), 81);

        Assert.NotEqual(Assert.Single(first.ToDefinition().Tables).Value, Assert.Single(second.ToDefinition().Tables).Value);
    }

    [Fact]
    public void BackingObjects_PreserveReferencesAndInlineConfigurationWithoutDuplicatingOwnerAttributes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE UNLOGGED TABLE items (
                id SMALLINT GENERATED ALWAYS AS IDENTITY (SEQUENCE NAME "App"."Ids" INCREMENT -2 CACHE 3),
                other_id INT GENERATED BY DEFAULT AS IDENTITY,
                CONSTRAINT pk PRIMARY KEY (id) INCLUDE (other_id))
            """), GetSchema(), 84);

        PgTable table = Assert.Single(builder.ToDefinition().Tables).Value;
        PgBackingSequence explicitSequence = Assert.IsType<PgIdentity>(table.Columns[0].Identity).BackingSequence;
        PgBackingSequence implicitSequence = Assert.IsType<PgIdentity>(table.Columns[1].Identity).BackingSequence;
        Assert.Equal("App", explicitSequence.Name!.Schema.Name);
        Assert.Equal("Ids", explicitSequence.Name.Name);
        Assert.True(table.Unlogged);
        Assert.Equal(-2, explicitSequence.Options!.Increment);
        Assert.Equal(3, explicitSequence.Options.Cache);
        Assert.Null(explicitSequence.Options.Start);
        Assert.Null(explicitSequence.Options.MinValue);
        Assert.Null(implicitSequence.Name);
        Assert.Null(implicitSequence.Options);
        Assert.Equal("other_id", Assert.Single(table.PrimaryKey!.IncludedColumns!.Columns).Name);
        Assert.NotEqual(explicitSequence, explicitSequence with { Name = implicitSequence.Name });
        Assert.NotEqual(explicitSequence, explicitSequence with { Options = explicitSequence.Options with { Cache = 8 } });
        PgBackingIndex index = table.PrimaryKey.BackingIndex;
        Assert.Null(index.Name);
        Assert.NotEqual(index, index with { Name = new Identifier("different") });

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 85);
        Assert.Equal(table, Assert.Single(rebuilt.ToDefinition().Tables).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackingObjects_ImplicitNamesAreNotSynthesizedOrReservedRegardlessOfOrder(bool reverse)
    {
        string[] statements =
        [
            "CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY)",
            "CREATE TABLE items_id_seq (id INT)",
            "CREATE TABLE other (id INT, CONSTRAINT items_id_seq1 UNIQUE (id))",
            "CREATE INDEX items_id_seq2 ON other (id)"
        ];
        var builder = CreateBuilder();
        foreach (string sql in reverse ? statements.Reverse() : statements)
        {
            builder.ProcessStatements(ParseStatements(sql), GetSchema(), 86);
        }

        PgTable table = builder.ToDefinition().Tables[new ObjectHandle("catalog", "public", "items")];

        PgBackingSequence sequence = Assert.Single(table.Columns).Identity!.BackingSequence;
        Assert.Null(sequence.Name);
        Assert.Null(sequence.Options);
        Assert.DoesNotContain("items_id_seq", table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Fact]
    public void BackingObjects_ExplicitSequenceCollisionsHaveSources()
    {
        var builder = CreateBuilder();
        var statements = ParseStatements("CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY (SEQUENCE NAME items))");
        builder.ProcessStatements(statements, GetSchema(), 87);

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Equal(new SourceRef(87, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
    }

    [Fact]
    public void BackingObjects_IdentitySequencesUseOwningTableSource()
    {
        var sourceManager = new SourceManager();
        var builder = CreateBuilder(sourceManager);
        var statements = ParseStatements("CREATE TABLE other (id INT); CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY (SEQUENCE NAME ids))");
        builder.ProcessStatements(statements, GetSchema(), 89);

        builder.ToDefinition();

        Assert.Equal(new SourceRef(89, statements[^1].Meta.Start!.Value, statements[^1].Meta.End!.Value),
            sourceManager.GetSourceRef(new ObjectHandle("catalog", "public", "ids")));
    }

    [Fact]
    public void BackingObjects_ExplicitLongUnicodeNamesUseStoredNameNormalization()
    {
        string tableName = new('T', 60);
        string columnName = string.Concat(Enumerable.Repeat("😀", 15));
        var builder = CreateBuilder();
        string sequenceName = string.Concat(Enumerable.Repeat("😀", 20));
        builder.ProcessStatements(ParseStatements($"CREATE TABLE \"{tableName}\" (\"{columnName}\" INT GENERATED ALWAYS AS IDENTITY (SEQUENCE NAME \"{sequenceName}\"))"), GetSchema(), 88);

        PgBackingSequence sequence = Assert.Single(Assert.Single(builder.ToDefinition().Tables).Value.Columns).Identity!.BackingSequence;

        Assert.True(System.Text.Encoding.UTF8.GetByteCount(sequence.Name!.Name) <= 63);
        Assert.Equal(string.Concat(Enumerable.Repeat("😀", 15)), sequence.Name.Name);
        Assert.DoesNotContain("\uFFFD", sequence.Name.Name);
        Assert.Null(sequence.Options);
    }

    [Theory]
    [InlineData("PRIMARY KEY (id)")]
    [InlineData("UNIQUE (id)")]
    [InlineData("EXCLUDE (id WITH =)")]
    public void BackingObjects_UnspecifiedInlineIndexSettingsRemainDistinctFromExplicitSettings(string constraint)
    {
        var first = CreateBuilder();
        first.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT, CONSTRAINT key_name {constraint})"), GetSchema(), 88);
        var second = CreateBuilder();
        second.ProcessStatements(ParseStatements(
            $"CREATE TABLE items (id INT, CONSTRAINT key_name {constraint} USING INDEX TABLESPACE pg_default)"), GetSchema(), 89);
        PgTable omitted = Assert.Single(first.ToDefinition().Tables.Values);
        PgTable configured = Assert.Single(second.ToDefinition().Tables.Values);

        Assert.NotEqual(omitted, configured);
        Assert.DoesNotContain("USING INDEX TABLESPACE", omitted.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());
        Assert.Contains("USING INDEX TABLESPACE", configured.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Theory]
    [InlineData("CACHE 1")]
    [InlineData("INCREMENT 1")]
    [InlineData("NO MINVALUE")]
    [InlineData("NO CYCLE")]
    public void BackingObjects_ExplicitInlineSequenceSettingsRemainDistinctFromUnmanagedSettings(string options)
    {
        var first = CreateBuilder();
        first.ProcessStatements(ParseStatements("CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY)"), GetSchema(), 88);
        var second = CreateBuilder();
        second.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY ({options}))"), GetSchema(), 89);
        PgColumn omitted = Assert.Single(Assert.Single(first.ToDefinition().Tables.Values).Columns);
        PgColumn configured = Assert.Single(Assert.Single(second.ToDefinition().Tables.Values).Columns);

        Assert.NotEqual(omitted, configured);
        Assert.Null(omitted.Identity!.BackingSequence.Options);
        Assert.NotNull(configured.Identity!.BackingSequence.Options);
        Assert.Null(configured.Identity.BackingSequence.Name);
    }

    [Fact]
    public void Exclusions_PreserveKeysOperatorsAndOwnerBackedIndexAndRoundTrip()
    {
        var sources = new SourceManager();
        var builder = CreateBuilder(sources);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (Room INT, Span INT, Label TEXT,
                CONSTRAINT No_Overlap EXCLUDE USING gist
                    (Room WITH =, (App.Bucket(Span)) App.Range_Ops (Siglen = 4) WITH OPERATOR(App.&&))
                INCLUDE (Label) WITH (fillfactor = 70, buffering = on)
                USING INDEX TABLESPACE Fast WHERE (Room > 0) DEFERRABLE INITIALLY DEFERRED)
            """), GetSchema(), 90);

        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);
        PgTableConstraint.Exclusion exclusion = Assert.Single(table.Exclusions.Values);
        PgBackingIndex index = exclusion.BackingIndex;

        Assert.Equal("no_overlap", exclusion.Name!.Name);
        Assert.Equal(new[] { "=", "&&" }, exclusion.Elements.Select(element => element.Operator.Name));
        Assert.Equal("app", exclusion.Elements[1].Operator.Schema!.Name);
        Assert.Equal("room", Assert.IsType<PgKeyPart.Column>(exclusion.Elements[0].Key).Name.Name);
        var expression = Assert.IsType<PgKeyPart.IndexExpression>(exclusion.Elements[1].Key);
        Assert.Equal(new[] { "app", "range_ops" }, expression.OperatorClass!.Name.Values.Select(identifier => identifier.Name));
        Assert.Equal(4, expression.OperatorClass.SignatureLength);
        Assert.Null(index.Name);
        Assert.Equal(BuiltInIndexMethod.Gist, Assert.IsType<IndexMethod.BuiltIn>(exclusion.Method).Method);
        Assert.Equal("fast", index.Tablespace!.Name);
        Assert.Equal("label", Assert.Single(exclusion.IncludedColumns!.Columns).Name);
        Assert.NotNull(exclusion.Predicate);
        Assert.Equal(70U, index.FillFactor);
        Assert.Equal(PgIndexBufferingMode.On, index.Buffering);
        Assert.Null(index.DeduplicateItems);
        Assert.True(exclusion.Options.Deferrable);
        Assert.True(exclusion.Options.InitiallyDeferred);
        Assert.Empty(table.Indexes);
        Assert.Empty(table.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager()));
        Assert.Equal(90, sources.GetSourceRef(new ObjectHandle("catalog", "public", "no_overlap"))?.SourceId);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 91);
        PgTable roundTripped = Assert.Single(rebuilt.ToDefinition().Tables.Values);
        Assert.Equal(table, roundTripped);
        Assert.Equal(table.GetHashCode(), roundTripped.GetHashCode());
    }

    [Theory]
    [InlineData("EXCLUDE (id WITH =)", "EXCLUDE USING btree (id ASC NULLS LAST WITH OPERATOR(=)) NOT DEFERRABLE INITIALLY IMMEDIATE")]
    [InlineData("EXCLUDE USING btree (id DESC WITH =)", "EXCLUDE USING btree (id DESC NULLS FIRST WITH =)")]
    [InlineData("EXCLUDE USING gist (id WITH =) WITH (fillfactor = 70, buffering = on)", "EXCLUDE USING gist (id WITH =) WITH (buffering = on, fillfactor = 70)")]
    [InlineData("EXCLUDE USING btree (id WITH =) WITH (deduplicate_items)", "EXCLUDE USING btree (id WITH =) WITH (deduplicate_items = on)")]
    [InlineData("EXCLUDE USING Custom_Method (id App.Ops (SIGLEN = 32, NUMRANGES = 4) WITH OPERATOR(App.=))", "EXCLUDE USING custom_method (id app.ops (numranges = 4, siglen = 32) WITH OPERATOR(app.=))")]
    public void Exclusions_NormalizeNamesDefaultsAndParameterOrder(string firstClause, string secondClause)
    {
        var first = CreateBuilder();
        var second = CreateBuilder();
        first.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT, CONSTRAINT ex {firstClause})"), GetSchema(), 90);
        second.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT, CONSTRAINT ex {secondClause})"), GetSchema(), 91);

        PgTable expected = Assert.Single(first.ToDefinition().Tables.Values);
        PgTable actual = Assert.Single(second.ToDefinition().Tables.Values);

        Assert.Equal(expected, actual);
        Assert.Equal(expected.GetHashCode(), actual.GetHashCode());
    }

    [Theory]
    [InlineData("INT", "btree", "int4_ops", "=")]
    [InlineData("INT4RANGE", "gist", "range_ops", "&&")]
    [InlineData("INT4MULTIRANGE", "gist", "multirange_ops", "&&")]
    public void Exclusions_CompareVerifiedDefaultBindingsWithoutRewritingSql(string type, string method, string opClass, string op)
    {
        var implicitBuilder = CreateBuilder();
        implicitBuilder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (
                id {type},
                enabled BOOLEAN,
                CONSTRAINT ex EXCLUDE USING {method} (id WITH {op}) WHERE ((enabled)))
            """), GetSchema(), 90);
        var implicitTable = Assert.Single(implicitBuilder.ToDefinition().Tables.Values);

        var explicitBuilder = CreateBuilder();
        explicitBuilder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (
                id {type},
                enabled BOOLEAN,
                CONSTRAINT ex EXCLUDE USING {method} (id pg_catalog.{opClass} WITH OPERATOR(pg_catalog.{op})) WHERE (enabled))
            """), GetSchema(), 91);
        var explicitTable = Assert.Single(explicitBuilder.ToDefinition().Tables.Values);

        Assert.Equal(implicitTable, explicitTable);
        Assert.Equal(implicitTable.GetHashCode(), explicitTable.GetHashCode());

        var implicitKey = Assert.Single(Assert.Single(implicitTable.Exclusions.Values).Elements);
        Assert.Equal(["pg_catalog", opClass], implicitKey.ResolvedOperatorClass!.Values.Select(part => part.Name));
        Assert.Equal("pg_catalog", implicitKey.ResolvedOperator!.Schema!.Name);
        Assert.Null(implicitKey.Key.OperatorClass);
        Assert.Null(implicitKey.Operator.Schema);
        Assert.DoesNotContain(opClass, implicitTable.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());

        string explicitSql = explicitTable.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();
        Assert.Contains(opClass, explicitSql);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(explicitSql), GetSchema(), 92);
        Assert.Equal(explicitTable, Assert.Single(rebuilt.ToDefinition().Tables.Values));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Exclusions_BindTypedExpressionsUsingFinalizedRoutineResults(bool reverseDeclarations)
    {
        var builder = CreateBuilder();
        Statement[] statements = [.. ParseStatements("""
            CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE USING btree ((util.key_value(id)) WITH =));
            CREATE DOMAIN number AS BIGINT;
            CREATE FUNCTION util.key_value(INT) RETURNS number RETURN 1
            """)];
        builder.ProcessStatements(reverseDeclarations ? statements.Reverse() : statements, GetSchema(), 93);

        var element = Assert.Single(Assert.Single(builder.ToDefinition().Tables.GetEntry("items").Exclusions.Values).Elements);
        Assert.Equal("int8_ops", element.ResolvedOperatorClass!.Values[^1].Name);
        Assert.Equal("pg_catalog", element.ResolvedOperator!.Schema!.Name);
    }

    [Fact]
    public void Exclusions_UseTheSearchPathForRepresentedOperatorsAndKeepUnknownReferences()
    {
        var config = PgTestConfig.GetTestConfig([new("extension"), new("pg_catalog"), new("public")]);
        PgOperatorClassCatalog catalog = config.ServerDefaults.OperatorClasses;
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                OperatorClasses = catalog with
                {
                    BinaryOperators = [.. catalog.BinaryOperators, new(new("extension", "="), new("pg_catalog", "int4"))]
                }
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT,
                CONSTRAINT represented EXCLUDE (id WITH =),
                CONSTRAINT external EXCLUDE (id extension.ops WITH OPERATOR(extension.===)))
            """), GetSchema(), 94);

        var exclusions = builder.ToDefinition().Tables.GetEntry("items").Exclusions;
        Assert.Equal("extension", Assert.Single(exclusions[new Identifier("represented")].Elements).ResolvedOperator!.Schema!.Name);
        var external = Assert.Single(exclusions[new Identifier("external")].Elements);
        Assert.Null(external.ResolvedOperatorClass);
        Assert.Null(external.ResolvedOperator);
        Assert.Equal("extension", external.Operator.Schema!.Name);
        Assert.Equal("ops", external.Key.OperatorClass!.Name.Values[^1].Name);
    }

    [Theory]
    [InlineData(false, "extension")]
    [InlineData(true, null)]
    public void Exclusions_OnlyBindAnUnambiguousBinaryCompatibleOperator(bool multipleOverloads, string? resolvedSchema)
    {
        var config = PgTestConfig.GetTestConfig([new("pg_temp"), new("extension")]);
        PgOperatorClassCatalog catalog = config.ServerDefaults.OperatorClasses;
        var varchar = new PgOperatorClassCatalog.SchemaQualifiedName("pg_catalog", "varchar");
        var text = new PgOperatorClassCatalog.SchemaQualifiedName("pg_catalog", "text");
        var bpchar = new PgOperatorClassCatalog.SchemaQualifiedName("pg_catalog", "bpchar");
        List<PgOperatorClassCatalog.BinaryOperator> operators =
        [
            .. catalog.BinaryOperators,
            new(new("pg_temp", "==="), varchar),
            new(new("extension", "==="), text)
        ];
        if (multipleOverloads)
        {
            operators.Add(new(new("extension", "==="), bpchar));
        }
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                OperatorClasses = catalog with
                {
                    BinaryOperators = operators,
                    BinaryCasts = [.. catalog.BinaryCasts, new(varchar, text), new(varchar, bpchar)]
                }
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("CREATE TABLE public.items (id VARCHAR, CONSTRAINT ex EXCLUDE (id WITH ===))"),
            GetSchema(), 94);

        PgTable table = builder.ToDefinition().Tables.GetEntry("items");
        var element = Assert.Single(Assert.Single(table.Exclusions.Values).Elements);
        Assert.Equal(resolvedSchema, element.ResolvedOperator?.Schema?.Name);
        Assert.Null(element.Operator.Schema);
        Assert.Contains("WITH ===", table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Theory]
    [InlineData("anyelement", "INT", true)]
    [InlineData("anycompatible", "INT", true)]
    [InlineData("anynonarray", "INT", true)]
    [InlineData("anynonarray", "INT[]", false)]
    [InlineData("anycompatiblearray", "INT[]", true)]
    [InlineData("anycompatiblearray", "INT", false)]
    public void Exclusions_RespectCatalogOperatorOperandFamilies(string operand, string columnType, bool compatible)
    {
        var config = PgTestConfig.GetTestConfig();
        PgOperatorClassCatalog catalog = config.ServerDefaults.OperatorClasses;
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                OperatorClasses = catalog with
                {
                    BinaryOperators = [.. catalog.BinaryOperators, new(new("public", "==="), new("pg_catalog", operand))]
                }
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id {columnType}, CONSTRAINT ex EXCLUDE (id WITH OPERATOR(public.===)))
            """), GetSchema(), 94);

        var element = Assert.Single(Assert.Single(builder.ToDefinition().Tables.GetEntry("items").Exclusions.Values).Elements);
        Assert.Equal(compatible ? "public" : null, element.ResolvedOperator?.Schema?.Name);
        Assert.Equal("public", element.Operator.Schema?.Name);
    }

    [Theory]
    [InlineData("id + 1")]
    [InlineData("pg_catalog.abs(id)")]
    [InlineData("util.key_value(value => id)")]
    public void Exclusions_PreserveExpressionKeysWhenTheirTypeCannotBeInferred(string expression)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION util.key_value(value INT) RETURNS INT RETURN value;
            CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (({expression}) WITH =))
            """), GetSchema(), 94);

        var element = Assert.Single(Assert.Single(builder.ToDefinition().Tables.GetEntry("items").Exclusions.Values).Elements);
        var key = Assert.IsType<PgKeyPart.IndexExpression>(element.Key);
        Assert.NotNull(key.NormalizedExpression);
        Assert.Null(element.ResolvedOperator);
        Assert.Null(element.ResolvedOperatorClass);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("WITH (deduplicate_items)", true)]
    [InlineData("WITH (deduplicate_items = on)", true)]
    [InlineData("WITH (deduplicate_items = off)", false)]
    public void Exclusions_TypedBooleanOptionPreservesOmissionAndRoundTrips(string options, bool? expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            $"CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (id WITH =) {options})"), GetSchema(), 90);
        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);
        PgBackingIndex index = Assert.Single(table.Exclusions.Values).BackingIndex;

        Assert.Equal(expected, index.DeduplicateItems);
        Assert.Null(index.FillFactor);
        Assert.Null(index.Buffering);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 91);
        Assert.Equal(table, Assert.Single(rebuilt.ToDefinition().Tables.Values));
    }

    [Fact]
    public void Exclusions_QuotedIdentifiersRemainSafeAndRoundTrip()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE "Table; DROP TABLE items" ("Column" INT,
                CONSTRAINT "Constraint; SELECT 1" EXCLUDE USING "Method"
                    ("Column" "App"."Ops" ("siglen" = 4) WITH OPERATOR("App".&&))
                USING INDEX TABLESPACE "Space")
            """), GetSchema(), 90);
        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 91);

        Assert.Equal(table, Assert.Single(rebuilt.ToDefinition().Tables.Values));
        PgTableConstraint.Exclusion exclusion = Assert.Single(table.Exclusions.Values);
        Assert.Equal("Constraint; SELECT 1", exclusion.Name!.Name);
        Assert.Equal("Method", Assert.IsType<IndexMethod.Custom>(exclusion.Method).Method.Name);
        Assert.Equal("App", exclusion.Elements[0].Operator.Schema!.Name);
    }

    [Theory]
    [InlineData("(id WITH =)", "(id WITH <>)")]
    [InlineData("(id WITH =, other WITH =)", "(other WITH =, id WITH =)")]
    [InlineData("USING btree (id WITH =)", "USING hash (id WITH =)")]
    [InlineData("(id WITH =) WHERE (id > 0)", "(id WITH =) WHERE (id > 1)")]
    [InlineData("(id WITH =) INCLUDE (label)", "(id WITH =) INCLUDE (other)")]
    [InlineData("(id WITH =) WITH (fillfactor = 70)", "(id WITH =) WITH (fillfactor = 80)")]
    [InlineData("USING gist (id WITH =) WITH (buffering = on)", "USING gist (id WITH =) WITH (buffering = off)")]
    [InlineData("(id WITH =) WITH (deduplicate_items = on)", "(id WITH =) WITH (deduplicate_items = off)")]
    [InlineData("(id WITH =) NOT DEFERRABLE", "(id WITH =) DEFERRABLE")]
    [InlineData("(id WITH =) DEFERRABLE", "(id WITH =) INITIALLY DEFERRED")]
    [InlineData("(id NULLS FIRST WITH =)", "(id NULLS LAST WITH =)")]
    [InlineData("(id app.first_ops WITH =)", "(id app.second_ops WITH =)")]
    [InlineData("(id app.ops (siglen = 4) WITH =)", "(id app.ops (siglen = 8) WITH =)")]
    [InlineData("(id app.ops (numranges = 4) WITH =)", "(id app.ops (numranges = 8) WITH =)")]
    [InlineData("(id WITH OPERATOR(app.=))", "(id WITH OPERATOR(\"App\".=))")]
    [InlineData("((id + 1) WITH =)", "((id + 2) WITH =)")]
    [InlineData("(label COLLATE app.first WITH =)", "(label COLLATE app.second WITH =)")]
    [InlineData("(id WITH =) USING INDEX TABLESPACE first_space", "(id WITH =) USING INDEX TABLESPACE second_space")]
    public void Exclusions_PreserveMeaningfulDifferences(string firstClause, string secondClause)
    {
        var first = CreateBuilder();
        var second = CreateBuilder();
        first.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT, other INT, label TEXT, CONSTRAINT ex EXCLUDE {firstClause})"), GetSchema(), 90);
        second.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT, other INT, label TEXT, CONSTRAINT ex EXCLUDE {secondClause})"), GetSchema(), 91);

        Assert.NotEqual(Assert.Single(first.ToDefinition().Tables.Values), Assert.Single(second.ToDefinition().Tables.Values));
    }

    [Fact]
    public void Exclusions_DoNotRequireImplicitSequenceNameAllocation()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY);
            CREATE TABLE other (id INT, CONSTRAINT items_id_seq EXCLUDE (id WITH =))
            """), GetSchema(), 90);

        PgDefinition definition = builder.ToDefinition();

        Assert.Null(Assert.Single(definition.Tables[new ObjectHandle("catalog", "public", "items")].Columns).Identity!.BackingSequence.Name);
    }

    [Theory]
    [InlineData("(missing WITH =)")]
    [InlineData("((missing + 1) WITH =)")]
    [InlineData("(id WITH =) INCLUDE (missing)")]
    [InlineData("(id WITH =) WHERE (missing > 0)")]
    public void Exclusions_UnknownColumnsRetainDeclarationSource(string clause)
    {
        var builder = CreateBuilder();
        var statements = ParseStatements($"CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE {clause})");
        builder.ProcessStatements(statements, GetSchema(), 92);

        var error = Assert.ThrowsAny<SqlSyntaxException>(builder.ToDefinition);

        Assert.Equal(new SourceRef(92, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
        Assert.Contains("missing", error.Message);
    }

    [Theory]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT ex CHECK (id > 0), CONSTRAINT Ex EXCLUDE (id WITH =))")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (id WITH =), CONSTRAINT Ex UNIQUE (id))")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (id WITH =) NOT DEFERRABLE INITIALLY DEFERRED)")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (id WITH =) INCLUDE (id))")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (id WITH =) WITH (fillfactor = 9))")]
    public void Exclusions_InvalidOptionsAndDuplicateNamesHaveSources(string sql)
    {
        var builder = CreateBuilder();
        var statements = ParseStatements(sql);

        var error = Assert.ThrowsAny<SqlSyntaxException>(() => builder.ProcessStatements(statements, GetSchema(), 93));

        Assert.Equal(new SourceRef(93, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("TSVECTOR", "tsvector_ops", "", null, null)]
    [InlineData("TSVECTOR", "tsvector_ops", "(siglen = 32)", 32, null)]
    [InlineData("INT[]", "gist__int_ops", "(numranges = 8)", null, 8)]
    [InlineData("INT[]", "app.ops", "(siglen = 32, numranges = 8)", 32, 8)]
    public void Exclusions_TypedOperatorClassOptionsPreserveOmissionAndRoundTrip(string type, string operatorClass,
        string parameters, int? signatureLength, int? numberOfRanges)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            $"CREATE TABLE items (value {type}, CONSTRAINT ex EXCLUDE USING gist (value {operatorClass} {parameters} WITH &&))"), GetSchema(), 93);
        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);
        PgTableConstraint.Exclusion exclusion = Assert.Single(table.Exclusions.Values);
        PgKeyPart.OperatorClassOptions options = Assert.Single(exclusion.Elements).Key.OperatorClass!;

        Assert.Equal(signatureLength, options.SignatureLength);
        Assert.Equal(numberOfRanges, options.NumberOfRanges);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 94);
        PgTable actual = Assert.Single(rebuilt.ToDefinition().Tables.Values);
        Assert.Equal(table, actual);
        Assert.Equal(table.GetHashCode(), actual.GetHashCode());
    }

    [Theory]
    [InlineData("bits = 4")]
    [InlineData("\"Siglen\" = 32")]
    [InlineData("siglen = 0")]
    [InlineData("siglen = 1.5")]
    [InlineData("numranges = 0")]
    [InlineData("numranges = 2147483648")]
    [InlineData("numranges = true")]
    [InlineData("siglen = 'many'")]
    public void Exclusions_RejectUnrepresentedOperatorClassParametersWithSource(string parameters)
    {
        var builder = CreateBuilder();
        var statements = ParseStatements($"CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE USING gist (id app.ops ({parameters}) WITH =))");

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            builder.ProcessStatements(statements, GetSchema(), 93));

        Assert.Equal(new SourceRef(93, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
        Assert.Contains("operator class parameter", error.Clause);
    }

    [Fact]
    public void Exclusions_RejectDuplicateNormalizedOperatorClassParametersWithSource()
    {
        var builder = CreateBuilder();
        var statements = ParseStatements("CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE USING gist (id app.ops (siglen = 32, SIGLEN = 64) WITH =))");

        var error = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() =>
            builder.ProcessStatements(statements, GetSchema(), 93));

        Assert.Equal(new SourceRef(93, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("EXCLUDE (id WITH =) WITH (custom_parameter = 70)")]
    [InlineData("EXCLUDE (id WITH =) WITH (custom_flag)")]
    [InlineData("EXCLUDE USING custom_method (id WITH =) WITH (custom_parameter = 70)")]
    public void Exclusions_RejectUnrepresentedStorageOptionsWithSource(string clause)
    {
        var builder = CreateBuilder();
        var statements = ParseStatements($"CREATE TABLE items (id INT, CONSTRAINT ex {clause})");

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            builder.ProcessStatements(statements, GetSchema(), 93));

        Assert.Equal(new SourceRef(93, statements[0].Meta.Start!.Value, statements[0].Meta.End!.Value), error.ObjectSourceRef);
        Assert.Contains("EXCLUDE index option", error.Clause);
        Assert.Contains("custom_", error.Clause);
    }

    [Theory]
    [InlineData("CREATE TABLE ex (id INT); CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (id WITH =))")]
    [InlineData("CREATE TABLE other (id INT, CONSTRAINT ex UNIQUE (id)); CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (id WITH =))")]
    [InlineData("CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (id WITH =)); CREATE INDEX ex ON items (id)")]
    [InlineData("CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY (SEQUENCE NAME ex), CONSTRAINT ex EXCLUDE (id WITH =))")]
    public void Exclusions_BackingIndexesShareTheRelationNamespace(string sql)
    {
        var builder = CreateBuilder();

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(() =>
        {
            builder.ProcessStatements(ParseStatements(sql), GetSchema(), 94);
            builder.ToDefinition();
        });

        Assert.Equal(94, error.ObjectSourceRef?.SourceId);
        Assert.Contains("ex", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TableModel_ReferencesCanonicalExpressionsAndRelationsWithoutEmission(bool includeReferences)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE parent (id INT CONSTRAINT pk PRIMARY KEY);
            CREATE TABLE items (
                id INT DEFAULT util.default_id(),
                calculated INT GENERATED ALWAYS AS (util.calculate(id)) STORED,
                CONSTRAINT ck CHECK (util.valid(id)),
                CONSTRAINT fk FOREIGN KEY (id) REFERENCES parent (id),
                CONSTRAINT ex EXCLUDE USING gist ((util.bucket(id)) WITH =)
                    WHERE (util.keep(id)));
            CREATE INDEX ix ON items ((util.index_key(id))) WHERE util.index_filter(id)
            """), GetSchema(), 98);
        PgTable table = builder.ToDefinition().Tables[new ObjectHandle("catalog", "public", "items")] with
        {
            PartitionBy = new PgPartitioning(PgPartitionStrategy.List,
                [new PgPartitionKey(ParseExpression("util.partition_key(id)"))]),
            PartitionOf = new PgTablePartition(ObjectIdentifier.FromStrings("catalog", "public", "partition_parent"),
                new PgPartitionBounds.Range(
                    [new PgPartitionBounds.RangeValue.MinValue(), new PgPartitionBounds.RangeValue.ExpressionValue(ParseExpression("util.lower_bound()"))],
                    [new PgPartitionBounds.RangeValue.ExpressionValue(ParseExpression("util.upper_bound()")), new PgPartitionBounds.RangeValue.MaxValue()]))
        };
        var context = new ReferencedItemsManager { Filters = includeReferences ? ObjectNameFilters.All : ObjectNameFilters.None };
        using (context.Enter(ReferencedItemsContext.FromClause))
        {
            ItemRef[] references = [.. table.GetReferencedItems(context)];

            string[] expected = includeReferences
                ? ["public.partition_parent", "util.partition_key", "util.lower_bound", "util.upper_bound",
                    "util.default_id", "util.calculate", "public.parent", "util.valid", "util.bucket",
                    "util.keep", "public.items", "util.index_key", "util.index_filter"]
                : [];
            Assert.All(references, reference => Assert.IsType<ItemRef.ObjectNameRef>(reference));
            Assert.Equal(expected, references.Cast<ItemRef.ObjectNameRef>().Select(reference => reference.Name.ToSql().Replace("\"", "", StringComparison.Ordinal)));
            Assert.Equal(ReferencedItemsContext.FromClause, context.CurrentContext);
        }
        Assert.Null(context.CurrentContext);
    }

    [Fact]
    public void TableModel_OrdinaryTablesReferenceExpressionsWithoutPartitionMetadata()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT DEFAULT util.default_id());
            CREATE INDEX ix ON items ((util.index_key(id)))
            """), GetSchema(), 98);
        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);
        var context = new ReferencedItemsManager { Filters = ObjectNameFilters.All };

        string[] names = [.. table.GetReferencedItems(context).Cast<ItemRef.ObjectNameRef>()
            .Select(reference => reference.Name.ToSql().Replace("\"", "", StringComparison.Ordinal))];

        Assert.Equal(["util.default_id", "public.items", "util.index_key"], names);
        Assert.Null(context.CurrentContext);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TableModel_ListPartitionBoundsReportFunctionsWithoutSentinelOrHashDependencies(bool hasListBound)
    {
        var table = new PgTable(ObjectIdentifier.FromStrings("catalog", "public", "items"), [])
        {
            PartitionOf = new PgTablePartition(ObjectIdentifier.FromStrings("catalog", "public", "parent"),
                hasListBound ? new PgPartitionBounds.List([ParseExpression("util.bound_value()")]) : new PgPartitionBounds.Hash(4, 1))
        };
        var context = new ReferencedItemsManager { Filters = ObjectNameFilters.All };

        string[] names = [.. table.GetReferencedItems(context).Cast<ItemRef.ObjectNameRef>().Select(reference => reference.Name.ToSql())];

        Assert.Equal(hasListBound ? ["public.parent", "util.bound_value"] : ["public.parent"], names);
        Assert.Null(context.CurrentContext);
    }

    [Theory]
    [InlineData("01 + (0x10 * 0b10)", "(1) + 16 * 2")]
    [InlineData("1_000 + .25", "1000 + 0.25")]
    [InlineData("0001.20E+002 + 0o10", "1.20e2 + 8")]
    [InlineData("1.20e-002 + 00", "01.20E-2 + 0")]
    [InlineData("UTIL.compute((0x10))", "util.COMPUTE(16)")]
    [InlineData("compute(01)", "\"compute\"(1)")]
    public void ComparisonExpressions_EquivalentSpellingsProduceEqualTables(string left, string right)
    {
        PgTable first = BuildExpressionTable(left);
        PgTable second = BuildExpressionTable(right);

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        var rebuilt = CreateBuilder();
        var manager = PgTestConfig.GetDifferFormatManager();
        string sql = first.ToCreateStatement(true, manager).ToSql() + "; "
            + string.Join("; ", first.ToCreateIndexStatements(true, manager).Select(index => index.ToSql()));
        rebuilt.ProcessStatements(ParseStatements(sql), GetSchema(), 99);
        Assert.Equal(first, Assert.Single(rebuilt.ToDefinition().Tables.Values));
    }

    [Theory]
    [InlineData("0xFF", "0255")]
    [InlineData("0b1_000", "8")]
    [InlineData("0o77", "63")]
    [InlineData("000000000000000000000000000123456789012345678901234567890", "123456789012345678901234567890")]
    [InlineData(".2500", "0.2500")]
    public void ComparisonExpressions_ParenthesizedLiteralDefaultsMatchBareLiterals(string left, string right)
    {
        var first = CreateBuilder();
        first.ProcessStatements(ParseStatements($"CREATE TABLE items (id NUMERIC DEFAULT (({left})))"), GetSchema(), 99);
        var second = CreateBuilder();
        second.ProcessStatements(ParseStatements($"CREATE TABLE items (id NUMERIC DEFAULT {right})"), GetSchema(), 99);

        PgTable firstTable = Assert.Single(first.ToDefinition().Tables.Values);
        PgTable secondTable = Assert.Single(second.ToDefinition().Tables.Values);
        Assert.Equal(firstTable, secondTable);
        Assert.Equal(firstTable.GetHashCode(), secondTable.GetHashCode());
    }

    [Theory]
    [InlineData("(1 + 2) * 3", "1 + 2 * 3")]
    [InlineData("1 - 2", "2 - 1")]
    [InlineData("1 + 2", "1 + 3")]
    [InlineData("1", "1.0")]
    [InlineData("1.0", "1.00")]
    [InlineData("CAST(1 AS INT)", "CAST(1 AS BIGINT)")]
    [InlineData("CAST('1' AS INT)", "'1'")]
    [InlineData("util.compute(1)", "util.other(1)")]
    [InlineData("""util."Compute"(1)""", "util.compute(1)")]
    public void ComparisonExpressions_PreserveMeaningfulDifferences(string left, string right)
    {
        PgTable first = BuildExpressionTable(left);
        PgTable second = BuildExpressionTable(right);

        Assert.NotEqual(first, second);
        Assert.NotEqual(first.Columns[1].Default, second.Columns[1].Default);
        Assert.NotEqual(first.Columns[2].Generated, second.Columns[2].Generated);
        Assert.NotEqual(Assert.Single(first.Checks.Values), Assert.Single(second.Checks.Values));
        Assert.NotEqual(Assert.Single(first.Exclusions.Values), Assert.Single(second.Exclusions.Values));
        Assert.NotEqual(Assert.Single(first.Indexes.Values), Assert.Single(second.Indexes.Values));
    }

    [Fact]
    public void ComparisonExpressions_CanonicalizeCastsOfTypedConstants()
    {
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));
        (string Sql, string Equivalent)[] cases =
        [
            ("CAST('1' AS INT)", "1"),
            ("'-1'::integer", "-1"),
            ("'t'::boolean", "true"),
            ("'value'::text", "'value'"),
            ("'Y'::bpchar", "'Y'"),
            ("'Y'::character(1)", "'Y'"),
            ("NULL::bpchar", "NULL"),
            ("'2020-01-01'::date", "DATE '2020-01-01'"),
            ("'14 days'::interval", "INTERVAL '14 days'"),
            ("'english'::regconfig", "'english'")
        ];

        foreach ((string sql, string equivalent) in cases)
        {
            Expression parsed = ParseExpression(sql);

            Assert.Equal(
                normalizer.NormalizeExpression(ParseExpression(equivalent)),
                normalizer.NormalizeExpression(parsed));
            Assert.IsType<Cast>(normalizer.NormalizeExpressionNoFlatten(parsed));
        }
    }

    [Theory]
    [InlineData("'5'::smallint", "5")]
    [InlineData("'-5'::smallint", "-5")]
    [InlineData("'9000000000'::bigint", "9000000000")]
    [InlineData("'-9000000000'::bigint", "-9000000000")]
    [InlineData("'abc'::bpchar(3)", "'abc'")]
    [InlineData("'english'::pg_catalog.regconfig", "'english'")]
    [InlineData("' TRUE '::boolean", "true")]
    [InlineData("'yes'::boolean", "true")]
    [InlineData("'y'::boolean", "true")]
    [InlineData("'on'::boolean", "true")]
    [InlineData("'1'::boolean", "true")]
    [InlineData("'false'::boolean", "false")]
    [InlineData("'f'::boolean", "false")]
    [InlineData("'no'::boolean", "false")]
    [InlineData("'n'::boolean", "false")]
    [InlineData("'off'::boolean", "false")]
    [InlineData("'0'::boolean", "false")]
    public void ComparisonExpressions_CanonicalizeTypedConstantSpellings(string sql, string equivalent)
    {
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));

        Assert.Equal(
            normalizer.NormalizeExpression(ParseExpression(equivalent)),
            normalizer.NormalizeExpression(ParseExpression(sql)));
    }

    [Theory]
    [InlineData("'not an integer'::integer")]
    [InlineData("'2147483648'::integer")]
    [InlineData("'70000'::smallint")]
    [InlineData("'ab'::bpchar(3)")]
    [InlineData("'english'::\"regconfig\"")]
    [InlineData("'not a boolean'::boolean")]
    [InlineData("'o'::boolean")]
    [InlineData("'of'::boolean")]
    [InlineData("'tru'::boolean")]
    public void ComparisonExpressions_PreserveInvalidConstantCasts(string sql)
    {
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));

        Assert.IsType<Cast>(normalizer.NormalizeExpression(ParseExpression(sql)));
    }

    [Fact]
    public void ComparisonExpressions_FlatteningIsIdempotentAndDoesNotAffectEmission()
    {
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));
        Expression parsed = ParseExpression("(ID + 0x10) * 03");

        Expression comparison = normalizer.NormalizeExpression(parsed);
        Expression printable = normalizer.NormalizeExpressionNoFlatten(parsed);

        Assert.Equal(normalizer.NormalizeExpression(ParseExpression("(id + 16) * 3")), comparison);
        Assert.Equal(comparison, normalizer.NormalizeExpression(comparison));
        Assert.Equal(printable, normalizer.NormalizeExpressionNoFlatten(printable));
        Assert.Equal(comparison, normalizer.NormalizeExpression(ParseExpression(printable.ToSql())));
        Assert.Contains("0x10", printable.ToSql());
        Assert.NotEqual(comparison, normalizer.NormalizeExpression(ParseExpression("id + 16 * 3")));
    }

    [Theory]
    [InlineData("COALESCE(1, 2)", "coalesce(1, 2)", "\"coalesce\"(1, 2)")]
    [InlineData("GREATEST(1, 2)", "greatest(1, 2)", "\"greatest\"(1, 2)")]
    [InlineData("LEAST(1, 2)", "least(1, 2)", "\"least\"(1, 2)")]
    [InlineData("NULLIF(1, 2)", "nullif(1, 2)", "\"nullif\"(1, 2)")]
    [InlineData("CURRENT_DATE", "current_date", "\"current_date\"()")]
    [InlineData("CURRENT_TIME", "current_time", "\"current_time\"()")]
    [InlineData("CURRENT_TIMESTAMP(2)", "current_timestamp(2)", "\"current_timestamp\"(2)")]
    [InlineData("LOCALTIME", "localtime", "\"localtime\"()")]
    [InlineData("LOCALTIMESTAMP", "localtimestamp", "\"localtimestamp\"()")]
    [InlineData("CURRENT_ROLE", "current_role", "\"current_role\"()")]
    [InlineData("CURRENT_USER", "current_user", "\"current_user\"()")]
    [InlineData("SESSION_USER", "session_user", "\"session_user\"()")]
    [InlineData("SYSTEM_USER", "system_user", "\"system_user\"()")]
    [InlineData("USER", "user", "\"user\"()")]
    [InlineData("CURRENT_CATALOG", "current_catalog", "\"current_catalog\"()")]
    [InlineData("CURRENT_SCHEMA", "current_schema", "\"current_schema\"()")]
    public void ComparisonExpressions_KeywordFunctionsRemainPrintableAndDistinctFromQuotedCalls(string sql, string equivalent, string quoted)
    {
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));
        Expression parsed = ParseExpression(sql);

        Expression comparison = normalizer.NormalizeExpression(parsed);
        Expression printable = normalizer.NormalizeExpressionNoFlatten(parsed);

        Assert.Equal(normalizer.NormalizeExpression(ParseExpression(equivalent)), comparison);
        Assert.NotEqual(normalizer.NormalizeExpression(ParseExpression(quoted)), comparison);
        Assert.Equal(parsed, ParseExpression(printable.ToSql()));
    }

    [Theory]
    [InlineData("compute(1)", "\"compute\"(1)")]
    [InlineData("LOWER('X')", "\"lower\"('X')")]
    [InlineData("util.compute(1)", "\"util\".\"compute\"(1)")]
    [InlineData("util.lower('X')", "\"util\".\"lower\"('X')")]
    public void ComparisonExpressions_OrdinaryFunctionNamesIgnoreOptionalQuotes(string sql, string equivalent)
    {
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));
        Expression parsed = ParseExpression(sql);

        Expression comparison = normalizer.NormalizeExpression(parsed);
        Expression expected = normalizer.NormalizeExpression(ParseExpression(equivalent));

        Assert.Equal(expected, comparison);
        Assert.Equal(expected.GetHashCode(), comparison.GetHashCode());
        Assert.Equal(comparison, normalizer.NormalizeExpression(comparison));
        Assert.Equal(parsed, ParseExpression(normalizer.NormalizeExpressionNoFlatten(parsed).ToSql()));
    }

    [Fact]
    public void ComparisonExpressions_KeywordDistinctionDoesNotDependOnConfiguredQuoting()
    {
        var config = PgTestConfig.GetTestConfig() with { QuoteStyle = QuoteStyle.None };
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));

        Expression keyword = normalizer.NormalizeExpression(ParseExpression("coalesce(1, 2)"));
        Expression quoted = normalizer.NormalizeExpression(ParseExpression("\"coalesce\"(1, 2)"));

        Assert.NotEqual(keyword, quoted);
        Assert.Equal(quoted, normalizer.NormalizeExpression(quoted));
    }

    [Theory]
    [InlineData("localtime")]
    [InlineData("localtimestamp")]
    [InlineData("current_role")]
    [InlineData("session_user")]
    [InlineData("user")]
    [InlineData("current_catalog")]
    [InlineData("current_schema")]
    public void ComparisonExpressions_QuotedKeywordFunctionNamesRemainQuoted(string name)
    {
        var config = PgTestConfig.GetTestConfig() with { QuoteStyle = QuoteStyle.None };
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));
        Expression expression = ParseExpression($"\"{name}\"()");

        var normalized = Assert.IsType<FunctionCall>(normalizer.NormalizeExpression(expression));

        Assert.Equal(QuoteStyle.Ansi, Assert.Single(normalized.Name.Values).QuoteStyle);
        Assert.Equal(normalized, normalizer.NormalizeExpression(normalized));
    }

    [Fact]
    public void ComparisonExpressions_CteBodiesRetainPostgresFunctionAndLiteralNormalization()
    {
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));
        var first = Assert.IsType<Select>(ParseStatement("WITH values_cte AS (SELECT coalesce(0x10, 01) AS value) SELECT value FROM values_cte"));
        var second = Assert.IsType<Select>(ParseStatement("WITH values_cte AS (SELECT coalesce(16, 1) AS value) SELECT value FROM values_cte"));
        var quoted = Assert.IsType<Select>(ParseStatement("WITH values_cte AS (SELECT \"coalesce\"(16, 1) AS value) SELECT value FROM values_cte"));

        Select normalized = normalizer.NormalizeSelect(first);

        Assert.Equal(normalizer.NormalizeSelect(second), normalized);
        Assert.NotEqual(normalizer.NormalizeSelect(quoted), normalized);
    }

    [Theory]
    [InlineData("-0001.20E+002", "-1.20e2")]
    [InlineData("+0001", "1")]
    [InlineData("-000", "-0")]
    public void ComparisonExpressions_SignedNumericValuesNormalizeWithoutLosingTheirSign(string value, string expected)
    {
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));
        var expression = new LiteralValue(new Value.Number(value, false));

        var normalized = Assert.IsType<LiteralValue>(normalizer.NormalizeExpression(expression));

        Assert.Equal(expected, Assert.IsType<Value.Number>(normalized.Value).Value);
        Assert.Equal(expression, normalizer.NormalizeExpressionNoFlatten(expression));
    }

    [Theory]
    [InlineData("CURRENT_DATE")]
    [InlineData("CURRENT_TIME")]
    [InlineData("CURRENT_TIMESTAMP")]
    [InlineData("LOCALTIME")]
    [InlineData("LOCALTIME(3)")]
    [InlineData("LOCALTIMESTAMP")]
    [InlineData("LOCALTIMESTAMP(3)")]
    [InlineData("CURRENT_ROLE")]
    [InlineData("CURRENT_USER")]
    [InlineData("SESSION_USER")]
    [InlineData("SYSTEM_USER")]
    [InlineData("USER")]
    [InlineData("CURRENT_CATALOG")]
    [InlineData("CURRENT_SCHEMA")]
    public void KeywordDefaults_EmitWithoutIdentifierQuotesOrInventedParentheses(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (value TEXT DEFAULT {sql})"), GetSchema(), 100);
        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);

        CreateTable emitted = table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());

        var column = Assert.IsType<StatementColumn.Typed>(Assert.Single(emitted.Columns));
        var defaultValue = Assert.Single(column.Options.OfType<StatementColumnOption.Default.DefaultExpression>());
        Assert.Equal(sql, defaultValue.Expression.ToSql());
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(emitted.ToSql()), GetSchema(), 101);
        Assert.Equal(table, Assert.Single(rebuilt.ToDefinition().Tables.Values));
    }

    [Theory]
    [InlineData("CREATE TYPE Widget (INPUT = Widget_In, OUTPUT = Widget_Out)", typeof(PgCustomType.Base))]
    [InlineData("CREATE TYPE Widget AS RANGE (SUBTYPE = INT)", typeof(PgCustomType.Range))]
    public void TypeConstruction_NewVariantsAreCanonicalAndRoundTrip(string sql, Type expectedType)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 91);
        if (expectedType == typeof(PgCustomType.Base))
        {
            AddBaseTypeIo(builder, "widget", "widget_in", "widget_out");
        }

        PgDefinition definition = builder.ToDefinition();
        PgCustomType type = Assert.Single(definition.CustomTypes.Values);

        Assert.IsType(expectedType, type);
        Assert.Equal("widget", type.Name.Name);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 92);
        AddSupportFunctions(rebuilt, definition);
        PgCustomType roundTripped = Assert.Single(rebuilt.ToDefinition().CustomTypes.Values);
        Assert.Equal(type, roundTripped);
        Assert.Equal(type.GetHashCode(), roundTripped.GetHashCode());
        Assert.StartsWith("CREATE TYPE \"widget\"", type.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Fact]
    public void TypeConstruction_RangesPreserveOptionsAndResolveForwardSubtypeReferences()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE Span AS RANGE (
                SUBTYPE = Label,
                SUBTYPE_OPCLASS = App.Label_Ops,
                COLLATION = "C",
                CANONICAL = App.Normalize,
                SUBTYPE_DIFF = "App"."Difference",
                MULTIRANGE_TYPE_NAME = App.Spans);
            CREATE DOMAIN Label AS INT;
            CREATE TABLE items (span Span);
            CREATE FUNCTION App.Normalize(Span) RETURNS Span IMMUTABLE LANGUAGE C AS 'opaque';
            CREATE FUNCTION "App"."Difference"(Label, Label) RETURNS DOUBLE PRECISION IMMUTABLE LANGUAGE C AS 'opaque'
            """), GetSchema(), 93);

        PgDefinition definition = builder.ToDefinition();
        var range = Assert.IsType<PgCustomType.Range>(definition.CustomTypes[new ObjectHandle("catalog", "public", "span", PgNameScopes.Type)]);

        Assert.Equal("label", Assert.IsType<PgDataType.Custom>(range.Subtype).Name.Name);
        Assert.Equal("\"app\".\"label_ops\"", range.SubtypeOpClass?.ToSql());
        Assert.Equal("\"C\"", range.Collation?.ToSql());
        Assert.Equal("\"app\".\"normalize\"", range.Canonical?.Name.ToSql());
        Assert.Equal("\"App\".\"Difference\"", range.SubtypeDiff?.Name.ToSql());
        Assert.Equal("\"app\".\"spans\"", range.MultirangeTypeName?.ToSql());
        Assert.Equal(range.Name, Assert.IsType<PgDataType.Custom>(Assert.Single(Assert.Single(definition.Tables.Values).Columns).DataType).Name);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", definition.CustomTypes.Values.Select(type => type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()))), GetSchema(), 94);
        AddSupportFunctions(rebuilt, definition);
        Assert.Equal(definition.CustomTypes, rebuilt.ToDefinition().CustomTypes);
    }

    [Fact]
    public void TypeConstruction_BaseTypesApplyKnownDefaultsIndependentlyOfOptionOrder()
    {
        var implicitBuilder = CreateBuilder();
        implicitBuilder.ProcessStatements(ParseStatements("CREATE TYPE widget (INPUT = widget_in, OUTPUT = widget_out)"), GetSchema(), 95);
        AddBaseTypeIo(implicitBuilder, "widget", "widget_in", "widget_out");

        var explicitBuilder = CreateBuilder();
        explicitBuilder.ProcessStatements(ParseStatements("""
            CREATE TYPE widget (
                COLLATABLE = off, DELIMITER = ',', PREFERRED = no, CATEGORY = 'U',
                STORAGE = plain, ALIGNMENT = int4, PASSEDBYVALUE = FALSE,
                INTERNALLENGTH = VARIABLE, OUTPUT = widget_out, INPUT = widget_in)
            """), GetSchema(), 96);
        AddBaseTypeIo(explicitBuilder, "widget", "widget_in", "widget_out");

        var implicitType = Assert.IsType<PgCustomType.Base>(Assert.Single(implicitBuilder.ToDefinition().CustomTypes.Values));
        PgCustomType explicitType = Assert.Single(explicitBuilder.ToDefinition().CustomTypes.Values);

        Assert.Equal(implicitType, explicitType);
        Assert.Equal(implicitType.GetHashCode(), explicitType.GetHashCode());
        Assert.IsType<PgInternalTypeLength.Variable>(implicitType.Options.InternalLength);
        Assert.False(implicitType.Options.PassedByValue);
        Assert.Equal(PgTypeAlignment.Int4, implicitType.Options.Alignment);
        Assert.Equal(PgColumnStorageMode.Plain, implicitType.Options.Storage);
        Assert.Null(implicitType.Options.Default);
    }

    [Fact]
    public void TypeConstruction_BaseTypesPreserveTypedOptionsAndBindSupportFunctions()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE Widget (
                INPUT = App.Read, OUTPUT = "App"."Write",
                RECEIVE = App.Receive, SEND = App.Send,
                TYPMOD_IN = App.Mod_In, TYPMOD_OUT = App.Mod_Out,
                ANALYSE = App.Analyze, SUBSCRIPT = App.Subscript,
                INTERNALLENGTH = +8, PASSEDBYVALUE,
                ALIGNMENT = double, STORAGE = plain,
                CATEGORY = 'N', PREFERRED = yes,
                DEFAULT = 'it''s a value', ELEMENT = INTEGER, DELIMITER = ';', COLLATABLE = 1);
            CREATE FUNCTION App.Read(CSTRING, OID, INTEGER) RETURNS Widget LANGUAGE C AS 'opaque';
            CREATE FUNCTION "App"."Write"(Widget) RETURNS CSTRING LANGUAGE C AS 'opaque';
            CREATE FUNCTION App.Receive(INTERNAL, pg_catalog.oid, INT) RETURNS Widget LANGUAGE C AS 'opaque';
            CREATE FUNCTION App.Send(Widget) RETURNS BYTEA LANGUAGE C AS 'opaque';
            CREATE FUNCTION App.Mod_In(CSTRING[]) RETURNS INT LANGUAGE C AS 'opaque';
            CREATE FUNCTION App.Mod_Out(INT) RETURNS CSTRING LANGUAGE C AS 'opaque';
            CREATE FUNCTION App.Analyze(INTERNAL) RETURNS BOOL LANGUAGE C AS 'opaque';
            CREATE FUNCTION App.Subscript(INTERNAL) RETURNS INTERNAL LANGUAGE C AS 'opaque'
            """), GetSchema(), 97);

        PgDefinition definition = builder.ToDefinition();
        var type = Assert.IsType<PgCustomType.Base>(Assert.Single(definition.CustomTypes.Values));
        PgBaseTypeOptions options = type.Options;

        Assert.Equal("\"app\".\"read\"", options.Input.Name.ToSql());
        Assert.Equal(["CSTRING", "pg_catalog.oid", "INT"], options.Input.Parameters!.Value);
        Assert.Equal("\"App\".\"Write\"", options.Output.Name.ToSql());
        Assert.Equal("\"app\".\"receive\"", options.Receive?.Name.ToSql());
        Assert.Equal(["INTERNAL", "pg_catalog.oid", "INT"], options.Receive!.Parameters!.Value);
        Assert.Equal("\"app\".\"send\"", options.Send?.Name.ToSql());
        Assert.Equal("\"app\".\"mod_in\"", options.TypmodIn?.Name.ToSql());
        Assert.Equal("\"app\".\"mod_out\"", options.TypmodOut?.Name.ToSql());
        Assert.Equal("\"app\".\"analyze\"", options.Analyze?.Name.ToSql());
        Assert.Equal("\"app\".\"subscript\"", options.Subscript?.Name.ToSql());
        Assert.Equal(8u, Assert.IsType<PgInternalTypeLength.Fixed>(options.InternalLength).Value);
        Assert.True(options.PassedByValue);
        Assert.Equal(PgTypeAlignment.Double, options.Alignment);
        Assert.Equal(PgColumnStorageMode.Plain, options.Storage);
        Assert.Equal("N", options.Category);
        Assert.True(options.Preferred);
        Assert.Equal("it's a value", options.Default);
        Assert.IsType<DataType.Int>(options.Element);
        Assert.Equal(";", options.Delimiter);
        Assert.True(options.Collatable);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 98);
        AddSupportFunctions(rebuilt, definition);
        Assert.Equal(type, Assert.Single(rebuilt.ToDefinition().CustomTypes.Values));
    }

    [Theory]
    [InlineData(false, "\"pg_catalog\".\"int4range_subdiff\"")]
    [InlineData(true, "\"app\".\"int4range_subdiff\"")]
    public void TypeSupportFunctions_RangeDiffFollowsExactSignatureAndCatalogSearchPath(bool explicitCatalog, string expectedName)
    {
        var config = PgTestConfig.GetTestConfig(searchPath: explicitCatalog
            ? [new Identifier("app"), new Identifier("pg_catalog")]
            : [new Identifier("app")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE span AS RANGE (SUBTYPE = INTEGER, SUBTYPE_DIFF = int4range_subdiff);
            CREATE FUNCTION app.int4range_subdiff(INT, INT) RETURNS FLOAT8 IMMUTABLE LANGUAGE C AS 'opaque';
            CREATE FUNCTION app.int4range_subdiff(BIGINT, BIGINT) RETURNS FLOAT8 IMMUTABLE LANGUAGE C AS 'opaque'
            """), GetSchema(), 45);

        var range = Assert.IsType<PgCustomType.Range>(Assert.Single(builder.ToDefinition().CustomTypes.Values));

        Assert.NotNull(range.SubtypeDiff);
        Assert.Equal(expectedName, range.SubtypeDiff.Name.ToSql());
        Assert.Equal(["INT", "INT"], range.SubtypeDiff.Parameters!.Value);
    }

    [Fact]
    public void TypeSupportFunctions_ImplicitAndExplicitRawArrayHandlersAreEquivalent()
    {
        const string sql = "CREATE TYPE vector (INPUT = read_vector, OUTPUT = write_vector, INTERNALLENGTH = 8, ELEMENT = INT";
        var implicitBuilder = CreateBuilder();
        implicitBuilder.ProcessStatements(ParseStatements(sql + ")"), GetSchema(), 45);
        AddBaseTypeIo(implicitBuilder, "vector", "read_vector", "write_vector");
        var explicitBuilder = CreateBuilder();
        explicitBuilder.ProcessStatements(ParseStatements(sql + ", SUBSCRIPT = pg_catalog.raw_array_subscript_handler)"), GetSchema(), 46);
        AddBaseTypeIo(explicitBuilder, "vector", "read_vector", "write_vector");

        var inferred = Assert.IsType<PgCustomType.Base>(Assert.Single(implicitBuilder.ToDefinition().CustomTypes.Values));

        Assert.Equal(Assert.Single(explicitBuilder.ToDefinition().CustomTypes.Values), inferred);
        Assert.Equal(["INTERNAL"], inferred.Options.Subscript!.Parameters!.Value);
    }

    [Theory]
    [InlineData("", typeof(SqlSyntaxException.TypeSupportFunctionNotFound))]
    [InlineData("CREATE PROCEDURE read_scalar(CSTRING) LANGUAGE C AS 'opaque'", typeof(SqlSyntaxException.TypeSupportFunctionNotFound))]
    [InlineData("CREATE FUNCTION read_scalar(CSTRING, INT DEFAULT 0) RETURNS scalar LANGUAGE C AS 'opaque'", typeof(SqlSyntaxException.TypeSupportFunctionNotFound))]
    [InlineData("CREATE FUNCTION read_scalar(CSTRING) RETURNS SETOF scalar LANGUAGE C AS 'opaque'", typeof(SqlSyntaxException.InvalidTypeSupportFunctionResult))]
    [InlineData("CREATE FUNCTION read_scalar(CSTRING) RETURNS INT LANGUAGE C AS 'opaque'", typeof(SqlSyntaxException.InvalidTypeSupportFunctionResult))]
    [InlineData("""
        CREATE FUNCTION read_scalar(CSTRING) RETURNS scalar LANGUAGE C AS 'opaque';
        CREATE FUNCTION read_scalar(CSTRING, OID, INT) RETURNS scalar LANGUAGE C AS 'opaque'
        """, typeof(SqlSyntaxException.AmbiguousTypeSupportFunction))]
    public void TypeSupportFunctions_ReportUnusableInputFunctionsAtTheReference(string functions, Type diagnostic)
    {
        const string declaration = "CREATE TYPE scalar (INPUT = read_scalar, OUTPUT = write_scalar)";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(declaration, sourceId: 47), GetSchema(), 47);
        builder.ProcessStatements(ParseStatements(functions, sourceId: 48), GetSchema(), 48);

        var error = Assert.IsType<SqlSyntaxException>(Assert.Throws(diagnostic, () => builder.ToDefinition()), exactMatch: false);

        Assert.Equal(47, error.ObjectSourceRef?.SourceId);
        Assert.Equal(declaration.IndexOf("read_scalar", StringComparison.Ordinal), error.ObjectSourceRef?.Start);
    }

    [Fact]
    public void TypeSupportFunctions_UseDeclarationSourceWhenFunctionNameHasNoSpan()
    {
        var declaration = Assert.IsType<CreateType.PgBase>(ParseStatement(
            "CREATE TYPE scalar (INPUT = read_scalar, OUTPUT = write_scalar)"));
        var builder = CreateBuilder();
        builder.ProcessStatements([declaration with
        {
            Options = declaration.Options.Map(option => option is PgStatementBaseTypeOption.Input
                ? new PgStatementBaseTypeOption.Input(new ObjectName(new Identifier("read_scalar")))
                : option)
        }], GetSchema(), 47);

        var error = Assert.Throws<SqlSyntaxException.TypeSupportFunctionNotFound>(builder.ToDefinition);

        Assert.Contains("read_scalar", error.Message);
        Assert.Equal(new SourceRef(47, declaration.Meta.Start!.Value, declaration.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("INTERNALLENGTH = 8, ELEMENT = TEXT")]
    [InlineData("INTERNALLENGTH = VARIABLE, ELEMENT = INT")]
    [InlineData("INTERNALLENGTH = 8, PASSEDBYVALUE, ELEMENT = INT")]
    public void TypeSupportFunctions_RejectElementWithoutEligibleImplicitHandler(string options)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            $"CREATE TYPE vector (INPUT = read_vector, OUTPUT = write_vector, {options})"),
            GetSchema(), 49);
        AddBaseTypeIo(builder, "vector", "read_vector", "write_vector");

        var error = Assert.Throws<SqlSyntaxException.ElementTypeRequiresSubscript>(builder.ToDefinition);

        Assert.Equal(49, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("LIKE = template", null)]
    [InlineData("LIKE = \"template\", INTERNALLENGTH = 16", 16u)]
    public void TypeConstruction_BaseTypeLikeResolvesInheritedProperties(string options, uint? length)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TYPE widget (INPUT = widget_in, OUTPUT = widget_out, {options});
            CREATE TYPE template (INPUT = template_in, OUTPUT = template_out)
            """), GetSchema(), 99);
        AddBaseTypeIo(builder, "widget", "widget_in", "widget_out");
        AddBaseTypeIo(builder, "template", "template_in", "template_out");

        var type = Assert.IsType<PgCustomType.Base>(builder.ToDefinition().CustomTypes[new ObjectHandle("catalog", "public", "widget", PgNameScopes.Type)]);

        Assert.Null(type.Options.Like);
        if (length == null)
        {
            Assert.IsType<PgInternalTypeLength.Variable>(type.Options.InternalLength);
        }
        else
        {
            Assert.Equal(length, Assert.IsType<PgInternalTypeLength.Fixed>(type.Options.InternalLength).Value);
        }
        Assert.False(type.Options.PassedByValue);
        Assert.Equal(PgTypeAlignment.Int4, type.Options.Alignment);
        Assert.Equal(PgColumnStorageMode.Plain, type.Options.Storage);
    }

    [Theory]
    [InlineData("INPUT = App.Read, OUTPUT = App.Write, DEFAULT = E'it\\x27s a value'")]
    [InlineData("INPUT = App.Read, OUTPUT = App.Write, DEFAULT = U&'it\\0027s a value'")]
    [InlineData("INPUT = App.Read, OUTPUT = App.Write, DEFAULT = $$it's a value$$")]
    public void TypeConstruction_BaseTypeStringSpellingsHaveTheSameCanonicalValues(string options)
    {
        var first = CreateBuilder();
        first.ProcessStatements(ParseStatements($"CREATE TYPE widget ({options})"), GetSchema(), 100);
        AddBaseTypeIo(first, "widget", "app.read", "app.write");
        var second = CreateBuilder();
        second.ProcessStatements(ParseStatements("CREATE TYPE widget (INPUT = App.Read, OUTPUT = App.Write, DEFAULT = 'it''s a value')"), GetSchema(), 101);
        AddBaseTypeIo(second, "widget", "app.read", "app.write");

        PgCustomType type = Assert.Single(first.ToDefinition().CustomTypes.Values);
        PgCustomType equivalent = Assert.Single(second.ToDefinition().CustomTypes.Values);

        Assert.Equal(equivalent, type);
        Assert.Equal(equivalent.GetHashCode(), type.GetHashCode());
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 102);
        AddBaseTypeIo(rebuilt, "widget", "app.read", "app.write");
        Assert.Equal(type, Assert.Single(rebuilt.ToDefinition().CustomTypes.Values));
    }

    [Fact]
    public void TypeConstruction_BaseTypeTextWithConsecutiveApostrophesRemainsPrintable()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            "CREATE TYPE widget (INPUT = App.Read, OUTPUT = App.Write, DEFAULT = 'a''''b', DELIMITER = '''')"), GetSchema(), 100);
        AddBaseTypeIo(builder, "widget", "app.read", "app.write");

        var type = Assert.IsType<PgCustomType.Base>(Assert.Single(builder.ToDefinition().CustomTypes.Values));
        Assert.Equal("a''b", type.Options.Default);
        Assert.Equal("'", type.Options.Delimiter);
        string sql = type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();
        Assert.Contains("DEFAULT = 'a''''b'", sql);
        Assert.Contains("DELIMITER = ''''", sql);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(sql), GetSchema(), 101);
        AddBaseTypeIo(rebuilt, "widget", "app.read", "app.write");
        Assert.Equal(type, Assert.Single(rebuilt.ToDefinition().CustomTypes.Values));
    }

    [Fact]
    public void TypeConstruction_DomainExpressionsUseComparisonNormalizationWithoutChangingPrintableSyntax()
    {
        var first = CreateBuilder();
        first.ProcessStatements(ParseStatements("CREATE DOMAIN amount AS INT DEFAULT (0x10 + 01) CONSTRAINT ck CHECK (VALUE > 000)"), GetSchema(), 100);
        var second = CreateBuilder();
        second.ProcessStatements(ParseStatements("CREATE DOMAIN amount AS INT DEFAULT (16 + 1) CONSTRAINT ck CHECK (VALUE > 0)"), GetSchema(), 101);

        var domain = Assert.IsType<PgCustomType.Domain>(Assert.Single(first.ToDefinition().CustomTypes.Values));
        var equivalent = Assert.IsType<PgCustomType.Domain>(Assert.Single(second.ToDefinition().CustomTypes.Values));

        Assert.Equal(domain, equivalent);
        Assert.Equal(domain.GetHashCode(), equivalent.GetHashCode());
        Assert.Contains("0x10", domain.Default!.ToSql());
        Assert.Contains("000", Assert.IsType<PgDomainConstraint.Check>(Assert.Single(domain.Constraints)).Expression.ToSql());
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(domain.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 102);
        Assert.Equal(domain, Assert.Single(rebuilt.ToDefinition().CustomTypes.Values));
        Assert.NotEqual(domain, domain with { BaseType = new DataType.Text() });
        Assert.NotEqual(domain, equivalent with { NormalizedDefault = ParseExpression("17") });

        PgCustomType.Domain pending = domain with { Default = domain.NormalizedDefault, NormalizedDefault = null };
        Assert.Equal(domain, pending);
        Assert.Equal(domain.GetHashCode(), pending.GetHashCode());
        var check = Assert.IsType<PgDomainConstraint.Check>(Assert.Single(domain.Constraints));
        Assert.NotEqual(check, check with { Name = new Identifier("other_check") });
        Assert.NotEqual(check, check with { NormalizedExpression = ParseExpression("VALUE < 0") });
    }

    [Theory]
    [InlineData("CREATE TYPE ix AS ENUM ('a'); CREATE TABLE items (id INT); CREATE INDEX ix ON items (id)")]
    [InlineData("CREATE TABLE items (id INT); CREATE INDEX ix ON items (id); CREATE TYPE ix AS RANGE (SUBTYPE = INT)")]
    [InlineData("CREATE TYPE pk AS ENUM ('a'); CREATE TABLE items (id INT, CONSTRAINT pk PRIMARY KEY (id))")]
    public void TypeConstruction_TypeAndIndexNamespacesAreIndependent(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 103);

        PgDefinition definition = builder.ToDefinition();

        Assert.Single(definition.CustomTypes);
        Assert.Single(definition.Tables);
    }

    [Theory]
    [InlineData("CREATE TYPE items; CREATE TABLE items (id INT)")]
    [InlineData("CREATE TABLE items (id INT); CREATE TYPE items")]
    [InlineData("CREATE TYPE widget; CREATE TYPE widget")]
    [InlineData("CREATE TYPE widget AS RANGE (SUBTYPE = INT); CREATE DOMAIN widget AS TEXT")]
    public void TypeConstruction_TypeNamespaceIncludesTableRowTypesAndRejectsDuplicateDeclarations(string sql)
    {
        var builder = CreateBuilder();

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(() =>
            builder.ProcessStatements(ParseStatements(sql), GetSchema(), 104));

        Assert.Equal(104, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE TYPE r AS RANGE (SUBTYPE = missing)")]
    [InlineData("CREATE TYPE b (INPUT = b_in, OUTPUT = b_out, ELEMENT = missing)")]
    [InlineData("CREATE TYPE b (INPUT = b_in, OUTPUT = b_out, ELEMENT = \"missing\"[])")]
    public void TypeConstruction_MissingReferencedTypesAreSourced(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 106);

        var error = Assert.Throws<SqlSyntaxException.TypeNotFound>(builder.ToDefinition);

        Assert.Equal(106, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE TYPE r AS RANGE (SUBTYPE = r)")]
    [InlineData("CREATE TYPE b (INPUT = b_in, OUTPUT = b_out, LIKE = b)")]
    [InlineData("CREATE TYPE b (INPUT = b_in, OUTPUT = b_out, LIKE = \"b\")")]
    public void TypeConstruction_CyclicDependenciesIncludeNewVariants(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 107);

        var error = Assert.Throws<SqlSyntaxException.CyclicTypeDependency>(builder.ToDefinition);

        Assert.Equal(107, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void TypeConstruction_CycleSourceIsNotOverwrittenByAnIndexWithTheSameName()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TYPE ix AS RANGE (SUBTYPE = ix)"), GetSchema(), 108);
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE INDEX ix ON items (id)"), GetSchema(), 109);

        var error = Assert.Throws<SqlSyntaxException.CyclicTypeDependency>(builder.ToDefinition);

        Assert.Equal(108, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeConstruction_ScopedHandlesPreserveTypeIndexAndRowTypeSources(bool indexFirst)
    {
        var sources = new SourceManager();
        var builder = CreateBuilder(sources);
        Statement[] typeStatements = [.. ParseStatements("CREATE DOMAIN ix AS TEXT")];
        Statement[] indexStatements = [.. ParseStatements("CREATE TABLE items (id INT); CREATE INDEX ix ON items (id)")];
        if (indexFirst)
        {
            builder.ProcessStatements(indexStatements, GetSchema(), 111);
            builder.ProcessStatements(typeStatements, GetSchema(), 110);
        }
        else
        {
            builder.ProcessStatements(typeStatements, GetSchema(), 110);
            builder.ProcessStatements(indexStatements, GetSchema(), 111);
        }
        builder.ProcessStatements(ParseStatements("COMMENT ON DOMAIN ix IS 'type'; COMMENT ON INDEX ix IS 'index'"), GetSchema(), 112);

        PgDefinition definition = builder.ToDefinition();

        var relation = new ObjectHandle("catalog", "public", "ix");
        ObjectHandle type = relation with { NameScope = PgNameScopes.Type };
        Assert.Equal(110, sources.GetSourceRef(type)?.SourceId);
        Assert.Equal(111, sources.GetSourceRef(relation)?.SourceId);
        Assert.IsType<PgCustomType.Domain>(definition.CustomTypes[type]);
        var table = new ObjectHandle("catalog", "public", "items");
        Assert.Equal(sources.GetSourceRef(table), sources.GetSourceRef(table with { NameScope = PgNameScopes.Type }));
        Assert.NotNull(sources.GetSourceRef(table with { NameScope = PgNameScopes.Type }));
        Assert.Equal(PgCommentObjectType.Type,
            Assert.IsType<PgCommentTarget.DatabaseObject>(Assert.Single(definition.Comments, comment => comment.Value == "type").Key).ObjectType);
        Assert.Equal(PgCommentObjectType.Index,
            Assert.IsType<PgCommentTarget.DatabaseObject>(Assert.Single(definition.Comments, comment => comment.Value == "index").Key).ObjectType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeResolution_ImplicitIdentitiesResolveAcrossDeclarationsAndRoundTrip(bool reverse)
    {
        Statement[] declarations = [.. ParseStatements("""
            CREATE TYPE mood AS ENUM ('happy');
            CREATE DOMAIN label AS TEXT;
            CREATE TYPE span AS RANGE (SUBTYPE = pg_catalog.int4, MULTIRANGE_TYPE_NAME = app.spans);
            CREATE TYPE details AS (moods _mood, spans app.spans, labels _label);
            CREATE TABLE items (data _details, times pg_catalog._timestamptz);
            CREATE FUNCTION read(values _mood) RETURNS app.spans LANGUAGE plpgsql AS 'opaque';
            CREATE PROCEDURE save(IN values app._spans) LANGUAGE plpgsql AS 'opaque';
            """)];
        var sources = new SourceManager();
        var builder = CreateBuilder(sources);
        builder.ProcessStatements(reverse ? declarations.Reverse() : declarations, GetSchema(), 113);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(4, definition.CustomTypes.Count);
        Assert.Equal(12, definition.TypeIdentities.Count);
        var moodHandle = new ObjectHandle("catalog", "public", "mood", PgNameScopes.Type);
        var moodArrayHandle = moodHandle with { Name = "_mood" };
        PgTypeIdentity mood = definition.TypeIdentities[moodHandle];
        PgTypeIdentity moodArray = definition.TypeIdentities[moodArrayHandle];
        Assert.Null(mood.Owner);
        Assert.Equal(mood.Name, moodArray.Owner);
        Assert.Equal(mood.DataType, Assert.IsType<PgDataType.Array>(moodArray.DataType).ElementType);
        Assert.Equal(113, sources.GetSourceRef(moodArrayHandle)?.SourceId);
        var spansHandle = new ObjectHandle("catalog", "app", "spans", PgNameScopes.Type);
        PgTypeIdentity spans = definition.TypeIdentities[spansHandle];
        Assert.Equal("span", spans.Owner!.Name);
        DataType returnType = Assert.IsType<FunctionReturn.DataTypeReturn>(Assert.Single(definition.Functions.Values).ReturnType).DataType;
        Assert.Equal(spans.Name, Assert.IsType<PgDataType.Custom>(returnType).Name);
        PgTable table = Assert.Single(definition.Tables.Values);
        Assert.Equal("details", Assert.IsType<PgDataType.Custom>(Assert.IsType<PgDataType.Array>(table.Columns[0].DataType).ElementType).Name.Name);
        Assert.True(Assert.IsType<PgDataType.PgTimestamp>(Assert.IsType<PgDataType.Array>(table.Columns[1].DataType).ElementType).WithTimeZone);
        Assert.IsType<PgDataType.Array>(Assert.Single(Assert.Single(definition.Procedures.Values).Parameters).DataType);

        IEnumerable<Statement> emitted = definition.CustomTypes.Values.Select(type => type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()))
            .Concat(definition.Tables.Values.Select(item => item.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager())));
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", emitted.Select(statement => statement.ToSql()))), GetSchema(), 114);
        PgDefinition roundTrip = rebuilt.ToDefinition();
        Assert.Equal(definition.TypeIdentities, roundTrip.TypeIdentities);
        Assert.Equal(definition.CustomTypes, roundTrip.CustomTypes);
        Assert.Equal(definition.Tables, roundTrip.Tables);
    }

    [Theory]
    [InlineData("price_range", "price_multirange")]
    [InlineData("strange", "stmultirange")]
    [InlineData("span", "span_multirange")]
    [InlineData("\"Range\"", "Range_multirange")]
    [InlineData("\"range_range\"", "multirange_range")]
    public void TypeResolution_DefaultMultirangeNamesUseStoredCaseSensitiveNames(string rangeName, string expected)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TYPE {rangeName} AS RANGE (SUBTYPE = INT)"), GetSchema(), 115);

        PgDefinition definition = builder.ToDefinition();
        var range = Assert.IsType<PgCustomType.Range>(Assert.Single(definition.CustomTypes.Values));
        Assert.Equal(expected, range.MultirangeTypeName!.Values[^1].Name);
        PgTypeIdentity multirange = definition.TypeIdentities[new ObjectHandle("catalog", "public", expected, PgNameScopes.Type)];
        Assert.Equal(range.Name, multirange.Owner);
        Assert.Equal(4, definition.TypeIdentities.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeResolution_ImplicitArraysTruncateUtf8WithoutSplittingCharacters(bool multibyte)
    {
        string name = multibyte ? new string('\u00e9', 31) + "x" : new string('a', 63);
        string expected = "_" + (multibyte ? new string('\u00e9', 31) : new string('a', 62));
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TYPE \"{name}\" AS ENUM ('a')"), GetSchema(), 116);

        PgDefinition definition = builder.ToDefinition();
        PgTypeIdentity array = definition.TypeIdentities[new ObjectHandle("catalog", "public", expected, PgNameScopes.Type)];

        Assert.IsType<PgDataType.Array>(array.DataType);
        Assert.Equal(name, array.Owner!.Name);
        Assert.Equal(63, System.Text.Encoding.UTF8.GetByteCount(array.Name.Name));
    }

    [Fact]
    public void TypeResolution_DefaultMultirangeSuffixPreservesUtf8BoundaryAndByteLimit()
    {
        string name = new string('\u00e9', 31) + "x";
        string expected = new string('\u00e9', 26) + "_multirange";
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TYPE \"{name}\" AS RANGE (SUBTYPE = INT)"), GetSchema(), 116);

        PgDefinition definition = builder.ToDefinition();
        var range = Assert.IsType<PgCustomType.Range>(Assert.Single(definition.CustomTypes.Values));

        Assert.Equal(expected, range.MultirangeTypeName!.Values[^1].Name);
        Assert.Equal(63, System.Text.Encoding.UTF8.GetByteCount(expected));
        Assert.Equal(4, definition.TypeIdentities.Count);
    }

    [Fact]
    public void TypeResolution_ArrayNamesThatCollideAfterTruncationAreRejected()
    {
        string prefix = new('a', 62);
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TYPE {prefix}x AS ENUM (); CREATE TYPE {prefix}y AS ENUM ()"), GetSchema(), 117);

        var exception = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Equal(117, exception.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE TYPE mood AS ENUM (); CREATE TYPE _mood AS ENUM ()")]
    [InlineData("CREATE TYPE _mood AS ENUM (); CREATE TYPE mood AS ENUM ()")]
    [InlineData("CREATE TABLE items (id INT); CREATE TYPE _items AS ENUM ()")]
    [InlineData("CREATE TYPE span AS RANGE (SUBTYPE = INT); CREATE TYPE span_multirange AS ENUM ()")]
    [InlineData("CREATE TYPE span AS RANGE (SUBTYPE = INT, MULTIRANGE_TYPE_NAME = public.span)")]
    [InlineData("CREATE TYPE pg_catalog.int4 AS ENUM ()")]
    [InlineData("CREATE TYPE pg_catalog.anyelement AS ENUM ()")]
    [InlineData("CREATE DOMAIN pg_catalog.void AS INT")]
    [InlineData("CREATE TYPE pg_catalog.int4")]
    [InlineData("CREATE DOMAIN pg_catalog.int4 AS TEXT")]
    [InlineData("CREATE TABLE pg_catalog.int4 (id INT)")]
    public void TypeResolution_RejectsConflictingImplicitNamesWithSource(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 117);

        var exception = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Equal(117, exception.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE TYPE mood AS ENUM (); CREATE DOMAIN loop AS _loop")]
    [InlineData("CREATE TYPE r AS RANGE (SUBTYPE = r_multirange)")]
    [InlineData("CREATE TABLE items (value _items)")]
    public void TypeResolution_ImplicitOwnershipParticipatesInDependencyCycles(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 118);

        var exception = Assert.Throws<SqlSyntaxException.CyclicTypeDependency>(builder.ToDefinition);

        Assert.Equal(118, exception.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void TypeResolution_ImplicitTypeCommentsResolveArraysAndMultiranges()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE mood AS ENUM ('happy');
            CREATE TYPE span AS RANGE (SUBTYPE = INT);
            CREATE TABLE items (id INT);
            COMMENT ON TYPE _mood IS 'array';
            COMMENT ON TYPE span_multirange IS 'multirange';
            COMMENT ON TYPE _items IS 'row array'
            """), GetSchema(), 119);

        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(3, definition.Comments.Count);
        Assert.All(definition.Comments.Keys, target =>
            Assert.Equal(PgCommentObjectType.Type, Assert.IsType<PgCommentTarget.DatabaseObject>(target).ObjectType));
    }

    [Fact]
    public void TypeResolution_DoesNotInventArraysForImplicitArrays()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TYPE mood AS ENUM (); CREATE TABLE items (value _mood[])"), GetSchema(), 120);

        var exception = Assert.Throws<SqlSyntaxException.TypeNotFound>(builder.ToDefinition);

        Assert.Equal(120, exception.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void TypeResolution_IndexTargetsUseRelationNamesRatherThanBuiltInTypeNames()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE _int4 (id INT); CREATE INDEX values_key ON _int4 (id)"), GetSchema(), 121);

        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);

        Assert.Equal("_int4", table.Name.Name);
        Assert.Equal("values_key", Assert.Single(table.Indexes.Values).Name.Name);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ShellCompletion_ResolvesSupportSignaturesAndImplicitTypesRegardlessOfDeclarationOrder(bool rangeType, bool completionFirst)
    {
        var sources = new SourceManager();
        var builder = CreateBuilder(sources);
        Statement shell = Assert.IsType<CreateType.PgShell>(ParseStatement("CREATE TYPE \"App\".\"Widget\""));
        Statement completion = Assert.IsType<CreateType>(ParseStatement(rangeType
            ? """CREATE TYPE "App"."Widget" AS RANGE (SUBTYPE = INT, CANONICAL = "App"."Normalize")"""
            : """CREATE TYPE "App"."Widget" (INPUT = "App"."Read", OUTPUT = "App"."Write")"""), exactMatch: false);
        var supportFunctions = ParseStatements(rangeType
            ? """CREATE FUNCTION "App"."Normalize"(value "App"."Widget") RETURNS "App"."Widget" LANGUAGE C AS 'opaque'"""
            : """
                CREATE FUNCTION "App"."Read"(value CSTRING) RETURNS "App"."Widget" LANGUAGE C AS 'opaque';
                CREATE FUNCTION "App"."Write"(value "App"."Widget") RETURNS CSTRING LANGUAGE C AS 'opaque'
                """);
        if (completionFirst)
        {
            builder.ProcessStatements([completion], GetSchema(), 124);
            builder.ProcessStatements([shell], GetSchema(), 123);
            builder.ProcessStatements(supportFunctions, GetSchema(), 122);
        }
        else
        {
            builder.ProcessStatements([shell], GetSchema(), 123);
            builder.ProcessStatements(supportFunctions, GetSchema(), 122);
            builder.ProcessStatements([completion], GetSchema(), 124);
        }
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE "App".items (value "App"."Widget"[], named "App"."_Widget");
            COMMENT ON TYPE "App"."Widget" IS 'complete';
            COMMENT ON TYPE "App"."_Widget" IS 'array'
            """), GetSchema(), 125);

        PgDefinition definition = builder.ToDefinition();

        var handle = new ObjectHandle("catalog", "App", "Widget", PgNameScopes.Type);

        PgCustomType type = Assert.Single(definition.CustomTypes.Values);
        Assert.Equal(("catalog", "App", "Widget"), type.Name.Strings);
        Assert.Equal(rangeType ? typeof(PgCustomType.Range) : typeof(PgCustomType.Base), type.GetType());
        Assert.Equal(124, sources.GetSourceRef(handle)?.SourceId);

        PgTypeIdentity array = definition.TypeIdentities[handle with { Name = "_Widget" }];
        Assert.Equal(type.Name, array.Owner);
        Assert.Equal(type.Name, Assert.IsType<PgDataType.Custom>(Assert.IsType<PgDataType.Array>(array.DataType).ElementType).Name);
        Assert.Equal(124, sources.GetSourceRef(handle with { Name = "_Widget" })?.SourceId);
        Assert.Equal(rangeType ? 6 : 4, definition.TypeIdentities.Count);

        PgTable table = Assert.Single(definition.Tables.Values);
        Assert.Equal(array.DataType, table.Columns[0].DataType);
        Assert.Equal(array.DataType, table.Columns[1].DataType);
        Assert.Equal(2, definition.Comments.Count);

        string functionName = rangeType ? "Normalize" : "Read";
        PgStoredFunction function = Assert.Single(definition.Functions.Values, routine => routine.Name.Name == functionName);
        DataType returnType = Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType;
        Assert.Equal(type.Name, Assert.IsType<PgDataType.Custom>(returnType).Name);

        if (type is PgCustomType.Base baseType)
        {
            Assert.Equal("\"App\".\"Read\"", baseType.Options.Input.Name.ToSql());
            Assert.Equal("\"App\".\"Write\"", baseType.Options.Output.Name.ToSql());
            Assert.Equal(function.Identity.Parameters, baseType.Options.Input.Parameters);
            PgStoredFunction output = Assert.Single(definition.Functions.Values, function => function.Name.Name == "Write");
            Assert.Equal(type.Name, Assert.IsType<PgDataType.Custom>(Assert.Single(output.Parameters).DataType).Name);
        }
        else
        {
            var range = Assert.IsType<PgCustomType.Range>(type);
            Assert.Equal("\"App\".\"Normalize\"", range.Canonical?.Name.ToSql());
            Assert.Equal(function.Identity.Parameters, range.Canonical?.Parameters);
            Assert.Equal(type.Name, Assert.IsType<PgDataType.Custom>(Assert.Single(function.Parameters).DataType).Name);
            Assert.Equal(124, sources.GetSourceRef(handle with { Name = "Widget_multirange" })?.SourceId);
        }

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(
            type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql() + "; " + table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()),
            GetSchema(), 126);
        AddSupportFunctions(rebuilt, definition);
        PgDefinition roundTrip = rebuilt.ToDefinition();

        Assert.Equal(definition.CustomTypes, roundTrip.CustomTypes);
        Assert.Equal(definition.TypeIdentities, roundTrip.TypeIdentities);
        Assert.Equal(definition.Tables, roundTrip.Tables);
    }

    [Fact]
    public void ShellCompletion_PreservesRelationNamespaceAndCompletionSource()
    {
        var sources = new SourceManager();
        var builder = CreateBuilder(sources);
        builder.ProcessStatements(ParseStatements("CREATE TYPE widget"), GetSchema(), 127);
        builder.ProcessStatements(ParseStatements("CREATE TYPE widget (INPUT = read, OUTPUT = write)"), GetSchema(), 128);
        AddBaseTypeIo(builder, "widget", "read", "write");
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id INT); CREATE INDEX widget ON items (id)"), GetSchema(), 129);

        PgDefinition definition = builder.ToDefinition();

        var relation = new ObjectHandle("catalog", "public", "widget");
        ObjectHandle type = relation with { NameScope = PgNameScopes.Type };
        Assert.IsType<PgCustomType.Base>(definition.CustomTypes[type]);
        Assert.Equal("widget", Assert.Single(Assert.Single(definition.Tables.Values).Indexes.Values).Name.Name);
        Assert.Equal(128, sources.GetSourceRef(type)?.SourceId);
        Assert.Equal(129, sources.GetSourceRef(relation)?.SourceId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("""CREATE TABLE items (value "App"."Pending")""")]
    [InlineData("""CREATE TYPE "App".pending (INPUT = read, OUTPUT = write)""")]
    [InlineData("""CREATE TYPE other."Pending" (INPUT = read, OUTPUT = write)""")]
    public void ShellCompletion_RejectsIncompleteShellsWithoutGuessingNames(string otherStatements)
    {
        var builder = CreateBuilder();
        Statement shell = Assert.IsType<CreateType.PgShell>(ParseStatement("CREATE TYPE \"App\".\"Pending\""));
        builder.ProcessStatements([shell], GetSchema(), 130);
        builder.ProcessStatements(ParseStatements(otherStatements), GetSchema(), 131);

        var exception = Assert.Throws<DefinitionException.UnresolvedShellType>(builder.ToDefinition);

        Assert.Equal(("catalog", "App", "Pending"), exception.TypeName.Strings);
        Assert.Equal(new SourceRef(130, shell.Meta.Start!.Value, shell.Meta.End!.Value), exception.ObjectSourceRef);
        Assert.Contains("no completing base or range type definition", exception.Message);
    }

    [Theory]
    [InlineData("CREATE TYPE widget; CREATE TYPE widget")]
    [InlineData("CREATE TYPE widget; CREATE TYPE widget (INPUT = read, OUTPUT = write); CREATE TYPE widget")]
    [InlineData("CREATE TYPE widget (INPUT = read, OUTPUT = write); CREATE TYPE widget; CREATE TYPE widget")]
    [InlineData("CREATE TYPE widget; CREATE TYPE widget (INPUT = read, OUTPUT = write); CREATE TYPE widget (INPUT = read, OUTPUT = write)")]
    [InlineData("CREATE TYPE widget; CREATE TYPE widget AS RANGE (SUBTYPE = INT); CREATE TYPE widget AS RANGE (SUBTYPE = INT)")]
    [InlineData("CREATE TYPE widget; CREATE TYPE widget AS ENUM ()")]
    [InlineData("CREATE TYPE widget AS ENUM (); CREATE TYPE widget")]
    [InlineData("CREATE TYPE widget; CREATE TYPE widget AS (value INT)")]
    [InlineData("CREATE TYPE widget; CREATE DOMAIN widget AS TEXT")]
    [InlineData("CREATE TYPE widget; CREATE TABLE widget (id INT)")]
    [InlineData("CREATE TABLE widget (id INT); CREATE TYPE widget")]
    public void ShellCompletion_RejectsDuplicatesAndNonCompletingObjects(string sql)
    {
        var builder = CreateBuilder();
        Statement[] statements = [.. ParseStatements(sql)];

        var exception = Assert.Throws<SqlSyntaxException.DuplicateObject>(() =>
            builder.ProcessStatements(statements, GetSchema(), 132));

        Statement duplicate = statements[^1];
        Assert.Equal(new SourceRef(132, duplicate.Meta.Start!.Value, duplicate.Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("CREATE TYPE widget (INPUT = read, OUTPUT = write, LIKE = widget)")]
    [InlineData("CREATE TYPE widget (INPUT = read, OUTPUT = write, ELEMENT = widget)")]
    [InlineData("CREATE TYPE widget AS RANGE (SUBTYPE = widget)")]
    public void ShellCompletion_CyclesUseTheCompletingDeclarationSource(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TYPE widget"), GetSchema(), 133);
        Statement completion = Assert.IsType<CreateType>(ParseStatement(sql), exactMatch: false);
        builder.ProcessStatements([completion], GetSchema(), 134);

        var exception = Assert.Throws<SqlSyntaxException.CyclicTypeDependency>(builder.ToDefinition);

        Assert.Equal(new SourceRef(134, completion.Meta.Start!.Value, completion.Meta.End!.Value), exception.ObjectSourceRef);
        Assert.All(exception.Cycle, name => Assert.Equal("widget", name.Name));
    }

    [Fact]
    public void ShellCompletion_ImplicitNameCollisionsUseTheCompletingDeclarationSource()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TYPE widget; CREATE TYPE _widget AS ENUM ()"), GetSchema(), 135);
        Statement completion = Assert.IsType<CreateType.PgBase>(ParseStatement("CREATE TYPE widget (INPUT = read, OUTPUT = write)"));
        builder.ProcessStatements([completion], GetSchema(), 136);

        var exception = Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);

        Assert.Equal(new SourceRef(136, completion.Meta.Start!.Value, completion.Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Fact]
    public void PseudoTypes_QualifiedCatalogNamesMatchDeclaredNativeRoutineTypes()
    {
        foreach (string name in PgPseudoType.AllowedValues)
        {
            var declaredBuilder = CreateBuilder();
            declaredBuilder.ProcessStatements(ParseStatements(
                $"CREATE FUNCTION f(value {name}) RETURNS {name} LANGUAGE C AS 'opaque'"), GetSchema(), 137);
            var catalogBuilder = CreateBuilder();
            string catalogName = $"pg_catalog.\"{name.ToLowerInvariant()}\"";
            catalogBuilder.ProcessStatements(ParseStatements(
                $"CREATE FUNCTION f(value {catalogName}) RETURNS {catalogName} LANGUAGE C AS 'opaque'"), GetSchema(), 138);

            PgStoredFunction declared = Assert.Single(declaredBuilder.ToDefinition().Functions.Values);
            PgStoredFunction catalog = Assert.Single(catalogBuilder.ToDefinition().Functions.Values);

            Assert.Equal(declared.Parameters, catalog.Parameters);
            Assert.Equal(declared.ReturnType, catalog.ReturnType);
            Assert.Equal(PgPseudoType.Parse(name), Assert.IsType<PgDataType.PseudoType>(Assert.Single(catalog.Parameters).DataType).Type);
            Assert.Equal(PgPseudoType.Parse(name), Assert.IsType<FunctionReturn.PseudoType>(catalog.ReturnType).Type);
        }
    }

    [Theory]
    [InlineData("CSTRING[]", "pg_catalog._cstring")]
    [InlineData("RECORD[][]", "pg_catalog._record")]
    public void PseudoTypes_RealArrayTypesRoundTripAndMatchCommentSignatures(string declaredType, string catalogType)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION f(value {declaredType}) RETURNS {catalogType} LANGUAGE C AS 'opaque';
            COMMENT ON FUNCTION f({catalogType}) IS 'array'
            """), GetSchema(), 139);

        PgDefinition definition = builder.ToDefinition();
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        var input = Assert.IsType<PgDataType.Array>(Assert.Single(function.Parameters).DataType);
        Assert.IsType<PgDataType.PseudoType>(input.ElementType);
        Assert.Equal(input, Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType);

        var target = Assert.IsType<PgCommentTarget.Routine>(Assert.Single(definition.Comments).Key);
        Assert.Equal(input, Assert.Single(target.ArgumentTypes));

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 140);
        PgStoredFunction roundTrip = Assert.Single(rebuilt.ToDefinition().Functions.Values);
        Assert.Equal(function.Parameters, roundTrip.Parameters);
        Assert.Equal(function.ReturnType, roundTrip.ReturnType);
    }

    [Theory]
    [InlineData("value ANYELEMENT", "ANYARRAY")]
    [InlineData("value ANYARRAY", "ANYENUM")]
    [InlineData("value ANYMULTIRANGE", "ANYRANGE")]
    [InlineData("value ANYRANGE", "ANYMULTIRANGE")]
    [InlineData("value ANYCOMPATIBLEARRAY", "ANYCOMPATIBLE")]
    [InlineData("value ANYCOMPATIBLEMULTIRANGE", "ANYCOMPATIBLERANGE")]
    [InlineData("value ANYCOMPATIBLERANGE", "ANYCOMPATIBLEMULTIRANGE")]
    [InlineData("VARIADIC values ANYCOMPATIBLEARRAY", "ANYCOMPATIBLE")]
    [InlineData("INOUT value INTERNAL", "INTERNAL")]
    public void PseudoTypes_ResultsCanBeDeterminedFromMatchingInputFamilies(string parameters, string resultType)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            $"CREATE FUNCTION f({parameters}) RETURNS {resultType} LANGUAGE C AS 'opaque'"), GetSchema(), 141);

        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions.Values);

        Assert.Equal(PgPseudoType.Parse(resultType), Assert.IsType<FunctionReturn.PseudoType>(function.ReturnType).Type);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 142);
        PgStoredFunction roundTrip = Assert.Single(rebuilt.ToDefinition().Functions.Values);
        Assert.Equal(function.Parameters, roundTrip.Parameters);
        Assert.Equal(function.ReturnType, roundTrip.ReturnType);
    }

    [Fact]
    public void PseudoTypes_SimpleAndCommonFamiliesRemainDistinctAcrossOutputShapes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION f(a ANYELEMENT, b ANYCOMPATIBLE, OUT simple ANYARRAY, OUT common ANYCOMPATIBLEARRAY)
                LANGUAGE C AS 'opaque';
            CREATE FUNCTION g(a ANYELEMENT, b ANYCOMPATIBLE)
                RETURNS TABLE (simple ANYARRAY, common ANYCOMPATIBLEARRAY) LANGUAGE C AS 'opaque';
            CREATE PROCEDURE p(a ANYRANGE, OUT result ANYMULTIRANGE) LANGUAGE C AS 'opaque'
            """), GetSchema(), 143);

        PgDefinition definition = builder.ToDefinition();

        var inputs = new ValueArray<string>(["ANYELEMENT", "ANYCOMPATIBLE"]);
        PgStoredFunction function = definition.Functions[new ObjectHandle("catalog", "public", "f", Parameters: inputs)];
        PgStoredFunction tableFunction = definition.Functions[new ObjectHandle("catalog", "public", "g", Parameters: inputs)];
        Assert.Equal(PgPseudoType.Record, Assert.IsType<FunctionReturn.PseudoType>(function.ReturnType).Type);

        var table = Assert.IsType<FunctionReturn.Table>(tableFunction.ReturnType);
        Assert.Equal(PgPseudoType.AnyArray, Assert.IsType<PgDataType.PseudoType>(table.Columns[0].DataType).Type);
        Assert.Equal(PgPseudoType.AnyCompatibleArray, Assert.IsType<PgDataType.PseudoType>(table.Columns[1].DataType).Type);
        Assert.Equal(PgPseudoType.AnyElement, Assert.IsType<PgDataType.PseudoType>(function.Parameters[0].DataType).Type);
        Assert.Equal(PgPseudoType.AnyCompatible, Assert.IsType<PgDataType.PseudoType>(function.Parameters[1].DataType).Type);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ",
            definition.Functions.Values.Select(item => item.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql())
                .Concat(definition.Procedures.Values.Select(item => item.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql())))), GetSchema(), 144);

        PgDefinition roundTrip = rebuilt.ToDefinition();

        Assert.Equal(function.Parameters, roundTrip.Functions[function.Identity].Parameters);
        Assert.Equal(tableFunction.ReturnType, roundTrip.Functions[tableFunction.Identity].ReturnType);
        Assert.Equal(Assert.Single(definition.Procedures.Values).Parameters, Assert.Single(roundTrip.Procedures.Values).Parameters);
    }

    [Fact]
    public void PseudoTypes_ExplicitUserDefinedNamesAreNotTreatedAsPseudoTypes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE app.anyelement AS ENUM ('one');
            CREATE TABLE items (value app.anyelement);
            CREATE FUNCTION f(value app.anyelement) RETURNS app.anyelement LANGUAGE C AS 'opaque'
            """), GetSchema(), 145);

        PgDefinition definition = builder.ToDefinition();

        PgCustomType type = Assert.Single(definition.CustomTypes.Values);
        Assert.Equal(type.Name, Assert.IsType<PgDataType.Custom>(Assert.Single(Assert.Single(definition.Tables.Values).Columns).DataType).Name);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);
        Assert.Equal(type.Name, Assert.IsType<PgDataType.Custom>(Assert.Single(function.Parameters).DataType).Name);
        Assert.Equal(type.Name, Assert.IsType<PgDataType.Custom>(Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType).Name);
    }

    [Theory]
    [InlineData("CREATE TABLE items (value RECORD)", "items", "RECORD")]
    [InlineData("CREATE TABLE items (value pg_catalog._record)", "items", "RECORD[]")]
    [InlineData("CREATE TYPE pair AS (value pg_catalog.anyelement)", "pair", "ANYELEMENT")]
    [InlineData("CREATE DOMAIN d AS CSTRING", "d", "CSTRING")]
    [InlineData("CREATE TYPE r AS RANGE (SUBTYPE = pg_catalog.internal)", "r", "INTERNAL")]
    [InlineData("CREATE TYPE t (INPUT = read, OUTPUT = write, LIKE = pg_catalog.cstring)", "t", "CSTRING")]
    [InlineData("CREATE TYPE t (INPUT = read, OUTPUT = write, ELEMENT = pg_catalog.anyarray)", "t", "ANYARRAY")]
    public void PseudoTypes_RejectStoredTypesWithOwnerAndSource(string sql, string owner, string typeSql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 146);

        var exception = Assert.Throws<DefinitionException.PseudoTypeInStoredDefinition>(builder.ToDefinition);

        Assert.Equal(owner, exception.Owner.Name);
        Assert.Equal(typeSql, exception.DataType.ToSql());
        Assert.Equal(146, exception.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE FUNCTION f() RETURNS ANYARRAY LANGUAGE C AS 'opaque'", "ANYARRAY")]
    [InlineData("CREATE FUNCTION f(value ANYCOMPATIBLE) RETURNS ANYELEMENT LANGUAGE C AS 'opaque'", "ANYELEMENT")]
    [InlineData("CREATE FUNCTION f(value ANYELEMENT) RETURNS ANYCOMPATIBLE LANGUAGE C AS 'opaque'", "ANYCOMPATIBLE")]
    [InlineData("CREATE FUNCTION f(value ANYELEMENT) RETURNS ANYRANGE LANGUAGE C AS 'opaque'", "ANYRANGE")]
    [InlineData("CREATE FUNCTION f(value ANYCOMPATIBLE) RETURNS ANYCOMPATIBLEMULTIRANGE LANGUAGE C AS 'opaque'", "ANYCOMPATIBLEMULTIRANGE")]
    [InlineData("CREATE FUNCTION f(value INT) RETURNS SETOF ANYELEMENT LANGUAGE C AS 'opaque'", "ANYELEMENT")]
    [InlineData("CREATE FUNCTION f(value ANYELEMENT) RETURNS TABLE (result ANYCOMPATIBLE) LANGUAGE C AS 'opaque'", "ANYCOMPATIBLE")]
    [InlineData("CREATE FUNCTION f(value ANYELEMENT, OUT first INT, OUT second ANYCOMPATIBLE) LANGUAGE C AS 'opaque'", "ANYCOMPATIBLE")]
    [InlineData("CREATE FUNCTION f(OUT result INTERNAL) LANGUAGE C AS 'opaque'", "INTERNAL")]
    [InlineData("CREATE PROCEDURE p(OUT result ANYELEMENT) LANGUAGE C AS 'opaque'", "ANYELEMENT")]
    [InlineData("CREATE PROCEDURE p(value INT, OUT result INTERNAL) LANGUAGE C AS 'opaque'", "INTERNAL")]
    public void PseudoTypes_RejectResultsWithoutDeterminingInputs(string sql, string resultType)
    {
        var builder = CreateBuilder();
        Statement statement = Assert.IsType<Statement>(ParseStatement(sql), exactMatch: false);
        builder.ProcessStatements([statement], GetSchema(), 147);

        var exception = Assert.Throws<SqlSyntaxException.RoutineResultTypeRequiresInput>(builder.ToDefinition);

        Assert.Equal(PgPseudoType.Parse(resultType), exception.ResultType);
        Assert.Equal(new SourceRef(147, statement.Meta.Start!.Value, statement.Meta.End!.Value), exception.ObjectSourceRef);
        Assert.Equal(sql.StartsWith("CREATE PROCEDURE", StringComparison.Ordinal) ? "p" : "f", exception.Routine.Name);
    }

    [Theory]
    [InlineData("NUMERIC(12,3)", "NUMERIC")]
    [InlineData("CHAR(12)", "BPCHAR")]
    [InlineData("VARCHAR(12)", "VARCHAR")]
    [InlineData("BIT(12)", "BIT")]
    [InlineData("BIT VARYING(12)", "BIT VARYING")]
    [InlineData("TIME(3)", "TIME WITHOUT TIME ZONE")]
    [InlineData("TIME(3) WITH TIME ZONE", "TIME WITH TIME ZONE")]
    [InlineData("TIMESTAMP(3)", "TIMESTAMP WITHOUT TIME ZONE")]
    [InlineData("TIMESTAMP(3) WITH TIME ZONE", "TIMESTAMP WITH TIME ZONE")]
    [InlineData("INTERVAL DAY TO SECOND(3)", "INTERVAL")]
    [InlineData("VARCHAR(12)[3][4]", "VARCHAR[]")]
    [InlineData("SMALLSERIAL", "SMALLINT")]
    [InlineData("SERIAL", "INT")]
    [InlineData("BIGSERIAL", "BIGINT")]
    public void RoutineTypeOf_UsesColumnTypeIdentityWithoutModifiers(string columnType, string expectedType)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION f(value app.items.value%TYPE)
                RETURNS app.items.value%TYPE LANGUAGE C AS 'opaque';

            CREATE TABLE app.items (value {columnType})
            """), GetSchema(), 150);

        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions.Values);
        RoutineParameter.Postgres parameter = Assert.Single(function.Parameters);
        DataType returnType = Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType;

        Assert.Equal(expectedType, parameter.DataType.ToSql());
        Assert.Equal(parameter.DataType, returnType);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 151);
        PgStoredFunction roundTrip = Assert.Single(rebuilt.ToDefinition().Functions.Values);

        Assert.Equal(function.Parameters, roundTrip.Parameters);
        Assert.Equal(function.ReturnType, roundTrip.ReturnType);
    }

    [Theory]
    [InlineData("CREATE FUNCTION f(value app.items.id%TYPE) RETURNS SETOF app.items.id%TYPE LANGUAGE C AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(OUT result app.items.id%TYPE) LANGUAGE C AS 'opaque'")]
    [InlineData("CREATE FUNCTION f(INOUT result app.items.id%TYPE) RETURNS app.items.id%TYPE LANGUAGE C AS 'opaque'")]
    [InlineData("CREATE FUNCTION f() RETURNS TABLE (result app.items.id%TYPE) LANGUAGE C AS 'opaque'")]
    [InlineData("CREATE PROCEDURE p(value app.items.id%TYPE, OUT result app.items.id%TYPE) LANGUAGE C AS 'opaque'")]
    public void RoutineTypeOf_ResolvesOutputFormsAndProcedureParameters(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 152);
        builder.ProcessStatements(ParseStatements("CREATE TABLE app.items (id INT)"), GetSchema(), 153);

        PgDefinition definition = builder.ToDefinition();
        if (definition.Procedures.Count != 0)
        {
            PgStoredProcedure procedure = Assert.Single(definition.Procedures.Values);
            Assert.All(procedure.Parameters, parameter => Assert.IsType<DataType.Int>(parameter.DataType));
        }
        else
        {
            PgStoredFunction function = Assert.Single(definition.Functions.Values);
            Assert.All(function.Parameters, parameter => Assert.IsType<DataType.Int>(parameter.DataType));
            FunctionReturn returnType = function.ReturnType is FunctionReturn.SetOf set ? set.ReturnType : function.ReturnType;

            DataType result = returnType is FunctionReturn.Table table
                ? Assert.Single(table.Columns).DataType
                : Assert.IsType<FunctionReturn.DataTypeReturn>(returnType).DataType;
            Assert.IsType<DataType.Int>(result);
        }
    }

    [Fact]
    public void RoutineTypeOf_PreservesCustomDomainArrayAndRowTypeIdentities()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION f(label app.items.label%TYPE, payload app.items.payload%TYPE,
                VARIADIC moods app.items.moods%TYPE)
                RETURNS app.items.label%TYPE LANGUAGE C AS 'opaque';

            CREATE TABLE app.items (
                label app.label,
                payload app.payload,
                moods app.mood[],
                CONSTRAINT ck CHECK (label IS NOT NULL)
            );

            CREATE DOMAIN app.label AS VARCHAR(20) DEFAULT 'default label' NOT NULL;

            CREATE TYPE app.payload AS (value INT);

            CREATE TYPE app.mood AS ENUM ('happy')
            """), GetSchema(), 154);

        PgDefinition definition = builder.ToDefinition();
        PgStoredFunction function = Assert.Single(definition.Functions.Values);
        PgTable table = Assert.Single(definition.Tables.Values);

        Assert.Equal(table.Columns[0].DataType, function.Parameters[0].DataType);
        Assert.Equal(table.Columns[1].DataType, function.Parameters[1].DataType);
        Assert.Equal(table.Columns[2].DataType, function.Parameters[2].DataType);
        Assert.IsType<PgDataType.Custom>(function.Parameters[0].DataType);
        Assert.IsType<PgDataType.Custom>(function.Parameters[1].DataType);
        Assert.IsType<PgDataType.Array>(function.Parameters[2].DataType);
        Assert.Equal(RoutineParameterDirection.Variadic, function.Parameters[2].Direction);
        Assert.All(function.Parameters, parameter => Assert.Null(parameter.DefaultExpression));
        Assert.Equal(function.Parameters[0].DataType, Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType);
    }

    [Fact]
    public void RoutineTypeOf_ResolvesCompositeFieldsAndTableRowTypes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION f(value app.pair.label%TYPE)
                RETURNS app.items.row_value%TYPE LANGUAGE C AS 'opaque';

            CREATE TYPE app.pair AS (label VARCHAR(9));

            CREATE TABLE app.items (row_value app.other_items);

            CREATE TABLE app.other_items (id INT)
            """), GetSchema(), 155);

        PgDefinition definition = builder.ToDefinition();
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        Assert.Equal(new PgDataType.PgVarchar(), Assert.Single(function.Parameters).DataType);
        var result = Assert.IsType<PgDataType.Custom>(Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType);
        Assert.Equal(("catalog", "app", "other_items"), result.Name.Strings);
    }

    [Theory]
    [InlineData("items.ID%TYPE", "INT")]
    [InlineData("second.items.id%TYPE", "TEXT")]
    [InlineData("catalog.second.items.id%TYPE", "TEXT")]
    [InlineData("\"catalog\".\"First\".\"Items\".\"Id\"%TYPE", "VARCHAR")]
    public void RoutineTypeOf_UsesConfiguredSearchPathAndStoredNames(string reference, string expectedType)
    {
        PgConfig config = PgTestConfig.GetTestConfig() with
        {
            SearchPath = [new Identifier("first"), new Identifier("second")]
        };

        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION routines.f(value {reference})
                RETURNS {reference} LANGUAGE C AS 'opaque'
            """), GetSchema(), 156);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE first.items (id INT);
            CREATE TABLE second.items (id TEXT);
            CREATE TABLE routines.items (id BOOLEAN);
            CREATE TABLE "First"."Items" ("Id" VARCHAR(7))
            """), GetSchema(), 157);

        PgStoredFunction function = Assert.Single(builder.ToDefinition().Functions.Values);

        Assert.Equal(expectedType, Assert.Single(function.Parameters).DataType.ToSql());
        Assert.Equal(Assert.Single(function.Parameters).DataType, Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType);
    }

    [Fact]
    public void RoutineTypeOf_BindsCommentsUsingResolvedInputTypeIdentity()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            COMMENT ON FUNCTION f(VARCHAR) IS 'anchored';
            CREATE FUNCTION f(value app.items.label%TYPE)
                RETURNS INT LANGUAGE C AS 'opaque';
            CREATE TABLE app.items (
                label VARCHAR(20) COLLATE app.labels DEFAULT 'label' NOT NULL
            )
            """), GetSchema(), 164);

        PgDefinition definition = builder.ToDefinition();
        var comment = Assert.IsType<PgCommentTarget.Routine>(Assert.Single(definition.Comments).Key);

        Assert.Equal(new PgDataType.PgVarchar(), Assert.Single(comment.ArgumentTypes));
        Assert.Equal(Assert.Single(definition.Functions.Values).Name, comment.Name);
    }

    [Theory]
    [InlineData("app.missing.id")]
    [InlineData("other.app.items.id")]
    [InlineData("\"App\".items.id")]
    public void RoutineTypeOf_RejectsMissingRelationsWithReferenceSource(string reference)
    {
        var statement = Assert.IsType<CreateFunction>(ParseStatement(
            $"CREATE FUNCTION f(value {reference}%TYPE) RETURNS INT LANGUAGE C AS 'opaque'", sourceId: 158));
        var anchored = Assert.IsType<DataTypeReference.PgTypeOf>(Assert.Single(statement.Parameters).DataType);
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 158);
        builder.ProcessStatements(ParseStatements("CREATE TABLE app.items (id INT)"), GetSchema(), 159);

        var exception = Assert.Throws<SqlSyntaxException.TypeOfRelationNotFound>(builder.ToDefinition);

        Assert.Equal(anchored.Name, exception.Reference);
        Assert.NotNull(anchored.Name.Source);
        Assert.Equal(anchored.Name.Source, exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("app.items.missing")]
    [InlineData("app.items.\"Id\"")]
    [InlineData("app.pair.missing")]
    public void RoutineTypeOf_RejectsMissingColumnsWithReferenceSource(string reference)
    {
        var statement = Assert.IsType<CreateFunction>(ParseStatement(
            $"CREATE FUNCTION f() RETURNS {reference}%TYPE LANGUAGE C AS 'opaque'", sourceId: 160));
        var anchored = Assert.IsType<DataTypeReference.PgTypeOf>(
            Assert.IsType<StatementFunctionReturn.DataTypeReturn>(statement.ReturnType).DataType);
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 160);
        builder.ProcessStatements(ParseStatements("CREATE TABLE app.items (id INT); CREATE TYPE app.pair AS (id INT)"), GetSchema(), 161);

        var exception = Assert.Throws<SqlSyntaxException.TypeOfColumnNotFound>(builder.ToDefinition);

        Assert.Equal(anchored.Name, exception.Reference);
        Assert.Equal(reference.Contains("pair", StringComparison.Ordinal) ? "pair" : "items", exception.Relation.Name);
        Assert.NotNull(anchored.Name.Source);
        Assert.Equal(anchored.Name.Source, exception.ObjectSourceRef);
    }

    [Fact]
    public void RoutineTypeOf_DoesNotFallThroughToLaterRelationsForMissingColumns()
    {
        PgConfig config = PgTestConfig.GetTestConfig() with
        {
            SearchPath = [new Identifier("first"), new Identifier("second")]
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE FUNCTION f(value items.id%TYPE)
                RETURNS INT LANGUAGE C AS 'opaque';
            CREATE TABLE first.items (other INT);
            CREATE TABLE second.items (id INT)
            """), GetSchema(), 162);

        var exception = Assert.Throws<SqlSyntaxException.TypeOfColumnNotFound>(builder.ToDefinition);

        Assert.Equal(("catalog", "first", "items"), exception.Relation.Strings);
    }

    [Theory]
    [InlineData("id%TYPE")]
    [InlineData("extra.catalog.app.items.id%TYPE")]
    [InlineData("app.items.id%TYPE[]")]
    [InlineData("app.items.id%TYPE ARRAY")]
    public void RoutineTypeOf_RejectsUnsupportedReferenceShapes(string reference)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION f(value {reference})
                RETURNS INT LANGUAGE C AS 'opaque';
            CREATE TABLE app.items (id INT)
            """, sourceId: 163), GetSchema(), 163);

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);

        Assert.Equal(163, exception.ObjectSourceRef?.SourceId);
        Assert.Contains("%TYPE", exception.Message);
    }

    [Fact]
    public void RoutineTypeOf_ReportsSourcelessArrayElementAnchorAtRoutine()
    {
        var function = Assert.IsType<CreateFunction>(ParseStatement("CREATE FUNCTION f(value INT) RETURNS INT LANGUAGE C AS 'opaque'"));
        StatementRoutineParameter parameter = Assert.Single(function.Parameters);
        var anchor = new DataTypeReference.PgTypeOf(new ObjectName([new Identifier("app"), new Identifier("items"), new Identifier("id")]));
        function = function with
        {
            Parameters = [parameter with { DataType = new DataTypeReference.Array(anchor, [new DataTypeReference.Array.Dimension(null)]) }]
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([function], GetSchema(), 164);

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);

        Assert.Equal(new SourceRef(164, function.Meta.Start!.Value, function.Meta.End!.Value), exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("BOOLEAN", 1, true, "char", "PLAIN")]
    [InlineData("SMALLINT", 2, true, "int2", "PLAIN")]
    [InlineData("INT", 4, true, "int4", "PLAIN")]
    [InlineData("OID", 4, true, "int4", "PLAIN")]
    [InlineData("BIGINT", 8, true, "double", "PLAIN")]
    [InlineData("REAL", 4, true, "int4", "PLAIN")]
    [InlineData("DOUBLE PRECISION", 8, true, "double", "PLAIN")]
    [InlineData("TIME WITH TIME ZONE", 12, false, "double", "PLAIN")]
    [InlineData("TIME WITHOUT TIME ZONE", 8, true, "double", "PLAIN")]
    [InlineData("TIME", 8, true, "double", "PLAIN")]
    [InlineData("UUID", 16, false, "char", "PLAIN")]
    [InlineData("INTERVAL", 16, false, "double", "PLAIN")]
    [InlineData("MACADDR", 6, false, "int4", "PLAIN")]
    [InlineData("MACADDR8", 8, false, "int4", "PLAIN")]
    [InlineData("LINE", 24, false, "double", "PLAIN")]
    [InlineData("CIRCLE", 24, false, "double", "PLAIN")]
    [InlineData("LSEG", 32, false, "double", "PLAIN")]
    [InlineData("BOX", 32, false, "double", "PLAIN")]
    [InlineData("NUMERIC(12,3)", null, false, "int4", "MAIN")]
    [InlineData("VARCHAR(12)", null, false, "int4", "EXTENDED")]
    [InlineData("POLYGON", null, false, "double", "EXTENDED")]
    [InlineData("TSQUERY", null, false, "int4", "PLAIN")]
    [InlineData("INT[]", null, false, "int4", "EXTENDED")]
    [InlineData("TIMESTAMP[]", null, false, "double", "EXTENDED")]
    public void TypeDefaults_LikeUsesStoredRepresentationRatherThanTypeModifiers(
        string like, int? length, bool byValue, string alignment, string storage)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            $"CREATE TYPE t (INPUT = read_t, OUTPUT = write_t, LIKE = {like})"), GetSchema(), 170);
        AddBaseTypeIo(builder, "t", "read_t", "write_t");

        PgCustomType.Base type = Assert.IsType<PgCustomType.Base>(Assert.Single(builder.ToDefinition().CustomTypes.Values));

        Assert.Null(type.Options.Like);
        if (length is { } fixedLength)
        {
            Assert.Equal((uint)fixedLength, Assert.IsType<PgInternalTypeLength.Fixed>(type.Options.InternalLength).Value);
        }
        else
        {
            Assert.IsType<PgInternalTypeLength.Variable>(type.Options.InternalLength);
        }
        Assert.Equal(byValue, type.Options.PassedByValue);
        Assert.Equal(PgTypeAlignment.Parse(alignment), type.Options.Alignment);
        Assert.Equal(PgColumnStorageMode.Parse(storage), type.Options.Storage);
        Assert.False(type.Options.Collatable);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()), GetSchema(), 171);
        AddBaseTypeIo(rebuilt, "t", "read_t", "write_t");

        Assert.Equal(type, Assert.Single(rebuilt.ToDefinition().CustomTypes.Values));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeDefaults_LikeUsesConfiguredServerPassingConvention(bool byValue)
    {
        PgConfig config = PgTestConfig.GetTestConfig();
        config = config with { ServerDefaults = config.ServerDefaults with { Float8PassByValue = byValue } };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements(
            "CREATE TYPE t (INPUT = read_t, OUTPUT = write_t, LIKE = BIGINT)"), GetSchema(), 172);
        AddBaseTypeIo(builder, "t", "read_t", "write_t");

        PgCustomType.Base type = Assert.IsType<PgCustomType.Base>(Assert.Single(builder.ToDefinition().CustomTypes.Values));

        Assert.Equal(byValue, type.Options.PassedByValue);
        Assert.Equal(8u, Assert.IsType<PgInternalTypeLength.Fixed>(type.Options.InternalLength).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeDefaults_ResolveForwardLikeChainsAndExplicitOverrides(bool reverse)
    {
        string[] declarations =
        [
            "CREATE TYPE app.leaf (INPUT = read_leaf, OUTPUT = write_leaf, LIKE = app.middle, ALIGNMENT = double, STORAGE = external)",
            "CREATE TYPE app.middle (INPUT = read_middle, OUTPUT = write_middle, LIKE = app.root)",
            "CREATE TYPE app.root (INPUT = read_root, OUTPUT = write_root, LIKE = TEXT, COLLATABLE = true, DEFAULT = 'root')",
            "CREATE TABLE items (value app.leaf)"
        ];
        var builder = CreateBuilder();
        foreach (string statement in reverse ? declarations.Reverse() : declarations)
        {
            builder.ProcessStatements(ParseStatements(statement), GetSchema(), 173);
        }
        AddBaseTypeIo(builder, "app.leaf", "read_leaf", "write_leaf");
        AddBaseTypeIo(builder, "app.middle", "read_middle", "write_middle");
        AddBaseTypeIo(builder, "app.root", "read_root", "write_root");

        PgDefinition definition = builder.ToDefinition();
        PgCustomType.Base leaf = Assert.IsType<PgCustomType.Base>(
            definition.CustomTypes[new ObjectHandle("catalog", "app", "leaf", PgNameScopes.Type)]);
        PgColumn column = Assert.Single(Assert.Single(definition.Tables.Values).Columns);

        Assert.IsType<PgInternalTypeLength.Variable>(leaf.Options.InternalLength);
        Assert.False(leaf.Options.PassedByValue);
        Assert.Equal(PgTypeAlignment.Double, leaf.Options.Alignment);
        Assert.Equal(PgColumnStorageMode.External, leaf.Options.Storage);
        Assert.Null(leaf.Options.Default);
        Assert.False(leaf.Options.Collatable);
        Assert.Equal(PgColumnStorageMode.External, column.Storage);
        Assert.Null(column.Collation);
        Assert.Null(column.Default);
        Assert.IsType<ColumnOption.Nullability.Null>(column.Nullability);
    }

    [Fact]
    public void TypeDefaults_DomainInheritanceIsStoredOnDomainsNotColumnDefaultsOrNotNull()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (
                inherited app.child,
                overridden app.child DEFAULT NULL,
                generated app.child GENERATED ALWAYS AS ('generated') STORED);

            CREATE DOMAIN app.child
                AS app.parent;

            CREATE DOMAIN app.parent
                AS TEXT COLLATE app.labels DEFAULT 'parent' NOT NULL;

            CREATE TYPE app.pair AS (label app.child)
            """), GetSchema(), 174);

        PgDefinition definition = builder.ToDefinition();
        PgCustomType.Domain child = Assert.IsType<PgCustomType.Domain>(
            definition.CustomTypes[new ObjectHandle("catalog", "app", "child", PgNameScopes.Type)]);
        PgCustomType.Domain parent = Assert.IsType<PgCustomType.Domain>(
            definition.CustomTypes[new ObjectHandle("catalog", "app", "parent", PgNameScopes.Type)]);
        PgTable table = Assert.Single(definition.Tables.Values);

        Assert.Equal(parent.Collation, child.Collation);
        Assert.Equal(parent.Default, child.Default);
        Assert.Empty(child.Constraints);

        Assert.Equal(PgColumnStorageMode.Extended, table.Columns[0].Storage);
        Assert.Equal(child.Collation, table.Columns[0].Collation);
        Assert.IsType<ColumnOption.Nullability.Null>(table.Columns[0].Nullability);
        Assert.Null(table.Columns[0].Default);

        Assert.IsType<Value.Null>(Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(table.Columns[1].Default).Value);

        Assert.Null(table.Columns[2].Default);
        Assert.Equal(GenerationMode.Stored, table.Columns[2].Generated?.Mode);

        PgCustomType.Composite pair = Assert.IsType<PgCustomType.Composite>(
            definition.CustomTypes[new ObjectHandle("catalog", "app", "pair", PgNameScopes.Type)]);
        Assert.Equal(child.Collation, Assert.Single(pair.Attributes).Collation);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ",
            definition.CustomTypes.Values.Select(type => type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql())
                .Concat(definition.Tables.Values.Select(item => item.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql())))), GetSchema(), 175);
        AddSupportFunctions(rebuilt, definition);
        PgDefinition roundTrip = rebuilt.ToDefinition();

        Assert.Equal(definition.CustomTypes, roundTrip.CustomTypes);
        Assert.Equal(definition.Tables, roundTrip.Tables);
    }

    [Fact]
    public void TypeDefaults_DomainsInheritBaseTypeLiteralDefaultsWithoutTreatingThemAsSql()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE DOMAIN wrapper AS scalar;
            CREATE TYPE scalar (INPUT = read_scalar, OUTPUT = write_scalar, DEFAULT = 'it''s literal')
            """), GetSchema(), 181);
        AddBaseTypeIo(builder, "scalar", "read_scalar", "write_scalar");

        PgDefinition definition = builder.ToDefinition();
        PgCustomType.Domain domain = Assert.IsType<PgCustomType.Domain>(
            definition.CustomTypes[new ObjectHandle("catalog", "public", "wrapper", PgNameScopes.Type)]);
        var cast = Assert.IsType<Cast>(domain.Default);
        var literal = Assert.IsType<Value.SingleQuotedString>(Assert.IsType<LiteralValue>(cast.Expression).Value);

        Assert.Equal("it's literal", literal.GetDecodedText());
        Assert.IsType<DataTypeReference.Named>(cast.DataType);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ",
            definition.CustomTypes.Values.Select(type => type.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()))), GetSchema(), 182);
        AddSupportFunctions(rebuilt, definition);

        Assert.Equal(definition.CustomTypes, rebuilt.ToDefinition().CustomTypes);
    }

    [Fact]
    public void TypeDefaults_DomainNullDefaultOverridesInheritedDefaultButPlainNullDefaultIsAbsent()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE DOMAIN parent AS INT DEFAULT 7;
            CREATE DOMAIN child AS parent DEFAULT NULL;
            CREATE DOMAIN plain AS INT DEFAULT (NULL);
            CREATE TABLE items (
                domain_value child DEFAULT NULL,
                plain_value INT DEFAULT (NULL),
                array_value child[] DEFAULT NULL
            )
            """), GetSchema(), 176);

        PgDefinition definition = builder.ToDefinition();
        PgCustomType.Domain child = Assert.IsType<PgCustomType.Domain>(
            definition.CustomTypes[new ObjectHandle("catalog", "public", "child", PgNameScopes.Type)]);
        PgCustomType.Domain plain = Assert.IsType<PgCustomType.Domain>(
            definition.CustomTypes[new ObjectHandle("catalog", "public", "plain", PgNameScopes.Type)]);
        PgTable table = Assert.Single(definition.Tables.Values);

        Assert.IsType<Value.Null>(Assert.IsType<LiteralValue>(child.Default).Value);

        Assert.Null(plain.Default);

        Assert.NotNull(table.Columns[0].Default);
        Assert.Null(table.Columns[1].Default);
        Assert.Null(table.Columns[2].Default);
    }

    [Fact]
    public void TypeDefaults_CollationStorageAndDefaultsDistinguishDomainsArraysAndRanges()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (
                domain_value label,
                domain_array label[],
                array_domain labels,
                mood mood,
                row_value pair,
                range_value span,
                multi_value spans,
                overridden label COLLATE app.other STORAGE external
            );
            CREATE DOMAIN labels AS label[];
            CREATE DOMAIN label AS TEXT COLLATE app.labels DEFAULT 'label';
            CREATE TYPE pair AS (id INT);
            CREATE TYPE mood AS ENUM ('one');
            CREATE TYPE span AS RANGE (SUBTYPE = label, MULTIRANGE_TYPE_NAME = spans)
            """), GetSchema(), 177);

        PgDefinition definition = builder.ToDefinition();
        PgTable table = Assert.Single(definition.Tables.Values);
        ObjectName collation = table.Columns[0].Collation!;

        Assert.Equal(collation, table.Columns[1].Collation);
        Assert.Equal(collation, table.Columns[2].Collation);
        Assert.Null(Assert.IsType<PgCustomType.Domain>(
            definition.CustomTypes[new ObjectHandle("catalog", "public", "labels", PgNameScopes.Type)]).Default);
        Assert.All(table.Columns.Take(3), column => Assert.Equal(PgColumnStorageMode.Extended, column.Storage));
        Assert.Equal(PgColumnStorageMode.Plain, table.Columns[3].Storage);
        Assert.Equal(PgColumnStorageMode.Extended, table.Columns[4].Storage);
        Assert.Null(table.Columns[5].Collation);
        Assert.Equal(PgColumnStorageMode.Extended, table.Columns[5].Storage);
        Assert.Null(table.Columns[6].Collation);
        Assert.Equal(PgColumnStorageMode.Extended, table.Columns[6].Storage);
        Assert.Equal("\"app\".\"other\"", table.Columns[7].Collation?.ToSql());
        Assert.Equal(PgColumnStorageMode.External, table.Columns[7].Storage);
        Assert.Equal(collation, Assert.IsType<PgCustomType.Range>(
            definition.CustomTypes[new ObjectHandle("catalog", "public", "span", PgNameScopes.Type)]).Collation);
        Assert.All(table.Columns, column => Assert.Null(column.Default));
    }

    [Theory]
    [InlineData("SMALLINT", 1L, 1L, 32767L)]
    [InlineData("INT", 1L, 1L, 2147483647L)]
    [InlineData("BIGINT", 1L, 1L, long.MaxValue)]
    [InlineData("pg_catalog.int2", -1L, -32768L, -1L)]
    [InlineData("pg_catalog.int4", -1L, -2147483648L, -1L)]
    [InlineData("pg_catalog.int8", -1L, long.MinValue, -1L)]
    public void TypeDefaults_IdentityDefaultBoundsUseResolvedIntegerTypeAndDirection(
        string type, long increment, long minimum, long maximum)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (id {type} GENERATED ALWAYS AS IDENTITY
                (INCREMENT {increment} NO MINVALUE NO MAXVALUE))
            """), GetSchema(), 178);

        PgColumn column = Assert.Single(Assert.Single(builder.ToDefinition().Tables.Values).Columns);
        PgIdentityOptions options = column.Identity!.BackingSequence.Options!;

        Assert.Equal(minimum, options.MinValue?.Value);
        Assert.Equal(maximum, options.MaxValue?.Value);
        Assert.Null(options.Start);
        Assert.Null(options.Cache);
        Assert.Null(options.Cycle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeDefaults_GenerationUsesConfiguredModeAndResolvedType(bool stored)
    {
        PgConfig config = PgTestConfig.GetTestConfig();
        config = config with
        {
            AttributeDefaults = config.AttributeDefaults with
            {
                GeneratedColumnMode = stored ? GenerationMode.Stored : GenerationMode.Virtual
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (value label GENERATED ALWAYS AS ('value'));
            CREATE DOMAIN label AS TEXT DEFAULT 'domain default' NOT NULL
            """), GetSchema(), 183);

        if (!stored)
        {
            Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
            return;
        }
        PgColumn column = Assert.Single(Assert.Single(builder.ToDefinition().Tables.Values).Columns);

        Assert.Equal(GenerationMode.Stored, column.Generated?.Mode);
        Assert.Equal(PgColumnStorageMode.Extended, column.Storage);
        Assert.Null(column.Default);
        Assert.IsType<ColumnOption.Nullability.Null>(column.Nullability);
    }

    [Theory]
    [InlineData("label")]
    [InlineData("label[]")]
    public void TypeDefaults_RejectVirtualGeneratedUserDefinedTypesWithColumnSource(string type)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(
            $"CREATE TABLE items (value {type} GENERATED ALWAYS AS ('value') VIRTUAL)"), GetSchema(), 179);
        builder.ProcessStatements(ParseStatements("CREATE DOMAIN label AS TEXT"), GetSchema(), 180);

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);

        Assert.Equal(179, exception.ObjectSourceRef?.SourceId);
        Assert.Contains("virtual generated", exception.Message);
    }

    [Theory]
    [InlineData("SMALLSERIAL", "SMALLINT")]
    [InlineData("SERIAL2", "SMALLINT")]
    [InlineData("SERIAL", "INT")]
    [InlineData("SERIAL4", "INT")]
    [InlineData("BIGSERIAL", "BIGINT")]
    [InlineData("SERIAL8", "BIGINT")]
    [InlineData("\"smallserial\"", "SMALLINT")]
    [InlineData("\"serial2\"", "SMALLINT")]
    [InlineData("\"serial\"", "INT")]
    [InlineData("\"serial4\"", "INT")]
    [InlineData("\"bigserial\"", "BIGINT")]
    [InlineData("\"serial8\"", "BIGINT")]
    public void SerialColumns_ExpandToOwnedSequenceDefaultsAndReconstruct(string spelling, string integerType)
    {
        var builder = CreateBuilder();
        List<Statement> statements = [.. ParseStatements($"""
            CREATE UNLOGGED TABLE "Items" ("Id" {spelling});
            CREATE FUNCTION read_id(value "Items"."Id"%TYPE) RETURNS "Items"."Id"%TYPE LANGUAGE SQL AS 'SELECT value'
            """)];
        string original = string.Join("; ", statements.Select(statement => statement.ToSql()));
        builder.ProcessStatements(statements, GetSchema(), 184);

        PgDefinition definition = builder.ToDefinition();
        PgTable table = Assert.Single(definition.Tables.Values);
        PgColumn column = Assert.Single(table.Columns);
        var sequenceDefault = Assert.IsType<ColumnOption.ColumnDefault.PgSequenceDefault>(column.Default);
        PgStoredFunction function = Assert.Single(definition.Functions.Values);

        Assert.Equal(integerType, column.DataType.ToSql());
        Assert.Equal("Id", column.Name.Name);
        Assert.IsType<ColumnOption.Nullability.NotNull>(column.Nullability);
        Assert.Equal(PgColumnStorageMode.Plain, column.Storage);
        Assert.Null(column.Collation);
        Assert.Null(sequenceDefault.BackingSequence.Name);
        Assert.Null(sequenceDefault.BackingSequence.Options);
        Assert.Null(column.Identity);
        Assert.Null(column.Generated);
        Assert.True(table.Unlogged);

        Assert.Equal(integerType, Assert.Single(function.Parameters).DataType.ToSql());
        Assert.Equal([integerType], function.Identity.Parameters!.Value);
        Assert.Equal(integerType, Assert.IsType<FunctionReturn.DataTypeReturn>(function.ReturnType).DataType.ToSql());
        Assert.Equal(original, string.Join("; ", statements.Select(statement => statement.ToSql())));

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()),
            GetSchema(), 185);

        Assert.Equal(table, Assert.Single(rebuilt.ToDefinition().Tables.Values));
    }

    [Fact]
    public void SerialColumns_ExplicitNotNullAndSequenceAliasesCompareEquallyButIdentityAndPlainColumnsDoNot()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (
                automatic SERIAL,
                explicit SERIAL4 NOT NULL,
                identity_value INT GENERATED BY DEFAULT AS IDENTITY,
                ordinary INT NOT NULL)
            """), GetSchema(), 186);
        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);
        PgColumn serial = table.Columns[0];

        Assert.Equal(serial, table.Columns[1] with { Name = serial.Name });
        Assert.NotEqual(serial, table.Columns[2] with { Name = serial.Name });
        Assert.NotEqual(serial, table.Columns[3] with { Name = serial.Name });
    }

    [Theory]
    [InlineData("public.\"serial\"", "serial")]
    [InlineData("\"SERIAL\"", "SERIAL")]
    public void SerialColumns_DoNotExpandQualifiedOrCaseDistinctCustomTypeNames(string reference, string name)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (value {reference});
            CREATE DOMAIN "{name}" AS TEXT
            """), GetSchema(), 187);
        PgColumn column = Assert.Single(Assert.Single(builder.ToDefinition().Tables.Values).Columns);

        Assert.Equal(name, Assert.IsType<PgDataType.Custom>(column.DataType).Name.Name);
        Assert.Null(column.Default);
        Assert.IsType<ColumnOption.Nullability.Null>(column.Nullability);
    }

    [Theory]
    [InlineData("CREATE TABLE items (id SERIAL, CONSTRAINT pk PRIMARY KEY (id))")]
    [InlineData("CREATE TABLE items (CONSTRAINT pk PRIMARY KEY (id), id SERIAL)")]
    public void SerialColumns_PreserveNamedNotNullAndPrimaryKeyAttributes(string sql)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 188);
        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);

        Assert.IsType<ColumnOption.ColumnDefault.PgSequenceDefault>(Assert.Single(table.Columns).Default);
        Assert.Equal("pk", table.PrimaryKey?.Name.Name);

        var named = CreateBuilder();
        named.ProcessStatements(ParseStatements("CREATE TABLE items (id SERIAL CONSTRAINT required NOT NULL)"), GetSchema(), 189);
        PgColumn column = Assert.Single(Assert.Single(named.ToDefinition().Tables.Values).Columns);
        Assert.Equal("required", Assert.IsType<ColumnOption.Nullability.NotNull>(column.Nullability).Name?.Name);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"CREATE TABLE items ({column.ToStatementColumn().ToSql()})"), GetSchema(), 190);
        Assert.Equal(column, Assert.Single(Assert.Single(rebuilt.ToDefinition().Tables.Values).Columns));
    }

    [Theory]
    [InlineData("SERIAL DEFAULT 1", "DEFAULT")]
    [InlineData("SERIAL DEFAULT NULL", "DEFAULT")]
    [InlineData("SERIAL NULL", "NULL")]
    [InlineData("SERIAL GENERATED ALWAYS AS (1) STORED", "GENERATED")]
    [InlineData("SERIAL GENERATED ALWAYS AS IDENTITY", "IDENTITY")]
    [InlineData("SERIAL NOT NULL NO INHERIT", "NOT NULL NO INHERIT")]
    public void SerialColumns_RejectConflictingOptionsWithSource(string declaration, string conflict)
    {
        var builder = CreateBuilder();

        var exception = Assert.Throws<SqlSyntaxException.MutuallyExclusive>(() =>
            builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id {declaration})"), GetSchema(), 191));

        Assert.Equal(191, exception.ObjectSourceRef?.SourceId);
        Assert.Contains("SERIAL", exception.Message);
        Assert.Contains(conflict, exception.Message);
    }

    [Theory]
    [InlineData("SMALLSERIAL[]")]
    [InlineData("SERIAL[][]")]
    [InlineData("BIGSERIAL[2][3]")]
    [InlineData("\"serial\"[]")]
    public void SerialColumns_RejectArraysWithSource(string type)
    {
        var builder = CreateBuilder();

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id {type})"), GetSchema(), 192));

        Assert.Equal(192, exception.ObjectSourceRef?.SourceId);
        Assert.Contains("arrays of SERIAL", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SerialColumns_DoNotReserveGuessedSequenceNames(bool sequenceNamedTableFirst)
    {
        var builder = CreateBuilder();
        Statement[] statements = [.. ParseStatements("""
            CREATE TABLE items (id SERIAL);
            CREATE TABLE items_id_seq (value INT)
            """)];
        builder.ProcessStatements(sequenceNamedTableFirst ? statements.Reverse() : statements, GetSchema(), 193);
        PgDefinition definition = builder.ToDefinition();

        Assert.Equal(2, definition.Tables.Count);
        PgColumn column = Assert.Single(definition.Tables[new ObjectHandle("catalog", "public", "items")].Columns);
        Assert.Null(Assert.IsType<ColumnOption.ColumnDefault.PgSequenceDefault>(column.Default).BackingSequence.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SerialColumns_RejectReconstructionThatWouldDiscardManagedSequenceProperties(bool named)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id SERIAL)"), GetSchema(), 194);
        PgColumn column = Assert.Single(Assert.Single(builder.ToDefinition().Tables.Values).Columns);
        PgBackingSequence sequence = named
            ? new PgBackingSequence(ObjectIdentifier.FromStrings("catalog", "public", "custom_sequence"))
            : new PgBackingSequence(Options: new PgIdentityOptions(Cache: 10));
        column = column with { Default = new ColumnOption.ColumnDefault.PgSequenceDefault(sequence) };

        Assert.Throws<NotSupportedException>(() => column.ToStatementColumn());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Partitions_ResolveCrossSourceHierarchiesAndEffectiveRowsWithoutChangingAsts(bool reversed)
    {
        Statement[] statements = [.. ParseStatements("""
            CREATE TABLE app.lookup (value INT, CONSTRAINT lookup_pk PRIMARY KEY (value));
            CREATE TABLE app.root (
                id INT DEFAULT 10,
                label TEXT COLLATE "C" DEFAULT 'a',
                computed INT GENERATED ALWAYS AS (app.root.id + 1) STORED,
                CONSTRAINT root_check CHECK (app.root.id >= 0),
                CONSTRAINT root_fk FOREIGN KEY (id) REFERENCES app.lookup (value))
                PARTITION BY RANGE (id) TABLESPACE data_space;
            CREATE TABLE middle PARTITION OF app.root
                (label DEFAULT 'b', computed GENERATED ALWAYS AS (id + 2) STORED)
                FOR VALUES FROM (0) TO (100) PARTITION BY LIST (label);
            CREATE TABLE leaf PARTITION OF middle (id DEFAULT NULL) FOR VALUES IN ('b')
            """)];
        string original = string.Join("; ", statements.Select(statement => statement.ToSql()));
        var builder = CreateBuilder();
        IEnumerable<Statement> ordered = reversed ? statements.Reverse() : statements;
        foreach (Statement statement in ordered)
        {
            builder.ProcessStatements([statement], GetSchema(), 200 + Array.IndexOf(statements, statement));
        }
        PgDefinition definition = builder.ToDefinition();
        PgTable middle = definition.Tables[new ObjectHandle("catalog", "public", "middle")];
        PgTable leaf = definition.Tables[new ObjectHandle("catalog", "public", "leaf")];

        Assert.Equal("root", middle.PartitionOf?.Parent.Name);
        Assert.Equal("app", middle.PartitionOf?.Parent.Schema.Name);
        Assert.Equal("middle", leaf.PartitionOf?.Parent.Name);
        Assert.Equal(new[] { "id", "label", "computed" }, leaf.Columns.Select(column => column.Name.Name));
        Assert.All(leaf.Columns, column => Assert.Equal(leaf.Name, column.Name.Table));
        Assert.Null(leaf.Columns[0].Default);
        Assert.Equal("'b'", Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(leaf.Columns[1].Default).Value.ToSql());
        Assert.Equal("data_space", leaf.Tablespace?.Name);
        Assert.Equal(middle.Columns[1].Collation, leaf.Columns[1].Collation);
        Assert.Equal(middle.Columns[2].Generated, leaf.Columns[2].Generated);
        Assert.Single(leaf.Checks);
        Assert.Equal("lookup", Assert.Single(leaf.ForeignKeys.Values).ReferencedTable.Name);
        Assert.Equal(original, string.Join("; ", statements.Select(statement => statement.ToSql())));

        string reconstructed = string.Join("; ", definition.Tables.Values.Select(table =>
            table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()));
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(reconstructed), GetSchema(), 204);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Partitions_InheritSequenceReferencesWithoutAllocatingChildSequences(bool reversed)
    {
        Statement[] statements = [.. ParseStatements("""
            CREATE TABLE root (
                id SERIAL,
                identity_value BIGINT GENERATED BY DEFAULT AS IDENTITY (SEQUENCE NAME root_identity CACHE 7))
                PARTITION BY RANGE (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            CREATE TABLE grandchild PARTITION OF branch FOR VALUES IN (1);
            CREATE TABLE branch PARTITION OF root FOR VALUES FROM (10) TO (20) PARTITION BY LIST (identity_value)
            """)];
        var builder = CreateBuilder();
        builder.ProcessStatements(reversed ? statements.Reverse() : statements, GetSchema(), 205);
        PgDefinition definition = builder.ToDefinition();
        PgTable root = definition.Tables[new ObjectHandle("catalog", "public", "root")];
        PgTable child = definition.Tables[new ObjectHandle("catalog", "public", "grandchild")];

        Assert.Equal(root.Columns[0].Default, child.Columns[0].Default);
        Assert.Equal(root.Columns[1].Identity, child.Columns[1].Identity);
        Assert.All(child.Columns, column => Assert.IsType<ColumnOption.Nullability.NotNull>(column.Nullability));
        string sql = child.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();
        Assert.DoesNotContain("IDENTITY", sql);
        Assert.DoesNotContain("SERIAL", sql);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", definition.Tables.Values.Select(table =>
            table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()))), GetSchema(), 206);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Fact]
    public void Partitions_InheritPrimaryKeyNullabilityAndMaterializeClonedObjects()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (
                id INT,
                CONSTRAINT root_pk PRIMARY KEY (id)
            ) PARTITION BY RANGE (id);

            CREATE INDEX root_idx ON root (id);

            CREATE TABLE child
                PARTITION OF root FOR VALUES FROM (0) TO (10);

            CREATE INDEX child_local ON child (id)
            """), GetSchema(), 207);

        PgDefinition definition = builder.ToDefinition();
        PgTable child = definition.Tables[new ObjectHandle("catalog", "public", "child")];

        Assert.IsType<ColumnOption.Nullability.NotNull>(Assert.Single(child.Columns).Nullability);
        Assert.Null(child.PrimaryKey);
        var inheritedPrimaryIndex = Assert.IsType<PgInheritedIndex.Generated>(Assert.Single(child.InheritedIndexes,
            index => index.Definition.Unique && index.Definition.Columns.OfType<PgKeyPart.Column>().Any(column => column.Name.Name == "id")));
        Assert.Equal("root", inheritedPrimaryIndex.ParentTable.Name);
        PgInheritedConstraint inheritedPrimary = Assert.Single(child.InheritedConstraints);
        Assert.True(inheritedPrimary.IsPrimary);
        Assert.Equal("root_pk", inheritedPrimary.ParentName?.Name);
        Assert.Equal("child_local", Assert.Single(child.Indexes.Values).Name.Name);
        var inheritedStandalone = Assert.IsType<PgInheritedIndex.Existing>(Assert.Single(child.InheritedIndexes,
            index => index.ParentIndexName?.Name == "root_idx"));
        Assert.Equal("child_local", inheritedStandalone.ChildIndexName.Name);
    }

    [Theory]
    [InlineData(false, "", "DESC NULLS LAST")]
    [InlineData(true, "", "DESC NULLS LAST")]
    [InlineData(false, " UNIQUE", "NULLS FIRST")]
    public void Partitions_ResolveExplicitIndexAttachmentsAfterBuildingTheHierarchy(bool reversed, string uniqueness, string childOrdering)
    {
        Statement[] statements = [.. ParseStatements($"""
            CREATE TABLE root (id INT) PARTITION BY RANGE (id);
            CREATE{uniqueness} INDEX root_idx ON ONLY root (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            CREATE{uniqueness} INDEX child_idx ON ONLY child (id {childOrdering});
            ALTER INDEX root_idx ATTACH PARTITION child_idx
            """)];
        var builder = CreateBuilder();

        builder.ProcessStatements(reversed ? statements.Reverse() : statements, GetSchema(), 230);

        PgDefinition definition = builder.ToDefinition();
        PgTable child = definition.Tables[new ObjectHandle("catalog", "public", "child")];
        var attached = Assert.IsType<PgInheritedIndex.Existing>(Assert.Single(child.InheritedIndexes));
        Assert.Equal("child_idx", attached.ChildIndexName.Name);
        Assert.Equal("root_idx", attached.ParentIndexName?.Name);
        Assert.Equal("root", attached.ParentTable.Name);
        Assert.Equal(uniqueness.Length > 0, attached.Definition.Unique);
        AlterIndexAttachPartition emittedAttachment = Assert.Single(child.ToAttachIndexStatements(true));
        Assert.Equal(["public", "child_idx"], emittedAttachment.Partition.Values.Select(identifier => identifier.Name));
        Assert.Equal("\"public\".\"child_idx\"", emittedAttachment.Partition.ToString());
        Assert.Equal("ALTER INDEX \"public\".\"root_idx\" ATTACH PARTITION \"public\".\"child_idx\"", emittedAttachment.ToSql());

        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager();
        List<Statement> emitted =
        [
            .. definition.Tables.Values.SelectMany<PgTable, Statement>(table =>
            [
                table.ToCreateStatement(true, manager),
                .. table.ToCreateIndexStatements(true, manager),
                .. table.ToAddIndexConstraintStatements(true),
                .. table.ToAttachIndexStatements(true)
            ])
        ];
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", emitted.Select(statement => statement.ToSql()))), GetSchema(), 233);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Fact]
    public void Partitions_ResolveExplicitIndexAttachmentsBesideAdoptedPrimaryKeys()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT NOT NULL) PARTITION BY RANGE (id);
            CREATE INDEX root_idx ON ONLY root (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            CREATE UNIQUE INDEX child_pk ON child (id);
            ALTER TABLE child ADD PRIMARY KEY USING INDEX child_pk;
            CREATE INDEX child_idx ON child (id);
            ALTER INDEX root_idx ATTACH PARTITION child_idx
            """), GetSchema(), 234);

        PgTable child = builder.ToDefinition().Tables.GetEntry("child");
        var attached = Assert.IsType<PgInheritedIndex.Existing>(Assert.Single(child.InheritedIndexes));
        Assert.Equal("child_idx", attached.ChildIndexName.Name);
        Assert.Equal("child_pk", child.PrimaryKey?.BackingIndex.Name?.Name);
    }

    [Fact]
    public void Partitions_ExplicitAttachmentReconstructionRequiresTheParentIndexName()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT) PARTITION BY RANGE (id);
            CREATE INDEX root_idx ON ONLY root (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            CREATE INDEX child_idx ON ONLY child (id);
            ALTER INDEX root_idx ATTACH PARTITION child_idx
            """), GetSchema(), 235);
        PgTable child = builder.ToDefinition().Tables.GetEntry("child");
        var attached = Assert.IsType<PgInheritedIndex.Existing>(Assert.Single(child.InheritedIndexes));
        child.InheritedIndexes[0] = attached with { ParentIndexName = null };

        var error = Assert.Throws<InvalidOperationException>(() => child.ToAttachIndexStatements(true).ToList());

        Assert.Contains("must name the parent index", error.Message);
    }

    [Fact]
    public void Partitions_KeepIncompatibleLocalIndexesSeparateFromAutomaticallyClonedIndexes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT, other INT) PARTITION BY RANGE (id);
            CREATE INDEX root_idx ON root (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            CREATE INDEX child_local ON child (other)
            """), GetSchema(), 231);

        PgTable child = builder.ToDefinition().Tables[new ObjectHandle("catalog", "public", "child")];

        Assert.Equal("child_local", Assert.Single(child.Indexes.Values).Name.Name);
        var clone = Assert.IsType<PgInheritedIndex.Generated>(Assert.Single(child.InheritedIndexes));
        Assert.Equal("id", Assert.IsType<PgKeyPart.Column>(Assert.Single(clone.Definition.Columns)).Name.Name);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("ALTER INDEX root_idx ATTACH PARTITION child_idx", true)]
    public void Partitions_OnlyReconstructExplicitAttachmentsOfMatchingExpressionIndexes(string attach, bool explicitAttachment)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (id INT) PARTITION BY RANGE (id);
            CREATE INDEX root_idx ON root ((root.id + 1)) WHERE root.id > 0;
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            CREATE INDEX child_idx ON child ((id + 1) NULLS FIRST) WHERE id > 0;
            {attach}
            """), GetSchema(), 234);

        PgTable child = builder.ToDefinition().Tables[new ObjectHandle("catalog", "public", "child")];
        var inherited = Assert.IsType<PgInheritedIndex.Existing>(Assert.Single(child.InheritedIndexes));
        Assert.Equal(explicitAttachment, inherited.ExplicitlyAttached);
        if (explicitAttachment)
        {
            AlterIndexAttachPartition statement = Assert.Single(child.ToAttachIndexStatements(false));
            Assert.Equal("root_idx", Assert.Single(statement.Index.Values).Name);
            Assert.Equal("child_idx", Assert.Single(statement.Partition.Values).Name);
        }
        else
        {
            Assert.Empty(child.ToAttachIndexStatements(false));
        }
    }

    [Fact]
    public void Partitions_MaterializeInheritedUniqueConstraintsAndBackingIndexes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (
                id INT,
                other INT,
                CONSTRAINT root_uq UNIQUE NULLS NOT DISTINCT (id, other)
            ) PARTITION BY RANGE (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10)
            """), GetSchema(), 235);

        PgTable child = builder.ToDefinition().Tables[new ObjectHandle("catalog", "public", "child")];
        PgInheritedConstraint inheritedConstraint = Assert.Single(child.InheritedConstraints);
        Assert.False(inheritedConstraint.IsPrimary);
        Assert.True(inheritedConstraint.NullsNotDistinct);
        Assert.Equal("root_uq", inheritedConstraint.ParentName?.Name);
        var inheritedIndex = Assert.IsType<PgInheritedIndex.Generated>(Assert.Single(child.InheritedIndexes));
        Assert.True(inheritedIndex.Definition.Unique);
        Assert.True(inheritedIndex.Definition.NullsNotDistinct);
        Assert.Equal("root_uq", inheritedIndex.Constraint?.ParentName?.Name);
    }

    [Fact]
    public void Partitions_ReuseEachLocalIndexAtMostOnceAcrossTheHierarchy()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT) PARTITION BY RANGE (id);
            CREATE INDEX root_first ON root (id);
            CREATE INDEX root_second ON root (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10) PARTITION BY RANGE (id);
            CREATE INDEX child_local ON child (id);
            CREATE TABLE leaf PARTITION OF child FOR VALUES FROM (0) TO (5)
            """), GetSchema(), 236);

        PgDefinition definition = builder.ToDefinition();
        PgTable child = definition.Tables.GetEntry("child");
        Assert.Equal("child_local", Assert.Single(child.InheritedIndexes.OfType<PgInheritedIndex.Existing>()).ChildIndexName.Name);
        Assert.Single(child.InheritedIndexes.OfType<PgInheritedIndex.Generated>());
        PgTable leaf = definition.Tables.GetEntry("leaf");
        Assert.Equal(2, leaf.InheritedIndexes.OfType<PgInheritedIndex.Generated>().Count());
        Assert.Single(leaf.InheritedIndexes, index => index.ParentIndexName?.Name == "child_local");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Partitions_OnlyReuseConstraintBackedIndexesForParentConstraints(bool hasChildConstraint)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT, CONSTRAINT root_uq UNIQUE (id)) PARTITION BY RANGE (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            CREATE UNIQUE INDEX child_standalone ON child (id)
            """ + (hasChildConstraint
                ? "; CREATE UNIQUE INDEX child_uq ON child (id); ALTER TABLE child ADD UNIQUE USING INDEX child_uq"
                : "")), GetSchema(), 237);

        PgTable child = builder.ToDefinition().Tables.GetEntry("child");
        PgInheritedIndex inherited = Assert.Single(child.InheritedIndexes);
        if (hasChildConstraint)
        {
            Assert.Equal("child_uq", Assert.IsType<PgInheritedIndex.Existing>(inherited).ChildIndexName.Name);
        }
        else
        {
            Assert.IsType<PgInheritedIndex.Generated>(inherited);
        }
    }

    [Theory]
    [InlineData("child_uq", true)]
    [InlineData("child_standalone", false)]
    public void Partitions_ExplicitAttachmentCannotReplaceAnInheritedConstraintIndex(string childIndex, bool matches)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (id INT, CONSTRAINT root_uq UNIQUE (id)) PARTITION BY RANGE (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            CREATE UNIQUE INDEX child_standalone ON child (id);
            CREATE UNIQUE INDEX child_uq ON child (id);
            ALTER TABLE child ADD UNIQUE USING INDEX child_uq;
            ALTER INDEX root_uq ATTACH PARTITION {childIndex}
            """), GetSchema(), 238);

        if (matches)
        {
            PgTable child = builder.ToDefinition().Tables[new ObjectHandle("catalog", "public", "child")];
            var inherited = Assert.IsType<PgInheritedIndex.Existing>(Assert.Single(child.InheritedIndexes));
            Assert.True(inherited.ExplicitlyAttached);
            Assert.Equal(Assert.Single(child.InheritedConstraints), inherited.Constraint);
        }
        else
        {
            var error = Assert.Throws<DefinitionException.InvalidIndexAttachment>(builder.ToDefinition);
            Assert.Contains("another index is already attached", error.Message);
        }
    }

    [Theory]
    [InlineData("root_first", "child_second", "another index is already attached for this partition")]
    [InlineData("root_second", "child_first", "the child index is already attached to another parent index")]
    public void Partitions_RejectConflictingExplicitIndexAttachments(string parent, string child, string reason)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (id INT) PARTITION BY RANGE (id);
            CREATE INDEX root_first ON ONLY root (id);
            CREATE INDEX root_second ON ONLY root (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            CREATE INDEX child_first ON child (id);
            CREATE INDEX child_second ON child (id);
            ALTER INDEX root_first ATTACH PARTITION child_first;
            ALTER INDEX {parent} ATTACH PARTITION {child}
            """), GetSchema(), 238);

        var error = Assert.Throws<DefinitionException.InvalidIndexAttachment>(builder.ToDefinition);

        Assert.Contains(reason, error.Message);
        Assert.Equal(238, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE INDEX child_idx ON ONLY child (other)")]
    [InlineData("CREATE UNIQUE INDEX child_idx ON child (id)")]
    [InlineData("CREATE INDEX child_idx ON child USING HASH (id)")]
    [InlineData("CREATE INDEX child_idx ON child (id) WHERE id > 0")]
    [InlineData("CREATE INDEX child_idx ON child (id) INCLUDE (other)")]
    public void Partitions_RejectIncompatibleExplicitIndexAttachmentsWithSource(string childIndex)
    {
        var builder = CreateBuilder();
        Statement[] declarations = [.. ParseStatements($"""
            CREATE TABLE root (id INT, other INT) PARTITION BY RANGE (id);
            CREATE INDEX root_idx ON ONLY root (id);
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            {childIndex};
            ALTER INDEX root_idx ATTACH PARTITION child_idx
            """)];
        builder.ProcessStatements(declarations, GetSchema(), 232);

        var error = Assert.Throws<DefinitionException.InvalidIndexAttachment>(builder.ToDefinition);

        Assert.Contains("the index definitions do not match", error.Message);
        Assert.Equal(232, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE TABLE root (id INT)")]
    [InlineData("CREATE TABLE root (id INT) PARTITION BY RANGE (id)")]
    public void Partitions_RejectExplicitAttachmentsOutsideDirectPartitionRelations(string root)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            {root};
            CREATE TABLE unrelated (id INT);
            CREATE INDEX root_idx ON ONLY root (id);
            CREATE INDEX unrelated_idx ON unrelated (id);
            ALTER INDEX root_idx ATTACH PARTITION unrelated_idx
            """), GetSchema(), 232);

        var error = Assert.Throws<DefinitionException.InvalidIndexAttachment>(builder.ToDefinition);

        Assert.Contains("not on a direct partition", error.Message);
        Assert.Equal(232, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void Partitions_RejectAttachmentBetweenIndexesWithDifferentNullDistinctness()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT) PARTITION BY RANGE (id);
            CREATE UNIQUE INDEX root_idx ON ONLY root (id) NULLS NOT DISTINCT;
            CREATE TABLE child PARTITION OF root FOR VALUES FROM (0) TO (10);
            CREATE UNIQUE INDEX child_idx ON child (id);
            ALTER INDEX root_idx ATTACH PARTITION child_idx
            """), GetSchema(), 232);

        var error = Assert.Throws<DefinitionException.InvalidIndexAttachment>(builder.ToDefinition);

        Assert.Contains("the index definitions do not match", error.Message);
        Assert.Equal(232, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void Partitions_RejectUnresolvedIndexAttachmentsWithSource()
    {
        var builder = CreateBuilder();
        Statement[] declarations = [.. ParseStatements("ALTER INDEX missing_parent ATTACH PARTITION missing_child")];
        builder.ProcessStatements(declarations, GetSchema(), 234);

        var error = Assert.Throws<DefinitionException.InvalidIndexAttachment>(builder.ToDefinition);

        Assert.Equal(234, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("label DEFAULT NULL")]
    [InlineData("label DEFAULT (NULL)")]
    public void Partitions_NullDefaultOverridesSurviveReconstructionWithoutAffectingEquality(string local)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (
                id INT,
                label TEXT DEFAULT 'parent'
            ) PARTITION BY LIST (id);

            CREATE TABLE child
                PARTITION OF root ({local})
                FOR VALUES IN (1)
            """), GetSchema(), 208);

        PgDefinition definition = builder.ToDefinition();
        PgTable child = definition.Tables[new ObjectHandle("catalog", "public", "child")];
        Assert.Null(child.Columns[1].Default);

        string sql = child.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();
        Assert.Contains("DEFAULT NULL", sql);
        Assert.Equal(child.PartitionOf, child.PartitionOf! with { NullDefaultOverrides = [] });
        Assert.Equal(child.PartitionOf!.GetHashCode(), (child.PartitionOf with { NullDefaultOverrides = [] }).GetHashCode());

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", definition.Tables.Values.Select(table =>
            table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()))), GetSchema(), 209);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData("CHECK (child.id > 0)", true)]
    [InlineData("CHECK (id < 0)", false)]
    public void Partitions_MergeMatchingChecksButRejectConflictingInheritedChecks(string check, bool matches)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (
                id INT,
                CONSTRAINT ck CHECK (root.id > 0)
            ) PARTITION BY LIST (id);

            CREATE TABLE child
                PARTITION OF root (CONSTRAINT ck {check})
                FOR VALUES IN (1)
            """), GetSchema(), 210);

        if (!matches)
        {
            var error = Assert.Throws<SqlSyntaxException.InvalidPartitionDefinition>(builder.ToDefinition);
            Assert.Equal(210, error.ObjectSourceRef?.SourceId);
            return;
        }

        PgTable child = builder.ToDefinition().Tables[new ObjectHandle("catalog", "public", "child")];
        Assert.Single(child.Checks);
    }

    [Theory]
    [InlineData("id NULL")]
    [InlineData("computed DEFAULT 1")]
    [InlineData("computed GENERATED ALWAYS AS (id + 2) VIRTUAL")]
    [InlineData("computed GENERATED ALWAYS AS (root.id + 2) STORED")]
    [InlineData("computed GENERATED ALWAYS AS (other_catalog.public.child.id + 2) STORED")]
    [InlineData("computed GENERATED ALWAYS AS (catalog.other_schema.child.id + 2) STORED")]
    [InlineData("id GENERATED ALWAYS AS (1) STORED")]
    public void Partitions_RejectIncompatibleLocalColumnAttributes(string local)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (id INT NOT NULL, computed INT GENERATED ALWAYS AS (id + 1) STORED) PARTITION BY RANGE (id);
            CREATE TABLE child PARTITION OF root ({local}) FOR VALUES FROM (0) TO (10)
            """), GetSchema(), 211);
        var error = Assert.Throws<SqlSyntaxException.InvalidPartitionDefinition>(builder.ToDefinition);
        Assert.Equal(211, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("missing DEFAULT 1")]
    [InlineData("id DEFAULT 1, id DEFAULT 2")]
    public void Partitions_RejectUnknownOrDuplicateColumnOverrides(string local)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (id INT) PARTITION BY LIST (id);
            CREATE TABLE child PARTITION OF root ({local}) FOR VALUES IN (1)
            """), GetSchema(), 212);
        var error = Assert.ThrowsAny<SqlSyntaxException>(builder.ToDefinition);
        Assert.Equal(212, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("root", "child")]
    [InlineData("child", "root")]
    [InlineData("root", "root")]
    public void Partitions_RejectCyclesWithSource(string first, string second)
    {
        var builder = CreateBuilder();
        string sql = first == second
            ? "CREATE TABLE root PARTITION OF root DEFAULT"
            : $"CREATE TABLE {first} PARTITION OF {second} DEFAULT; CREATE TABLE {second} PARTITION OF {first} DEFAULT";
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 213);
        var error = Assert.Throws<SqlSyntaxException.CyclicPartitionDependency>(builder.ToDefinition);
        Assert.Equal(213, error.ObjectSourceRef?.SourceId);
        Assert.Equal(error.Cycle[0], error.Cycle[^1]);
    }

    [Theory]
    [InlineData("CREATE TABLE root (id INT)", "DEFAULT")]
    [InlineData("CREATE TABLE root (id INT) PARTITION BY RANGE (id)", "FOR VALUES IN (1)")]
    [InlineData("CREATE TABLE root (id INT, other INT) PARTITION BY RANGE (id, other)", "FOR VALUES FROM (1) TO (2)")]
    [InlineData("CREATE TABLE root (id INT) PARTITION BY HASH (id)", "DEFAULT")]
    public void Partitions_RejectNonpartitionedParentsAndIncompatibleBounds(string parent, string bound)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"{parent}; CREATE TABLE child PARTITION OF root {bound}"), GetSchema(), 214);
        var error = Assert.Throws<SqlSyntaxException.InvalidPartitionDefinition>(builder.ToDefinition);
        Assert.Equal(214, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("RANGE (missing)")]
    [InlineData("LIST (id, other)")]
    [InlineData("HASH ((outside.id))")]
    public void Partitions_ValidateKeyReferencesAndStructuralKeyCounts(string keys)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE root (id INT, other INT) PARTITION BY {keys}"), GetSchema(), 215);
        var error = Assert.ThrowsAny<SqlSyntaxException>(builder.ToDefinition);
        Assert.Equal(215, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void Partitions_PreserveUnboundFunctionKeysAndTypedBoundSpellingsForLaterFinalization()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT)
                PARTITION BY RANGE ((util.key_type(id)) util.custom_ops);

            CREATE TABLE child
                PARTITION OF root
                FOR VALUES FROM ('001'::INT) TO (util.upper_bound())
            """), GetSchema(), 216);

        PgDefinition definition = builder.ToDefinition();
        PgTable root = definition.Tables[new ObjectHandle("catalog", "public", "root")];
        PgTable child = definition.Tables[new ObjectHandle("catalog", "public", "child")];
        Assert.Equal("custom_ops", Assert.Single(root.PartitionBy!.Keys).OperatorClass?.Values[^1].Name);
        Assert.Null(Assert.Single(root.PartitionBy.KeyBindings));

        var bounds = Assert.IsType<PgPartitionBounds.Range>(child.PartitionOf!.Bound);
        Assert.Null(Assert.IsType<PgPartitionBounds.RangeValue.ExpressionValue>(Assert.Single(bounds.From)).NormalizedExpression);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", definition.Tables.Values.Select(table =>
            table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()))), GetSchema(), 217);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Fact]
    public void Partitions_FinalizeBoundsAgainstImmediateParentKeysAfterRoutineRegistration()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE leaf
                PARTITION OF branch FOR VALUES IN ('007'::INT);

            CREATE TABLE branch
                PARTITION OF root FOR VALUES FROM ('001'::BIGINT) TO (MAXVALUE)
                PARTITION BY LIST ((public.key_for(code)));

            CREATE TABLE root (
                id BIGINT,
                code SMALLINT
            ) PARTITION BY RANGE (id);

            CREATE FUNCTION key_for(BIGINT) RETURNS BIGINT IMMUTABLE RETURN $1;
            CREATE FUNCTION key_for(SMALLINT) RETURNS INT IMMUTABLE RETURN $1
            """), GetSchema(), 216);

        var tables = builder.ToDefinition().Tables;

        var rootKey = Assert.Single(tables.GetEntry("root").PartitionBy!.KeyBindings);
        Assert.IsType<DataType.BigInt>(rootKey!.DataType);
        Assert.Equal(["pg_catalog", "int8_ops"], rootKey.OperatorClass!.Values.Select(part => part.Name));

        var branchTable = tables.GetEntry("branch");

        var branchKey = Assert.Single(branchTable.PartitionBy!.KeyBindings);
        Assert.IsType<DataType.Int>(branchKey!.DataType);
        Assert.Equal(["pg_catalog", "int4_ops"], branchKey.OperatorClass!.Values.Select(part => part.Name));

        var range = Assert.IsType<PgPartitionBounds.Range>(branchTable.PartitionOf!.Bound);
        Assert.Equal("1", Assert.IsType<PgPartitionBounds.RangeValue.ExpressionValue>(Assert.Single(range.From)).NormalizedExpression!.ToSql());
        Assert.IsType<PgPartitionBounds.RangeValue.MaxValue>(Assert.Single(range.To));

        var list = Assert.IsType<PgPartitionBounds.List>(tables.GetEntry("leaf").PartitionOf!.Bound);
        Assert.Equal("7", Assert.Single(list.NormalizedValues!)!.ToSql());
        Assert.Equal("'007'::INT", Assert.Single(list.Values).ToSql());
    }

    [Fact]
    public void Partitions_CompareTypedLiteralsAndDefaultOperatorClassesWithoutChangingEmission()
    {
        const string header = """CREATE TABLE root (label TEXT COLLATE "C") PARTITION BY LIST (label""";

        var implicitBuilder = CreateBuilder();
        implicitBuilder.ProcessStatements(ParseStatements(header + "); CREATE TABLE leaf PARTITION OF root FOR VALUES IN ($q$label$q$)"),
            GetSchema(), 216);
        var implicitTables = implicitBuilder.ToDefinition().Tables;

        var explicitBuilder = CreateBuilder();
        explicitBuilder.ProcessStatements(ParseStatements(header + " pg_catalog.text_ops); CREATE TABLE leaf PARTITION OF root FOR VALUES IN ('label'::TEXT)"),
            GetSchema(), 217);
        var explicitTables = explicitBuilder.ToDefinition().Tables;

        Assert.Equal(implicitTables, explicitTables);
        var key = Assert.Single(implicitTables.GetEntry("root").PartitionBy!.KeyBindings);
        Assert.Equal("C", key!.Collation!.Values[^1].Name);
        Assert.Equal(["pg_catalog", "text_ops"], key.OperatorClass!.Values.Select(part => part.Name));
        Assert.Contains("$q$label$q$", implicitTables.GetEntry("leaf").ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Theory]
    [InlineData("SMALLINT", "-32768", "-32768")]
    [InlineData("BIGINT", "'9223372036854775807'", "9223372036854775807")]
    [InlineData("BOOLEAN", "TRUE", "TRUE")]
    [InlineData("INT", "5::INT", "5")]
    public void Partitions_NormalizeListBoundsForBoundKeyTypes(string type, string bound, string canonical)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (id {type}) PARTITION BY LIST (id);
            CREATE TABLE leaf PARTITION OF root FOR VALUES IN ({bound});
            """), GetSchema(), 217);

        var list = Assert.IsType<PgPartitionBounds.List>(builder.ToDefinition().Tables.GetEntry("leaf").PartitionOf!.Bound);
        Assert.Equal(canonical, Assert.Single(list.NormalizedValues!)!.ToSql());
        Assert.Equal(bound, Assert.Single(list.Values).ToSql());
    }

    [Fact]
    public void Partitions_UseTheCatalogDefaultForEachAccessMethodAndUnwrapDomains()
    {
        var config = PgTestConfig.GetTestConfig();
        var int4 = new PgOperatorClassCatalog.SchemaQualifiedName("pg_catalog", "int4");
        var catalog = new PgOperatorClassCatalog(
            [
                new("btree", new("extension", "range_ops"), int4, true),
                new("hash", new("extension", "hash_ops"), int4, true)
            ], [], [], []);
        config = config with { ServerDefaults = config.ServerDefaults with { OperatorClasses = catalog } };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE DOMAIN number AS INT;
            CREATE DOMAIN nested_number AS number;
            CREATE TABLE range_root (id nested_number) PARTITION BY RANGE (id);
            CREATE TABLE hash_root (id nested_number) PARTITION BY HASH (id)
            """), GetSchema(), 218);

        var tables = builder.ToDefinition().Tables;
        Assert.Equal(["extension", "range_ops"], Assert.Single(tables.GetEntry("range_root").PartitionBy!.KeyBindings)!
            .OperatorClass!.Values.Select(part => part.Name));
        Assert.Equal(["extension", "hash_ops"], Assert.Single(tables.GetEntry("hash_root").PartitionBy!.KeyBindings)!
            .OperatorClass!.Values.Select(part => part.Name));
    }

    [Theory]
    [InlineData(false, "pg_catalog")]
    [InlineData(true, "extension")]
    public void Partitions_ResolveExplicitNondefaultClassesThroughTheSearchPath(bool explicitCatalog, string expectedSchema)
    {
        var config = PgTestConfig.GetTestConfig(explicitCatalog
            ? [new("extension"), new("pg_catalog"), new("public")]
            : [new("extension"), new("public")]);
        var int4 = new PgOperatorClassCatalog.SchemaQualifiedName("pg_catalog", "int4");
        var catalog = new PgOperatorClassCatalog(
            [
                new("btree", new("pg_catalog", "special_ops"), int4, false),
                new("btree", new("extension", "special_ops"), int4, false),
                new("hash", new("extension", "hash_only_ops"), int4, false)
            ], [], [], []);
        config = config with { ServerDefaults = config.ServerDefaults with { OperatorClasses = catalog } };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT) PARTITION BY RANGE (id special_ops);
            CREATE TABLE wrong_method (id INT) PARTITION BY RANGE (id extension.hash_only_ops);
            CREATE TABLE wrong_type (id BIGINT) PARTITION BY RANGE (id extension.special_ops)
            """), GetSchema(), 219);

        var tables = builder.ToDefinition().Tables;
        var root = tables.GetEntry("root").PartitionBy!;
        Assert.Equal([expectedSchema, "special_ops"], Assert.Single(root.KeyBindings)!.OperatorClass!.Values.Select(part => part.Name));
        Assert.Single(Assert.Single(root.ToStatementPartitionBy().Keys).OperatorClass!.Values);
        Assert.Null(Assert.Single(tables.GetEntry("wrong_method").PartitionBy!.KeyBindings)!.OperatorClass);
        Assert.Null(Assert.Single(tables.GetEntry("wrong_type").PartitionBy!.KeyBindings)!.OperatorClass);
    }

    [Fact]
    public void Partitions_UseThePreferredBinaryCompatibleTypeInTheOfflineCatalog()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE implicit_class (label VARCHAR(20)) PARTITION BY LIST (label);
            CREATE TABLE explicit_class (label VARCHAR(20)) PARTITION BY LIST (label text_ops);
            CREATE TABLE compatible_class (label VARCHAR(20)) PARTITION BY LIST (label bpchar_ops)
            """), GetSchema(), 220);

        var tables = builder.ToDefinition().Tables;
        var implicitClass = tables.GetEntry("implicit_class").PartitionBy!;
        var compatibleClass = tables.GetEntry("compatible_class").PartitionBy!;
        Assert.Equal(implicitClass, tables.GetEntry("explicit_class").PartitionBy!);
        Assert.Equal(["pg_catalog", "text_ops"], Assert.Single(implicitClass.KeyBindings)!.OperatorClass!.Values.Select(part => part.Name));
        Assert.Equal(["pg_catalog", "bpchar_ops"], Assert.Single(compatibleClass.KeyBindings)!.OperatorClass!.Values.Select(part => part.Name));
    }

    [Fact]
    public void Partitions_ResolvePolymorphicOperatorClassesFromTheCatalog()
    {
        var config = PgTestConfig.GetTestConfig();
        PgOperatorClassCatalog catalog = config.ServerDefaults.OperatorClasses;
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                OperatorClasses = catalog with
                {
                    Classes = [
                        .. catalog.Classes,
                        new("btree", new("pg_catalog", "range_ops"), new("pg_catalog", "anyrange"), true),
                        new("btree", new("pg_catalog", "multirange_ops"), new("pg_catalog", "anymultirange"), true),
                        new("btree", new("pg_catalog", "record_ops"), new("pg_catalog", "record"), true)
                    ],
                    Types = [
                        .. catalog.Types,
                        new(new("pg_catalog", "int4multirange"), TypeKind.Multirange, TypeCategory.Range, false)
                    ]
                }
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE status AS ENUM ('ready', 'done');
            CREATE TYPE amount_range AS RANGE (SUBTYPE = INT);
            CREATE TYPE pair AS (first INT, second INT);
            CREATE TABLE by_enum (id status) PARTITION BY LIST (id);
            CREATE TABLE by_range (id amount_range) PARTITION BY RANGE (id);
            CREATE TABLE by_multirange (id INT4MULTIRANGE) PARTITION BY RANGE (id);
            CREATE TABLE by_record (id pair) PARTITION BY RANGE (id);
            CREATE TABLE by_array (id pair[]) PARTITION BY LIST (id);
            """), GetSchema(), 220);

        var tables = builder.ToDefinition().Tables;
        AssertClass("by_enum", "enum_ops");
        AssertClass("by_range", "range_ops");
        AssertClass("by_multirange", "multirange_ops");
        AssertClass("by_record", "record_ops");
        AssertClass("by_array", "array_ops");

        void AssertClass(string table, string expected)
        {
            var key = Assert.Single(tables.GetEntry(table).PartitionBy!.KeyBindings);
            Assert.Equal(["pg_catalog", expected], key!.OperatorClass!.Values.Select(part => part.Name));
        }
    }

    [Theory]
    [InlineData("INT", "any", true)]
    [InlineData("INT", "anynonarray", true)]
    [InlineData("INT", "anyarray", false)]
    [InlineData("INT[]", "anycompatiblearray", true)]
    [InlineData("INT[]", "anycompatiblenonarray", false)]
    [InlineData("status", "anyenum", true)]
    [InlineData("INT", "anyenum", false)]
    [InlineData("INT", "anycompatiblerange", false)]
    [InlineData("INT", "anycompatiblemultirange", false)]
    [InlineData("INT", "record", false)]
    [InlineData("pair[]", "_record", true)]
    [InlineData("INT[]", "_record", false)]
    [InlineData("INT", "unknown_pseudo_type", false)]
    public void Partitions_ExplicitPolymorphicClassesMatchOnlyCompatibleKeyTypes(string columnType, string inputType, bool matches)
    {
        var config = PgTestConfig.GetTestConfig();
        var catalog = new PgOperatorClassCatalog(
            [new("btree", new("public", "poly_ops"), new("pg_catalog", inputType), false)], [], [], []);
        config = config with { ServerDefaults = config.ServerDefaults with { OperatorClasses = catalog } };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements($"""
            CREATE TYPE status AS ENUM ('ready', 'done');
            CREATE TYPE pair AS (first INT, second INT);
            CREATE TABLE root (id {columnType}) PARTITION BY LIST (id public.poly_ops)
            """), GetSchema(), 220);

        ObjectName? resolved = Assert.Single(builder.ToDefinition().Tables.GetEntry("root").PartitionBy!.KeyBindings)!.OperatorClass;

        string[]? expected = matches ? ["public", "poly_ops"] : null;
        Assert.Equal(expected, resolved?.Values.Select(part => part.Name).ToArray());
    }

    [Fact]
    public void Partitions_ResolveImplicitMultirangesAndStaleCatalogEntries()
    {
        var config = PgTestConfig.GetTestConfig();
        PgOperatorClassCatalog catalog = config.ServerDefaults.OperatorClasses;
        var multirange = new PgOperatorClassCatalog.SchemaQualifiedName("public", "amount_multirange");
        var int4 = new PgOperatorClassCatalog.SchemaQualifiedName("pg_catalog", "int4");
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                OperatorClasses = catalog with
                {
                    Classes = [.. catalog.Classes, new("btree", new("public", "amount_ops"), multirange, false)],
                    Types = [.. catalog.Types, new(new("public", "status"), TypeKind.Domain, 'N', false, BaseType: int4)]
                }
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE amount_range AS RANGE (SUBTYPE = INT);
            CREATE TYPE status AS ENUM ('ready', 'done');
            CREATE TABLE by_multirange (id amount_multirange) PARTITION BY RANGE (id amount_ops);
            CREATE TABLE by_enum (id status) PARTITION BY LIST (id)
            """), GetSchema(), 220);

        var tables = builder.ToDefinition().Tables;
        AssertClass("by_multirange", ["public", "amount_ops"]);
        AssertClass("by_enum", ["pg_catalog", "enum_ops"]);

        void AssertClass(string table, string[] expected)
        {
            var key = Assert.Single(tables.GetEntry(table).PartitionBy!.KeyBindings);
            Assert.Equal(expected, key!.OperatorClass!.Values.Select(part => part.Name));
        }
    }

    [Fact]
    public void Partitions_LeaveAmbiguousBinaryCompatibleDefaultsPending()
    {
        var config = PgTestConfig.GetTestConfig();
        PgOperatorClassCatalog catalog = config.ServerDefaults.OperatorClasses;
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                OperatorClasses = catalog with
                {
                    Types = [.. catalog.Types.Select(type => type with { IsPreferred = false })]
                }
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE implicit_class (label VARCHAR(20)) PARTITION BY LIST (label);
            CREATE TABLE explicit_class (label VARCHAR(20)) PARTITION BY LIST (label pg_catalog.text_ops);
            """), GetSchema(), 220);

        var tables = builder.ToDefinition().Tables;
        Assert.Null(Assert.Single(tables.GetEntry("implicit_class").PartitionBy!.KeyBindings)!.OperatorClass);
        Assert.Equal(["pg_catalog", "text_ops"],
            Assert.Single(tables.GetEntry("explicit_class").PartitionBy!.KeyBindings)!.OperatorClass!.Values.Select(part => part.Name));
    }

    [Fact]
    public void Partitions_UseCatalogArrayIdentityAndSkipIncompatibleExplicitClasses()
    {
        var config = PgTestConfig.GetTestConfig();
        var pair = new PgOperatorClassCatalog.SchemaQualifiedName("public", "pair");
        var pairArray = new PgOperatorClassCatalog.SchemaQualifiedName("public", "_pair");
        var int4 = new PgOperatorClassCatalog.SchemaQualifiedName("pg_catalog", "int4");
        var catalog = new PgOperatorClassCatalog(
            [
                new("btree", new("public", "pair_array_ops"), pairArray, false),
                new("btree", new("public", "integer_ops"), int4, false)
            ],
            [
                new(pair, TypeKind.Composite, TypeCategory.Composite, false, ArrayType: pairArray),
                new(pairArray, TypeKind.Base, TypeCategory.Array, false, ArrayElement: pair)
            ], [], []);
        config = config with { ServerDefaults = config.ServerDefaults with { OperatorClasses = catalog } };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE pair AS (first INT, second INT);
            CREATE DOMAIN number AS INT;
            CREATE TABLE by_array (id pair[]) PARTITION BY LIST (id public.pair_array_ops);
            CREATE TABLE by_domain (id number) PARTITION BY LIST (id public.integer_ops);
            CREATE TABLE by_wrong_type (id pair[]) PARTITION BY LIST (id public.integer_ops);
            CREATE TABLE by_unknown_class (id INT) PARTITION BY LIST (id missing_ops);
            """), GetSchema(), 220);

        var tables = builder.ToDefinition().Tables;
        Assert.Equal(["public", "pair_array_ops"], GetClass("by_array")!.Values.Select(part => part.Name));
        Assert.Equal(["public", "integer_ops"], GetClass("by_domain")!.Values.Select(part => part.Name));
        Assert.Null(GetClass("by_wrong_type"));
        Assert.Null(GetClass("by_unknown_class"));

        ObjectName? GetClass(string table)
        {
            return Assert.Single(tables.GetEntry(table).PartitionBy!.KeyBindings)!.OperatorClass;
        }
    }

    [Fact]
    public void Partitions_ResolveQualifiedOperatorClassesAndSkipTheTemporarySchemaForUnqualifiedNames()
    {
        var config = PgTestConfig.GetTestConfig([new("pg_temp"), new("public"), new("pg_catalog")]);
        var int4 = new PgOperatorClassCatalog.SchemaQualifiedName("pg_catalog", "int4");
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                OperatorClasses = new PgOperatorClassCatalog(
                    [
                        new("btree", new("pg_temp", "special_ops"), int4, false),
                        new("btree", new("public", "special_ops"), int4, false)
                    ], [], [], [])
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE unqualified (id INT) PARTITION BY RANGE (id special_ops);
            CREATE TABLE qualified (id INT) PARTITION BY RANGE (id catalog.pg_temp.special_ops);
            CREATE TABLE foreign_catalog (id INT) PARTITION BY RANGE (id elsewhere.public.special_ops);
            """), GetSchema(), 220);

        var tables = builder.ToDefinition().Tables;
        Assert.Equal(["public", "special_ops"], GetClass("unqualified")!.Values.Select(part => part.Name));
        Assert.Equal(["pg_temp", "special_ops"], GetClass("qualified")!.Values.Select(part => part.Name));
        Assert.Null(GetClass("foreign_catalog"));

        ObjectName? GetClass(string table)
        {
            return Assert.Single(tables.GetEntry(table).PartitionBy!.KeyBindings)!.OperatorClass;
        }
    }

    [Theory]
    [InlineData("public", "extension", "key_for(id)", true)]
    [InlineData("extension", "public", "key_for(id)", false)]
    [InlineData("extension", "public", "public.key_for(id)", true)]
    public void Partitions_BindUnqualifiedCallsOnlyBeforeTheCatalog(string first, string last, string call, bool binds)
    {
        var config = PgTestConfig.GetTestConfig([new(first), new("pg_catalog"), new(last)]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION public.key_for(INT) RETURNS INT IMMUTABLE RETURN $1;
            CREATE TABLE root (id INT) PARTITION BY LIST (({call}));
            CREATE TABLE leaf PARTITION OF root FOR VALUES IN ('007');
            """), GetSchema(), 220);

        var tables = builder.ToDefinition().Tables;
        var key = Assert.Single(tables.GetEntry("root").PartitionBy!.KeyBindings);
        var list = Assert.IsType<PgPartitionBounds.List>(tables.GetEntry("leaf").PartitionOf!.Bound);
        if (binds)
        {
            Assert.IsType<DataType.Int>(key?.DataType);
            Assert.Equal("7", Assert.Single(list.NormalizedValues!)!.ToSql());
        }
        else
        {
            Assert.Null(key);
            Assert.Null(Assert.Single(list.NormalizedValues!));
        }
    }

    [Theory]
    [InlineData("public.key_for(value => id)", "")]
    [InlineData("public.key_for(id + 1)", "")]
    [InlineData("key_for(id)", "")]
    [InlineData("public.text_key(id)", "CREATE FUNCTION public.text_key(INT) RETURNS TEXT IMMUTABLE RETURN $1::TEXT;")]
    [InlineData("public.procedure_key(id)", "CREATE PROCEDURE public.procedure_key(INT) LANGUAGE SQL AS 'SELECT 1';")]
    [InlineData("pg_catalog.abs(id)", "")]
    [InlineData("public.key_for(id)", "CREATE FUNCTION public.key_for(INT, INT DEFAULT 0) RETURNS BIGINT IMMUTABLE RETURN $1::BIGINT;")]
    public void Partitions_KeepUnverifiedFunctionCallsAndBoundsPending(string call, string overload)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION public.key_for(value INT) RETURNS INT IMMUTABLE RETURN $1;
            {overload}
            CREATE TABLE root (id INT) PARTITION BY LIST (({call}));
            CREATE TABLE leaf PARTITION OF root FOR VALUES IN ('007');
            """), GetSchema(), 220);

        var tables = builder.ToDefinition().Tables;
        Assert.Null(Assert.Single(tables.GetEntry("root").PartitionBy!.KeyBindings));
        var list = Assert.IsType<PgPartitionBounds.List>(tables.GetEntry("leaf").PartitionOf!.Bound);
        Assert.Null(Assert.Single(list.NormalizedValues!));
        Assert.Equal("'007'", Assert.Single(list.Values).ToSql());
    }

    [Theory]
    [InlineData("status", "NULL")]
    [InlineData("BOOLEAN", "'yes'")]
    [InlineData("INT", "2147483648")]
    [InlineData("INT", "(1 + 2)")]
    [InlineData("INT", "'7'::BIGINT")]
    [InlineData("TEXT", "LOWER('ABC')")]
    public void Partitions_PreserveListBoundsThatCannotBeVerifiedOffline(string type, string bound)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TYPE status AS ENUM ('ready', 'done');
            CREATE TABLE root (id {type}) PARTITION BY LIST (id);
            CREATE TABLE leaf PARTITION OF root FOR VALUES IN ({bound});
            """), GetSchema(), 220);

        var tables = builder.ToDefinition().Tables;
        Assert.NotNull(Assert.Single(tables.GetEntry("root").PartitionBy!.KeyBindings));
        var list = Assert.IsType<PgPartitionBounds.List>(tables.GetEntry("leaf").PartitionOf!.Bound);
        Assert.Null(Assert.Single(list.NormalizedValues!));
        Assert.Equal(bound, Assert.Single(list.Values).ToSql());
    }

    [Fact]
    public void Partitions_BindQualifiedColumnKeysWithAnExplicitCollation()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (label TEXT) PARTITION BY LIST ((root.label COLLATE "C"));
            CREATE TABLE leaf PARTITION OF root FOR VALUES IN ($q$label$q$);
            """), GetSchema(), 220);

        var tables = builder.ToDefinition().Tables;
        var key = Assert.Single(tables.GetEntry("root").PartitionBy!.KeyBindings);
        Assert.IsType<DataType.Text>(key?.DataType);
        Assert.Equal("C", key!.Collation!.Values[^1].Name);
        var list = Assert.IsType<PgPartitionBounds.List>(tables.GetEntry("leaf").PartitionOf!.Bound);
        Assert.Equal("'label'", Assert.Single(list.NormalizedValues!)!.ToSql());
    }

    [Fact]
    public void Partitions_LeaveOperatorDependentKeysAndUnverifiedBoundsPending()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id SMALLINT, code INT) PARTITION BY RANGE (id, (code + 1));
            CREATE TABLE leaf PARTITION OF root FOR VALUES FROM (40000, 1) TO (50000, 2)
            """), GetSchema(), 216);

        var tables = builder.ToDefinition().Tables;
        var keys = tables.GetEntry("root").PartitionBy!.KeyBindings;
        Assert.IsType<PgDataType.PgSmallInt>(keys[0]!.DataType);
        Assert.Null(keys[1]);
        var range = Assert.IsType<PgPartitionBounds.Range>(tables.GetEntry("leaf").PartitionOf!.Bound);
        Assert.All(range.From.Concat(range.To), value =>
            Assert.Null(Assert.IsType<PgPartitionBounds.RangeValue.ExpressionValue>(value).NormalizedExpression));
    }

    [Fact]
    public void Partitions_FinalizeHashKeyWithoutRewritingHashBounds()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id OID) PARTITION BY HASH (id);
            CREATE TABLE leaf PARTITION OF root FOR VALUES WITH (MODULUS 4, REMAINDER 1)
            """), GetSchema(), 216);

        var tables = builder.ToDefinition().Tables;
        var key = Assert.Single(tables.GetEntry("root").PartitionBy!.KeyBindings);
        Assert.IsType<PgDataType.PgOid>(key!.DataType);
        Assert.Equal(["pg_catalog", "oid_ops"], key.OperatorClass!.Values.Select(part => part.Name));
        Assert.Equal(new PgPartitionBounds.Hash(4, 1), tables.GetEntry("leaf").PartitionOf!.Bound);
    }

    [Fact]
    public void Partitions_CanFinalizeLocalNamedConstraintsRepeatedlyWithoutMutatingDeclarations()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT)
                PARTITION BY LIST (id);

            CREATE TABLE child
                PARTITION OF root (CONSTRAINT child_pk PRIMARY KEY (id))
                FOR VALUES IN (1)
            """), GetSchema(), 218);
        PgDefinition first = builder.ToDefinition();
        PgDefinition second = builder.ToDefinition();

        Assert.Equal(first.Tables, second.Tables);
        Assert.Equal("child_pk", second.Tables[new ObjectHandle("catalog", "public", "child")].PrimaryKey?.Name.Name);
    }

    [Theory]
    [InlineData("", "heap", "parent_space")]
    [InlineData("TABLESPACE child_space", "heap", "child_space")]
    [InlineData("USING child_am", "child_am", "parent_space")]
    public void Partitions_InheritStorageAndPlacementUnlessLocallyOverridden(string local, string expectedMethod, string expectedSpace)
    {
        var config = PgTestConfig.GetTestConfig();
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                TableAccessMethod = new Identifier("custom_am"),
                Tablespace = new Identifier("session_space")
            }
        };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (
                id INT,
                label TEXT STORAGE MAIN COMPRESSION pglz COLLATE "C"
                ) PARTITION BY RANGE (id) USING heap TABLESPACE parent_space;

            CREATE TABLE child
                PARTITION OF root
                FOR VALUES FROM (0) TO (10) {local}
            """), GetSchema(), 219);

        PgDefinition definition = builder.ToDefinition();
        PgTable root = definition.Tables.GetEntry("root");
        PgTable child = definition.Tables.GetEntry("child");

        Assert.Equal(expectedSpace, child.Tablespace?.Name);
        Assert.Equal(expectedMethod, child.AccessMethod?.Name);
        Assert.Equal(root.Columns[1].Storage, child.Columns[1].Storage);
        Assert.Equal(root.Columns[1].Compression, child.Columns[1].Compression);
        Assert.Equal(root.Columns[1].Collation, child.Columns[1].Collation);
    }

    [Fact]
    public void Partitions_ResolveUnqualifiedParentsThroughSearchPathRatherThanChildSchema()
    {
        var config = PgTestConfig.GetTestConfig() with { SearchPath = [new Identifier("app"), new Identifier("public")] };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE public.root (id INT) PARTITION BY LIST (id);
            CREATE TABLE app.root (id BIGINT) PARTITION BY LIST (id);
            CREATE TABLE other.child PARTITION OF root FOR VALUES IN (1)
            """), GetSchema(), 220);
        PgTable child = builder.ToDefinition().Tables.GetEntry("child", "other");

        Assert.Equal("app", child.PartitionOf?.Parent.Schema.Name);
        Assert.IsType<DataType.BigInt>(Assert.Single(child.Columns).DataType);
    }

    [Fact]
    public void Partitions_PreserveQuotedCatalogQualifiedParentsAndAnchoredRowTypes()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE "Other"."Leaf"
                PARTITION OF catalog."App"."Root"
                FOR VALUES FROM (0) TO (10);

            CREATE FUNCTION f(value "Other"."Leaf"."Id"%TYPE)
                RETURNS "Other"."Leaf"."Id"%TYPE
                LANGUAGE SQL
                AS 'SELECT value';

            CREATE TABLE "App"."Root" ("Id" INT)
                PARTITION BY RANGE ("Id")
            """), GetSchema(), 221);

        PgDefinition definition = builder.ToDefinition();
        PgTable child = definition.Tables.GetEntry("Leaf", "Other");

        Assert.Equal("Root", child.PartitionOf?.Parent.Name);
        Assert.Equal("App", child.PartitionOf?.Parent.Schema.Name);
        Assert.Equal("Id", Assert.Single(child.Columns).Name.Name);
        Assert.IsType<DataType.Int>(Assert.Single(Assert.Single(definition.Functions.Values).Parameters).DataType);
    }

    [Theory]
    [InlineData("FOR VALUES FROM (MINVALUE, 1) TO (MAXVALUE, MAXVALUE)")]
    [InlineData("FOR VALUES FROM (MINVALUE, MINVALUE) TO (MAXVALUE, 1)")]
    public void Partitions_RejectInconsistentInfiniteBoundSuffixes(string bound)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (id INT, other INT) PARTITION BY RANGE (id, other);
            CREATE TABLE child PARTITION OF root {bound}
            """), GetSchema(), 222);
        var error = Assert.Throws<SqlSyntaxException.InvalidPartitionDefinition>(builder.ToDefinition);
        Assert.Equal(222, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void Partitions_RejectDuplicateDefaultPartitionsWithSecondChildSource()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT) PARTITION BY LIST (id);
            CREATE TABLE first_child PARTITION OF root DEFAULT
            """), GetSchema(), 223);
        builder.ProcessStatements(ParseStatements("CREATE TABLE second_child PARTITION OF root DEFAULT"), GetSchema(), 224);

        var error = Assert.Throws<SqlSyntaxException.InvalidPartitionDefinition>(builder.ToDefinition);
        Assert.Equal(224, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void Partitions_RejectLocalPrimaryKeysEvenWhenInheritedKeyMaterializationIsPendingAtAnAncestor()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT, CONSTRAINT root_pk PRIMARY KEY (id)) PARTITION BY RANGE (id);
            CREATE TABLE branch PARTITION OF root FOR VALUES FROM (0) TO (100) PARTITION BY LIST (id);
            CREATE TABLE child PARTITION OF branch (CONSTRAINT child_pk PRIMARY KEY (id)) FOR VALUES IN (1)
            """), GetSchema(), 225);
        var error = Assert.Throws<SqlSyntaxException.InvalidPartitionDefinition>(builder.ToDefinition);
        Assert.Equal(225, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("HASH (id)", "FOR VALUES WITH (MODULUS 4, REMAINDER 1)")]
    [InlineData("LIST (id)", "FOR VALUES IN (1, 2, NULL)")]
    [InlineData("RANGE (id)", "DEFAULT")]
    public void Partitions_FinalizeSupportedStructuralBoundKinds(string keys, string bound)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE child PARTITION OF root {bound};
            CREATE TABLE root (id INT) PARTITION BY {keys}
            """), GetSchema(), 226);
        PgDefinition definition = builder.ToDefinition();
        Assert.Equal("root", definition.Tables.GetEntry("child").PartitionOf?.Parent.Name);
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", definition.Tables.Values.Select(table =>
            table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()))), GetSchema(), 227);
        Assert.Equal(definition.Tables, rebuilt.ToDefinition().Tables);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(4, -1)]
    [InlineData(4, 4)]
    public void Partitions_ValidateHashBoundParametersOnSuppliedAsts(int modulus, int remainder)
    {
        var builder = CreateBuilder();
        var child = Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE child PARTITION OF root FOR VALUES WITH (MODULUS 4, REMAINDER 1)"));
        child = child with
        {
            PgOptions = child.PgOptions! with
            {
                PartitionOf = child.PgOptions.PartitionOf! with { Bound = new PgPartitionBound.HashValues(modulus, remainder) }
            }
        };
        builder.ProcessStatements(ParseStatements("CREATE TABLE root (id INT) PARTITION BY HASH (id)"), GetSchema(), 228);
        builder.ProcessStatements([child], GetSchema(), 229);
        var error = Assert.Throws<SqlSyntaxException.InvalidPartitionDefinition>(builder.ToDefinition);
        Assert.Equal(229, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void Partitions_ApplyLocalConstraintsToEffectiveColumnsWithoutMutatingParentsOrRepeatingRegistration()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE lookup (id INT, CONSTRAINT lookup_pk PRIMARY KEY (id));
            CREATE TABLE root (id INT, other INT) PARTITION BY LIST (id);
            CREATE TABLE child PARTITION OF root (
                id CONSTRAINT child_pk PRIMARY KEY,
                other CONSTRAINT child_unique UNIQUE CONSTRAINT child_check CHECK (child.other > 0),
                CONSTRAINT child_fk FOREIGN KEY (other) REFERENCES lookup (id),
                CONSTRAINT child_ex EXCLUDE USING gist ((child.other + 1) WITH =) WHERE (child.other > 0))
                FOR VALUES IN (1)
            """), GetSchema(), 230);

        PgDefinition first = builder.ToDefinition();
        PgDefinition second = builder.ToDefinition();
        Assert.Equal(first.Tables, second.Tables);

        builder.ProcessStatements(ParseStatements(
            "CREATE INDEX child_idx ON child ((child.other + 1)) WHERE other > 0"), GetSchema(), 230);
        first = builder.ToDefinition();
        PgTable root = first.Tables.GetEntry("root");
        PgTable child = first.Tables.GetEntry("child");

        Assert.IsType<ColumnOption.Nullability.Null>(root.Columns[0].Nullability);
        Assert.IsType<ColumnOption.Nullability.NotNull>(child.Columns[0].Nullability);
        Assert.Equal("child_pk", child.PrimaryKey?.Name.Name);
        Assert.Single(child.UniqueConstraints);
        Assert.Single(child.Checks);
        Assert.Single(child.ForeignKeys);
        Assert.Single(child.Exclusions);
        PgTableConstraint.Exclusion exclusion = Assert.Single(child.Exclusions.Values);
        Assert.DoesNotContain("child.", Assert.IsType<PgKeyPart.IndexExpression>(Assert.Single(exclusion.Elements).Key).Expression.ToSql());
        Assert.DoesNotContain("child.", exclusion.Predicate!.ToSql());
        Assert.Single(child.Indexes);
        Assert.Empty(root.UniqueConstraints);
        Assert.Empty(root.Checks);
        Assert.Empty(root.ForeignKeys);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", first.Tables.Values.Select(table =>
            table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql())
            .Concat(child.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager()).Select(statement => statement.ToSql())))),
            GetSchema(), 231);
        Assert.Equal(first.Tables, rebuilt.ToDefinition().Tables);
    }

    [Fact]
    public void Partitions_DropNoninheritableAttributesAndKeepDomainNullDefaults()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE DOMAIN number_with_default AS INT DEFAULT 7;
            CREATE TABLE root (
                id INT NOT NULL NO INHERIT,
                value number_with_default,
                CONSTRAINT local_check CHECK (id > 0) NO INHERIT)
                PARTITION BY LIST (id);

            CREATE TABLE child PARTITION OF root (value DEFAULT (NULL)) FOR VALUES IN (1)
            """), GetSchema(), 232);

        PgDefinition definition = builder.ToDefinition();
        PgTable root = definition.Tables.GetEntry("root");
        PgTable child = definition.Tables.GetEntry("child");

        Assert.IsType<ColumnOption.Nullability.NotNull>(root.Columns[0].Nullability);
        Assert.True(root.Columns[0].NullabilityOptions.NoInherit);

        Assert.IsType<ColumnOption.Nullability.Null>(child.Columns[0].Nullability);
        Assert.False(child.Columns[0].NullabilityOptions.NoInherit);
        Assert.IsType<Value.Null>(Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(child.Columns[1].Default).Value);

        Assert.Single(root.Checks);
        Assert.Empty(child.Checks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Partitions_RejectUnsupportedAndDuplicateOptionsOnSuppliedAsts(bool duplicate)
    {
        var child = Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE child PARTITION OF root (id DEFAULT 1) FOR VALUES IN (1)"));
        var column = Assert.IsType<StatementColumn.PgPartitionOverride>(Assert.Single(child.Columns));

        child = child with
        {
            Columns = [column with
            {
                Options = [.. column.Options, duplicate
                    ? new StatementColumnOption.Default.DefaultValue(new Value.Number("2", false))
                    : new StatementColumnOption.PgStorage(PgColumnStorageMode.Main)]
            }]
        };

        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE root (id INT) PARTITION BY LIST (id)"), GetSchema(), 233);
        builder.ProcessStatements([child], GetSchema(), 234);

        if (duplicate)
        {
            var error = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(builder.ToDefinition);
            Assert.Equal(234, error.ObjectSourceRef?.SourceId);
        }
        else
        {
            var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
            Assert.Equal(234, error.ObjectSourceRef?.SourceId);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeDefaults_RejectCyclicLikeDependenciesWithDeclarationSources(bool usedByTable)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE first_type (INPUT = read_first, OUTPUT = write_first, LIKE = second_type);
            CREATE TYPE second_type (INPUT = read_second, OUTPUT = write_second, LIKE = first_type)
            """), GetSchema(), 235);
        if (usedByTable)
        {
            builder.ProcessStatements(ParseStatements("CREATE TABLE items (value first_type)"), GetSchema(), 235);
        }

        var error = Assert.Throws<SqlSyntaxException.CyclicTypeDependency>(builder.ToDefinition);

        Assert.Equal(235, error.ObjectSourceRef?.SourceId);
        Assert.Equal(new[] { "first_type", "second_type", "first_type" }, error.Cycle.Select(name => name.Name));
    }

    [Theory]
    [InlineData("INT", "int4")]
    [InlineData("TIMESTAMP", "double")]
    public void TypeDefaults_MultirangesAndRelationArraysHaveTheirOwnRepresentation(string subtype, string alignment)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE source_row (id INT);
            CREATE TYPE scalar_range AS RANGE (SUBTYPE = {subtype});
            CREATE TYPE range_storage (INPUT = read_range, OUTPUT = write_range, LIKE = scalar_multirange);
            CREATE TABLE items (row_value source_row, row_array source_row[], range_value scalar_multirange)
            """), GetSchema(), 236);
        AddBaseTypeIo(builder, "range_storage", "read_range", "write_range");

        PgDefinition definition = builder.ToDefinition();
        PgCustomType.Base type = Assert.IsType<PgCustomType.Base>(definition.CustomTypes.GetEntry("range_storage", nameScope: PgNameScopes.Type));
        PgTable table = definition.Tables.GetEntry("items");

        Assert.IsType<PgInternalTypeLength.Variable>(type.Options.InternalLength);
        Assert.False(type.Options.PassedByValue);
        Assert.Equal(PgTypeAlignment.Parse(alignment), type.Options.Alignment);
        Assert.Equal(PgColumnStorageMode.Extended, type.Options.Storage);
        Assert.All(table.Columns, column =>
        {
            Assert.Equal(PgColumnStorageMode.Extended, column.Storage);
            Assert.Null(column.Collation);
        });
    }

    [Fact]
    public void BaseTypeOptions_PendingLikePropertiesSurviveReconstructionBeforeFinalization()
    {
        var name = ObjectIdentifier.FromStrings("catalog", "public", "pending");
        var pending = new PgCustomType.Base(name, new PgBaseTypeOptions(
            new PgTypeSupportFunction(new ObjectName(new Identifier("read_pending"))),
            new PgTypeSupportFunction(new ObjectName(new Identifier("write_pending"))))
        {
            Like = new DataType.Int()
        });
        string sql = pending.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();
        Assert.Contains("LIKE = INT", sql);
        Assert.DoesNotContain("INTERNALLENGTH", sql);
        Assert.DoesNotContain("PASSEDBYVALUE", sql);
        Assert.DoesNotContain("ALIGNMENT", sql);
        Assert.DoesNotContain("STORAGE", sql);

        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(sql), GetSchema(), 237);
        AddBaseTypeIo(builder, "pending", "read_pending", "write_pending");
        PgCustomType.Base finalized = Assert.IsType<PgCustomType.Base>(Assert.Single(builder.ToDefinition().CustomTypes.Values));
        Assert.Equal(4u, Assert.IsType<PgInternalTypeLength.Fixed>(finalized.Options.InternalLength).Value);
        Assert.True(finalized.Options.PassedByValue);
    }

    [Theory]
    [InlineData("generated")]
    [InlineData("identity")]
    [InlineData("datatype")]
    [InlineData("nullable")]
    [InlineData("no-inherit")]
    public void SerialColumns_RejectReconstructionOfIncompatibleCanonicalColumns(string incompatibility)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE items (id SERIAL)"), GetSchema(), 238);
        PgColumn column = Assert.Single(Assert.Single(builder.ToDefinition().Tables.Values).Columns);
        column = incompatibility switch
        {
            "generated" => column with { Generated = new ColumnOption.Generated.AsExpression(ParseExpression("1"), GenerationMode.Stored) },
            "identity" => column with { Identity = new PgIdentity(false, new PgBackingSequence()) },
            "datatype" => column with { DataType = new DataType.Text() },
            "nullable" => column with { Nullability = new ColumnOption.Nullability.Null() },
            "no-inherit" => column with { NullabilityOptions = new PgConstraintOptions { NoInherit = true } },
            _ => throw new InvalidOperationException()
        };

        Assert.Throws<NotSupportedException>(() => column.ToStatementColumn());
    }

    [Fact]
    public void Partitions_ApplyExpressionDefaultsNullableOverridesAndUnfilteredExclusions()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT, other INT DEFAULT util.parent_value()) PARTITION BY LIST (id);
            CREATE TABLE child PARTITION OF root (
                id NOT NULL,
                other NULL DEFAULT util.child_value(),
                CONSTRAINT ex EXCLUDE USING gist (id WITH =))
                FOR VALUES IN (1) USING heap
            """), GetSchema(), 239);

        PgDefinition definition = builder.ToDefinition();
        PgTable root = definition.Tables.GetEntry("root");
        PgTable child = definition.Tables.GetEntry("child");
        Assert.IsType<ColumnOption.Nullability.NotNull>(child.Columns[0].Nullability);
        Assert.IsType<ColumnOption.Nullability.Null>(child.Columns[1].Nullability);
        Assert.NotEqual(root.Columns[1].Default, child.Columns[1].Default);
        Assert.Equal("util.child_value()", Assert.IsType<ColumnOption.ColumnDefault.DefaultExpression>(child.Columns[1].Default).Expression.ToSql());
        Assert.Equal("heap", child.AccessMethod?.Name);
        PgTableConstraint.Exclusion exclusion = Assert.Single(child.Exclusions.Values);
        Assert.IsType<PgKeyPart.Column>(Assert.Single(exclusion.Elements).Key);
        Assert.Null(exclusion.Predicate);
        Assert.Null(exclusion.NormalizedPredicate);
    }

    [Theory]
    [InlineData("CONSTRAINT shared FOREIGN KEY (id) REFERENCES lookup (id)", "CONSTRAINT shared CHECK (id > 0)")]
    [InlineData("CONSTRAINT shared FOREIGN KEY (id) REFERENCES lookup (id)", "CONSTRAINT shared FOREIGN KEY (id) REFERENCES lookup (id)")]
    [InlineData("CONSTRAINT shared CHECK (id > 0)", "CONSTRAINT shared UNIQUE (id)")]
    public void Partitions_RejectInheritedConstraintNameCollisions(string inherited, string local)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE lookup (id INT, CONSTRAINT lookup_pk PRIMARY KEY (id));
            CREATE TABLE root (id INT, {inherited}) PARTITION BY LIST (id);
            CREATE TABLE child PARTITION OF root ({local}) FOR VALUES IN (1)
            """), GetSchema(), 240);

        var error = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(builder.ToDefinition);
        Assert.Equal(240, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void Partitions_RejectOrdinaryDefaultsOnInheritedIdentityColumns()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE root (id INT GENERATED ALWAYS AS IDENTITY) PARTITION BY LIST (id);
            CREATE TABLE child PARTITION OF root (id DEFAULT 1) FOR VALUES IN (1)
            """), GetSchema(), 241);

        var error = Assert.Throws<SqlSyntaxException.MutuallyExclusive>(builder.ToDefinition);
        Assert.Equal(241, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TypeConstruction_RejectMissingBaseTypeSupportFunctionsOnSuppliedAsts(bool input)
    {
        var statement = Assert.IsType<CreateType.PgBase>(ParseStatement(
            "CREATE TYPE scalar (INPUT = read_scalar, OUTPUT = write_scalar)"));
        statement = statement with
        {
            Options = statement.Options.Filter(option => input
                ? option is not PgStatementBaseTypeOption.Input
                : option is not PgStatementBaseTypeOption.Output)
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 242);

        var error = Assert.Throws<DefinitionException>(builder.ToDefinition);
        Assert.Equal(242, error.ObjectSourceRef?.SourceId);
        Assert.Contains(input ? "INPUT" : "OUTPUT", error.Message);
    }

    [Fact]
    public void TypeConstruction_RejectDuplicateBaseTypeOptionsOnSuppliedAsts()
    {
        var statement = Assert.IsType<CreateType.PgBase>(ParseStatement(
            "CREATE TYPE scalar (INPUT = read_scalar, OUTPUT = write_scalar)"));
        statement = statement with { Options = [.. statement.Options, statement.Options[0]] };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 243);

        var error = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(builder.ToDefinition);
        Assert.Equal(243, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void TypeConstruction_RejectMultirangeNamesThatCollideWithBuiltInTypes()
    {
        var builder = CreateBuilder();
        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(() =>
        {
            builder.ProcessStatements(ParseStatements(
                "CREATE TYPE span AS RANGE (SUBTYPE = INT, MULTIRANGE_TYPE_NAME = pg_catalog.int4)"), GetSchema(), 244);
            builder.ToDefinition();
        });
        Assert.Equal(244, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Partitions_RejectTypedColumnOverridesAndDefaultConstraintOptionsOnSuppliedAsts(bool defaultOptions)
    {
        var child = Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE child PARTITION OF root (id DEFAULT 1) FOR VALUES IN (1)"));
        StatementColumn column = defaultOptions
            ? new StatementColumn.PgPartitionOverride(new Identifier("id"),
                [new StatementColumnOption.Default.DefaultValue(new Value.Number("1", false)) { PgOptions = [] }])
            : new StatementColumn.Typed(new Identifier("id"), new DataType.Int(), []);
        child = child with { Columns = [column] };
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("CREATE TABLE root (id INT) PARTITION BY LIST (id)"), GetSchema(), 245);
        builder.ProcessStatements([child], GetSchema(), 246);

        if (defaultOptions)
        {
            var error = Assert.Throws<DefinitionException>(builder.ToDefinition);
            Assert.Equal(246, error.ObjectSourceRef?.SourceId);
        }
        else
        {
            var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
            Assert.Equal(246, error.ObjectSourceRef?.SourceId);
        }
    }

    [Fact]
    public void Partitions_RejectOverqualifiedParentReferencesWithDeclarationSources()
    {
        var child = Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE child PARTITION OF root FOR VALUES IN (1)"));
        child = child with
        {
            PgOptions = child.PgOptions! with
            {
                PartitionOf = child.PgOptions.PartitionOf! with
                {
                    Parent = new ObjectName([new Identifier("extra"), new Identifier("catalog"), new Identifier("public"), new Identifier("root")])
                }
            }
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([child], GetSchema(), 247);
        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Equal(247, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void TypeConstruction_CustomTypeReferencesIncludeConstraintFunctions()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TYPE mood AS ENUM ('happy');
            CREATE DOMAIN checked_mood AS mood CONSTRAINT ck CHECK (util.valid_mood(VALUE))
            """), GetSchema(), 248);
        PgCustomType domain = builder.ToDefinition().CustomTypes.GetEntry("checked_mood", nameScope: PgNameScopes.Type);
        ItemRef[] references = [.. domain.GetReferencedItems(new ReferencedItemsManager { Filters = ObjectNameFilters.All })];

        Assert.Contains(references, reference => reference is ItemRef.ObjectNameRef { Name: var name } && name.Values[^1].Name == "valid_mood");
    }

    [Fact]
    public void Partitions_RejectEmptyKeysOnSuppliedAsts()
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE root (id INT) PARTITION BY LIST (id)"));
        statement = statement with
        {
            PgOptions = statement.PgOptions! with { PartitionBy = statement.PgOptions.PartitionBy! with { Keys = [] } }
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 249);

        var error = Assert.Throws<SqlSyntaxException.InvalidPartitionDefinition>(builder.ToDefinition);
        Assert.Equal(249, error.ObjectSourceRef?.SourceId);
    }

    [Fact]
    public void ColumnReconstruction_OmittedStorageAndNullabilityReapplyEngineDefaults()
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT)"));
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 250);
        PgTable table = Assert.Single(builder.ToDefinition().Tables.Values);
        PgColumn column = Assert.Single(table.Columns) with { Storage = null, Nullability = null };
        StatementColumn.Typed reconstructed = column.ToStatementColumn();
        Assert.DoesNotContain(reconstructed.Options, option => option is StatementColumnOption.PgStorage or StatementColumnOption.Nullability);

        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements([statement with { Columns = [reconstructed] }], GetSchema(), 251);
        Assert.Equal(table, Assert.Single(rebuilt.ToDefinition().Tables.Values));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Partitions_LocalGenerationUsesTheConfiguredModeWhenOmitted(bool stored)
    {
        var config = PgTestConfig.GetTestConfig();
        GenerationMode mode = stored ? GenerationMode.Stored : GenerationMode.Virtual;
        config = config with { AttributeDefaults = config.AttributeDefaults with { GeneratedColumnMode = mode } };
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE root (id INT, computed INT GENERATED ALWAYS AS (id + 1) {mode})
                PARTITION BY LIST (id);
            CREATE TABLE child PARTITION OF root (computed GENERATED ALWAYS AS (id + 2)) FOR VALUES IN (1)
            """), GetSchema(), 252);

        PgDefinition definition = builder.ToDefinition();
        PgColumn parent = definition.Tables.GetEntry("root").Columns[1];
        PgColumn child = definition.Tables.GetEntry("child").Columns[1];
        Assert.Equal(mode, child.Generated?.Mode);
        Assert.NotEqual(parent.Generated, child.Generated);
    }

    private const string OwnerPolicyObjects = """
        CREATE TABLE items (id INT);
        CREATE VIEW v AS SELECT 1 AS id;
        CREATE MATERIALIZED VIEW mv AS SELECT 1 AS id;
        CREATE SEQUENCE seq;
        CREATE TYPE mood AS ENUM ('ok');
        CREATE DOMAIN amount AS INT;
        CREATE COLLATION german (LOCALE = 'de_DE');
        CREATE FUNCTION f() RETURNS INT RETURN 0;
        CREATE PROCEDURE p() LANGUAGE sql AS 'opaque'
        """;

    private static PgTable BuildExpressionTable(string expression)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE TABLE items (
                id INT,
                value NUMERIC DEFAULT ({expression}),
                calculated NUMERIC GENERATED ALWAYS AS ({expression}) STORED,
                CONSTRAINT ck CHECK (({expression}) > 0),
                CONSTRAINT ex EXCLUDE USING gist (({expression}) WITH =)
                    WHERE (({expression}) > 0));
            CREATE INDEX ix ON items (({expression})) WHERE ({expression}) > 0
            """), GetSchema(), 99);
        return Assert.Single(builder.ToDefinition().Tables.Values);
    }

    [Fact]
    public void Views_BindForwardReferencesThroughTheSearchPathAndRespectOutputNames()
    {
        var config = PgTestConfig.GetTestConfig([new("preferred"), new("public")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE VIEW consumer AS SELECT Label FROM summary;
            CREATE VIEW summary (label) AS SELECT ID + 1 FROM Things;
            CREATE TABLE public.things (other INT);
            CREATE TABLE preferred.things (id INT)
            """), GetSchema(), 251);

        var views = builder.ToDefinition().Views;
        var summary = views.GetEntry("summary");
        Assert.Equal("label", Assert.Single(summary.OutputColumns).Name);
        Assert.Contains("\"preferred\".\"things\"", summary.NormalizedBody!.ToSql());
        Assert.Contains("\"public\".\"summary\"", views.GetEntry("consumer").NormalizedBody!.ToSql());
        Assert.Contains("FROM Things", summary.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).ToSql());
    }

    [Fact]
    public void Views_CompareCanonicalQueriesAndOptionsWithoutChangingEmission()
    {
        var first = CreateBuilder();
        first.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE VIEW visible (output) WITH (security_invoker, check_option = 'local')
                AS SELECT id AS internal_name FROM items ORDER BY internal_name
            """), GetSchema(), 252);

        var second = CreateBuilder();
        second.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE VIEW visible WITH (security_invoker = TRUE)
                AS SELECT items.id AS output FROM public.items ORDER BY output WITH LOCAL CHECK OPTION
            """), GetSchema(), 253);

        PgView left = first.ToDefinition().Views.GetEntry("visible");
        PgView right = second.ToDefinition().Views.GetEntry("visible");
        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.Equal(ViewCheckOptionScope.Local, left.CheckOption);
        Assert.Contains("ORDER BY internal_name", left.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).ToSql());
        Assert.IsType<ViewCheckOption.Specified>(right.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).ViewCheckOption);
    }

    [Theory]
    [InlineData("'tRu'", "'of'")]
    [InlineData("1", "0")]
    public void Views_ResolvePostgresBooleanOptions(string enabled, string disabled)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE VIEW visible WITH (security_barrier = {enabled}, security_invoker = {disabled}, check_option = 'cascaded')
                AS SELECT id FROM items;
            CREATE TABLE items (id INT);
            """), GetSchema(), 253);

        PgView view = builder.ToDefinition().Views.GetEntry("visible");
        Assert.True(view.SecurityBarrier);
        Assert.False(view.SecurityInvoker);
        Assert.Equal(ViewCheckOptionScope.Cascaded, view.CheckOption);
    }

    [Theory]
    [InlineData("SELECT 0 AS unused, 1 AS id ORDER BY id", "2")]
    [InlineData("(SELECT 0 AS unused, 1 AS id LIMIT 1) ORDER BY id", "2")]
    [InlineData("SELECT 1 AS id FROM items ORDER BY other_id", "\"other_id\"")]
    [InlineData("VALUES (2), (1) ORDER BY 1", "1")]
    public void QueryOrderBy_UsesOrdinalsOnlyForMatchingOutputNames(string sql, string expected)
    {
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgExpressionNormalizer(config, new PgComponentNormalizer(config));
        var statement = Assert.IsType<Select>(ParseStatement(sql));

        Select normalized = normalizer.NormalizeSelect(statement);

        Assert.Equal(expected, Assert.Single(normalized.OrderBy!).Expression.ToSql());
    }

    [Fact]
    public void Views_ExposeDeclaredValuesColumnsToConsumers()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE VIEW consumer AS SELECT id FROM visible;
            CREATE VIEW visible (id) AS VALUES (1), (2);
            """), GetSchema(), 253);

        var views = builder.ToDefinition().Views;
        Assert.Equal("id", Assert.Single(views.GetEntry("visible").OutputColumns).Name);
        Assert.Contains("""FROM "public"."visible" """.TrimEnd(), views.GetEntry("consumer").NormalizedBody!.ToSql());
    }

    [Fact]
    public void Views_UseLeftmostOutputNamesAcrossMixedSetOperands()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE VIEW visible (first) AS SELECT 1, 2 AS second UNION ALL VALUES (3, 4);
            CREATE VIEW consumer AS SELECT first, second FROM visible;
            """), GetSchema(), 253);

        var views = builder.ToDefinition().Views;
        Assert.Equal(["first", "second"], views.GetEntry("visible").OutputColumns.Select(column => column.Name));
        Assert.Equal(["first", "second"], views.GetEntry("consumer").OutputColumns.Select(column => column.Name));
    }

    [Fact]
    public void Views_PreserveNestedQueriesAndResolveImplicitCascadedCheckOption()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE VIEW visible AS (SELECT items.id FROM items) WITH CHECK OPTION;
            CREATE TABLE items (id INT);
            """), GetSchema(), 254);

        PgView view = builder.ToDefinition().Views.GetEntry("visible");
        Assert.Equal(ViewCheckOptionScope.Cascaded, view.CheckOption);
        Assert.Equal("id", Assert.Single(view.OutputColumns).Name);
        Assert.Contains("""FROM "public"."items" """.TrimEnd(), view.NormalizedBody!.ToSql());
        Assert.IsType<ViewCheckOption.Unspecified>(view.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).ViewCheckOption);

        var context = new ReferencedItemsManager { Filters = ObjectNameFilters.All };
        var relation = Assert.Single(view.GetReferencedItems(context).OfType<ItemRef.ObjectNameRef>());
        Assert.Equal("items", Assert.Single(relation.Name.Values).Name);
        Assert.Null(context.CurrentContext);
    }

    [Theory]
    [InlineData("security_barrier = 'o'", typeof(DefinitionException.ViewInvalidOptionValue))]
    [InlineData("check_option = 'invalid'", typeof(DefinitionException.ViewInvalidOptionValue))]
    [InlineData("security_barrier = 2", typeof(DefinitionException.ViewInvalidOptionValue))]
    [InlineData("unknown_option = TRUE", typeof(SqlSyntaxException.UnsupportedDialectClause))]
    [InlineData("custom.security_barrier = TRUE", typeof(SqlSyntaxException.UnsupportedDialectClause))]
    public void Views_RejectInvalidOptionsAtTheirSource(string option, Type errorType)
    {
        var builder = CreateBuilder();
        var statement = Assert.IsType<CreateView>(ParseStatement($"CREATE VIEW visible WITH ({option}) AS SELECT 1 AS id"));
        builder.ProcessStatements([statement], GetSchema(), 254);

        var error = Assert.ThrowsAny<SourcedException>(builder.ToDefinition);
        Assert.IsType(errorType, error);
        var optionSpan = SourceRef.FromIdentifiers(Assert.Single(statement.PgOptions!).Name.Values);
        Assert.NotNull(optionSpan);
        Assert.Equal(new SourceRef(254, optionSpan.Value.Start, optionSpan.Value.End), error.ObjectSourceRef);
    }

    [Fact]
    public void Views_RejectInvalidBooleanOptionWithoutAnOptionSource()
    {
        var statement = Assert.IsType<CreateView>(ParseStatement("CREATE VIEW visible AS SELECT 1 AS id"));
        statement = statement with { PgOptions = [new(new ObjectName([new Identifier("security_invoker")]), new Value.Null())] };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 254);

        var error = Assert.Throws<DefinitionException.ViewInvalidOptionValue>(builder.ToDefinition);
        Assert.Equal(new SourceRef(254, statement.Meta.Start!.Value, statement.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Fact]
    public void Views_RejectWildcardWrappedInASuppliedSelection()
    {
        var statement = Assert.IsType<CreateView>(ParseStatement("CREATE VIEW visible AS SELECT 1 AS id"));
        var body = Assert.IsType<SelectBody.SimpleSelectQuery>(statement.Body.Body);
        body = body with { Query = body.Query with { Selections = [new SimpleSelectItem.ExpressionWithAlias(new Wildcard(), new Identifier("id"))] } };
        statement = statement with { Body = statement.Body with { Body = body } };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 254);

        var error = Assert.Throws<DefinitionException.ViewSelectWildcard>(builder.ToDefinition);
        Assert.Equal(new SourceRef(254, statement.Meta.Start!.Value, statement.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("algorithm")]
    [InlineData("definer")]
    [InlineData("security")]
    [InlineData("if-not-exists")]
    [InlineData("sql-server-options")]
    [InlineData("recursive-without-columns")]
    [InlineData("recursive-check-option")]
    public void Views_RejectForeignOrIncompatibleOptionsOnSuppliedAsts(string option)
    {
        var statement = Assert.IsType<CreateView>(ParseStatement("CREATE VIEW visible (id) AS SELECT 1"));
        statement = option switch
        {
            "algorithm" => statement with { ViewAlgorithm = ViewAlgorithm.Merge },
            "definer" => statement with { Definer = new Definer(new Account.CurrentUser()) },
            "security" => statement with { SecurityContext = SecurityContext.Invoker },
            "if-not-exists" => statement with { IfNotExists = true },
            "sql-server-options" => statement with { MsOptions = new MsViewWithOptions() },
            "recursive-without-columns" => statement with { Recursive = true, Columns = null },
            "recursive-check-option" => statement with { Recursive = true, ViewCheckOption = new ViewCheckOption.Unspecified() },
            _ => throw new ArgumentOutOfRangeException(nameof(option))
        };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 254);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Equal(new SourceRef(254, statement.Meta.Start!.Value, statement.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Views_RejectSelectIntoInSuppliedQueries(bool materialized, bool nested)
    {
        var query = Assert.IsType<Select>(ParseStatement("SELECT 1 AS id INTO destination"));
        if (nested)
        {
            query = new Select(new SelectBody.Nested(query));
        }
        Statement statement = materialized
            ? Assert.IsType<CreateMaterializedView>(ParseStatement("CREATE MATERIALIZED VIEW v AS SELECT 1 AS id")) with { Body = query }
            : Assert.IsType<CreateView>(ParseStatement("CREATE VIEW v AS SELECT 1 AS id")) with { Body = query };
        var builder = CreateBuilder();
        builder.ProcessStatements([statement], GetSchema(), 254);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(builder.ToDefinition);
        Assert.Equal(new SourceRef(254, statement.Meta.Start!.Value, statement.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Fact]
    public void Views_PreserveRecursiveColumnsAndBindSelfReferences()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE RECURSIVE VIEW walk (step) AS SELECT 1 UNION ALL SELECT STEP + 1 FROM walk WHERE step < 3
            """), GetSchema(), 254);
        PgView view = builder.ToDefinition().Views.GetEntry("walk");

        Assert.True(view.Recursive);
        Assert.Equal("step", Assert.Single(view.OutputColumns).Name);
        Assert.Contains("\"walk\".\"step\"", view.NormalizedBody!.ToSql());
        Assert.Contains("RECURSIVE VIEW", view.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql());
        Assert.Equal("step", Assert.Single(view.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).Columns!).Name);
    }

    [Fact]
    public void Views_ResolveCtesBeforeRelationsAndNormalizeDistinctOn()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE seed (different INT);
            CREATE VIEW visible AS WITH seed AS (SELECT 1 AS id)
                SELECT DISTINCT ON (seed.id) ID FROM seed
                WHERE EXISTS (SELECT * FROM seed)
            """), GetSchema(), 256);

        var body = builder.ToDefinition().Views.GetEntry("visible").NormalizedBody!.ToSql();
        Assert.Contains("""DISTINCT ON ("seed"."id")""", body);
        Assert.Contains("""FROM "seed" WHERE EXISTS""", body);
    }

    [Theory]
    [InlineData("CREATE VIEW v (id) AS SELECT * FROM items", typeof(DefinitionException.ViewSelectWildcard))]
    [InlineData("CREATE VIEW v AS SELECT items.* FROM items", typeof(DefinitionException.ViewSelectWildcard))]
    [InlineData("CREATE VIEW v AS SELECT id + 1 FROM items", typeof(DefinitionException.ViewSelectWithoutAlias))]
    [InlineData("CREATE VIEW v AS SELECT id, id AS ID FROM items", typeof(DefinitionException.ViewNonUniqueSelectionName))]
    [InlineData("CREATE VIEW v (first, second) AS SELECT id FROM items", typeof(DefinitionException.ViewOutputColumnCount))]
    [InlineData("CREATE VIEW v AS SELECT id FROM items UNION ALL SELECT 1, 2", typeof(DefinitionException.ViewQueryColumnCount))]
    [InlineData("CREATE VIEW v AS SELECT nope FROM items", typeof(SqlSyntaxException.SelectIdentifierNotFound))]
    [InlineData("CREATE VIEW v AS SELECT id FROM missing", typeof(SqlSyntaxException.SelectSourceNotFound))]
    [InlineData("CREATE VIEW v (id) AS VALUES (1), (2, 3)", typeof(DefinitionException.ViewQueryColumnCount))]
    public void Views_RejectUnstableOutputAndUnresolvedReferencesWithSources(string sql, Type errorType)
    {
        var builder = CreateBuilder();
        var statements = ParseStatements("CREATE TABLE items (id INT); " + sql);
        var view = Assert.IsType<CreateView>(statements.Last());
        builder.ProcessStatements(statements, GetSchema(), 255);

        var error = Assert.IsType<SourcedException>(Assert.Throws(errorType, () => builder.ToDefinition()), exactMatch: false);
        Assert.Equal(255, error.ObjectSourceRef?.SourceId);
        var source = Assert.IsType<SourceRef>(error.ObjectSourceRef);
        Assert.InRange(source.Start, view.Meta.Start!.Value, view.Meta.End!.Value);
    }

    [Theory]
    [InlineData("CREATE TEMP VIEW visible AS SELECT 1 AS id")]
    [InlineData("CREATE TEMPORARY RECURSIVE VIEW visible (id) AS SELECT 1 UNION ALL SELECT id FROM visible")]
    public void Views_RejectTemporaryDeclarationsBeforeRegisteringNames(string sql)
    {
        var builder = CreateBuilder();
        var error = Assert.Throws<DefinitionException.TempView>(() => builder.ProcessStatements(ParseStatements(sql), GetSchema(), 257));
        Assert.Equal(257, error.ObjectSourceRef?.SourceId);

        builder.ProcessStatements(ParseStatements("CREATE VIEW visible AS SELECT 1 AS id"), GetSchema(), 258);
        Assert.Single(builder.ToDefinition().Views);
    }

    [Fact]
    public void Views_LookupPreservesQuotedPostgresNames()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE "Items" ("ID" INT, id INT);
            CREATE VIEW visible AS SELECT t."ID", T.ID FROM "Items" AS t
            """), GetSchema(), 259);

        var view = builder.ToDefinition().Views.GetEntry("visible");
        Assert.Equal(["ID", "id"], view.OutputColumns.Select(column => column.Name));
        Assert.Contains("""SELECT "t"."ID" AS "ID", "t"."id" AS "id" """.TrimEnd(), view.NormalizedBody!.ToSql());
    }

    [Fact]
    public void MaterializedViews_BindForwardReferencesBetweenViewsEvenWithoutData()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE VIEW consumer AS SELECT total FROM summary;
            CREATE MATERIALIZED VIEW summary (total) AS SELECT amount + 1 FROM source_view WITH NO DATA;
            CREATE VIEW source_view AS SELECT amount FROM items;
            CREATE TABLE items (amount INT)
            """), GetSchema(), 260);

        var definition = builder.ToDefinition();
        var summary = definition.MaterializedViews.GetEntry("summary");
        Assert.False(summary.WithData);
        Assert.Equal("total", Assert.Single(summary.OutputColumns).Name);
        Assert.Contains("\"public\".\"source_view\"", summary.NormalizedBody!.ToSql());
        Assert.Contains("\"public\".\"summary\"", definition.Views.GetEntry("consumer").NormalizedBody!.ToSql());
        CreateMaterializedView statement = summary.ToCreateStatement(includeSchema: true, PgTestConfig.GetDifferFormatManager());
        Assert.Equal("total", Assert.Single(statement.Columns!).Name);
        Assert.Contains("SELECT amount + 1 FROM source_view WITH NO DATA", statement.ToSql());
    }

    [Fact]
    public void MaterializedViews_RoundTripStandaloneIndexesOnOutputColumns()
    {
        var config = PgTestConfig.GetTestConfig(searchPath: [new Identifier("public"), new Identifier("app")]);
        var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
        builder.ProcessStatements(ParseStatements("""
            CREATE UNIQUE INDEX ux ON summary ("Total") INCLUDE (label) NULLS NOT DISTINCT;
            CREATE INDEX ix ON summary (lower(label)) WHERE "Total" > 0;
            COMMENT ON INDEX ix IS 'summary label index';
            CREATE TABLE app.summary ("Total" INT, label TEXT);
            CREATE MATERIALIZED VIEW summary ("Total", label) AS SELECT amount, title FROM items WITH NO DATA;
            CREATE TABLE items (amount INT, title TEXT);
            """), GetSchema(), 0);

        PgDefinition definition = builder.ToDefinition();
        PgMaterializedView view = definition.MaterializedViews.GetEntry("summary");
        Assert.Empty(definition.Tables.GetEntry("summary", "app").Indexes);
        PgIndexDefinition unique = Assert.Single(view.Indexes.Values, index => index.Definition.Unique).Definition;
        Assert.True(unique.NullsNotDistinct);
        Assert.Equal("Total", Assert.IsType<PgKeyPart.Column>(Assert.Single(unique.Columns)).Name.Name);
        Assert.Equal("label", Assert.Single(unique.IncludedColumns!.Columns).Name);
        var comment = Assert.Single(definition.Comments);
        Assert.Equal("summary label index", comment.Value);
        Assert.Equal("""COMMENT ON INDEX "public"."ix" IS 'summary label index'""",
            new CommentOn(comment.Key.ToStatementTarget(), new Value.SingleQuotedString(comment.Value)).ToSql());

        string createView = view.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql();
        string[] createIndexes = [.. view.ToCreateIndexStatements(true, PgTestConfig.GetDifferFormatManager()).Select(statement => statement.ToSql())];
        var rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements($"CREATE TABLE items (amount INT, title TEXT); {createView}"), GetSchema(), 1);
        Assert.NotEqual(view, rebuilt.ToDefinition().MaterializedViews.GetEntry("summary"));

        rebuilt = CreateBuilder();
        rebuilt.ProcessStatements(ParseStatements(string.Join("; ", new[] { $"CREATE TABLE items (amount INT, title TEXT); {createView}" }
            .Concat(createIndexes))), GetSchema(), 2);
        PgMaterializedView roundTripped = rebuilt.ToDefinition().MaterializedViews.GetEntry("summary");
        Assert.Equal(view, roundTripped);
        Assert.Equal(view.GetHashCode(), roundTripped.GetHashCode());
    }

    [Fact]
    public void MaterializedViews_ReferenceQuerySourcesAndIndexFunctions()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE MATERIALIZED VIEW summary AS SELECT id FROM items;
            CREATE INDEX ix ON summary (util.index_key(id)) WHERE util.index_filter(id);
            """), GetSchema(), 0);
        PgMaterializedView view = builder.ToDefinition().MaterializedViews.GetEntry("summary");
        var context = new ReferencedItemsManager { Filters = ObjectNameFilters.All };

        string[] references = [.. view.GetReferencedItems(context).OfType<ItemRef.ObjectNameRef>()
            .Select(reference => reference.Name.ToSql().Replace("\"", "", StringComparison.Ordinal))];

        Assert.Equal(["items", "public.summary", "util.index_key", "util.index_filter"], references);
        Assert.Null(context.CurrentContext);
    }

    [Fact]
    public void MaterializedViews_HashTheRawBodyWhenNoNormalizedBodyIsAvailable()
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE TABLE items (id INT);
            CREATE MATERIALIZED VIEW summary AS SELECT id FROM items;
            """), GetSchema(), 0);
        PgMaterializedView view = builder.ToDefinition().MaterializedViews.GetEntry("summary");

        PgMaterializedView unnormalized = view with { Body = view.NormalizedBody ?? view.Body, NormalizedBody = null };

        Assert.Equal(view, unnormalized);
        Assert.Equal(view.GetHashCode(), unnormalized.GetHashCode());
    }

    [Theory]
    [InlineData("(total)", typeof(SqlSyntaxException.IndexColumnNotFound))]
    [InlineData("""("Total") INCLUDE (amount)""", typeof(SqlSyntaxException.IndexColumnNotFound))]
    [InlineData("(abs(amount))", typeof(SqlSyntaxException.SelectIdentifierNotFound))]
    [InlineData("""("Total") WHERE amount > 0""", typeof(SqlSyntaxException.SelectIdentifierNotFound))]
    public void MaterializedViews_RejectIndexesThatReferenceMissingOutputColumns(string indexClause, Type errorType)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements("""
            CREATE MATERIALIZED VIEW summary ("Total") AS SELECT amount FROM items;
            CREATE TABLE items (amount INT);
            """), GetSchema(), 0);
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement($"CREATE INDEX ix ON summary {indexClause}"));
        builder.ProcessStatements([index], GetSchema(), 1);

        var error = Assert.ThrowsAny<SqlSyntaxException>(builder.ToDefinition);
        Assert.IsType(errorType, error);
        Assert.Equal(new SourceRef(1, index.Meta.Start!.Value, index.Meta.End!.Value), error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("CREATE SEQUENCE ix")]
    [InlineData("CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY (SEQUENCE NAME ix))")]
    public void MaterializedViews_IndexNamesShareTheRelationNamespace(string conflictingRelation)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"""
            CREATE INDEX ix ON summary (id);
            CREATE MATERIALIZED VIEW summary AS SELECT 1 AS id;
            {conflictingRelation}
            """), GetSchema(), 1);

        Assert.Throws<SqlSyntaxException.DuplicateObject>(builder.ToDefinition);
    }

    [Theory]
    [InlineData(null, "catalog_space")]
    [InlineData("session_space", "session_space")]
    public void MaterializedViews_CompareImplicitDefaultsAndUnorderedStorageParameters(string? sessionTablespace, string expectedTablespace)
    {
        var config = PgTestConfig.GetTestConfig();
        config = config with
        {
            ServerDefaults = config.ServerDefaults with
            {
                TableAccessMethod = new Identifier("custom_am"),
                CatalogTablespace = new Identifier("catalog_space"),
                Tablespace = sessionTablespace == null ? null : new Identifier(sessionTablespace)
            }
        };
        PgMaterializedView implicitDefaults = Build("""
            CREATE MATERIALIZED VIEW summary (id) WITH (fillfactor = 80, autovacuum_enabled) AS SELECT 1
            """);
        PgMaterializedView explicitDefaults = Build($"""
            CREATE MATERIALIZED VIEW summary USING custom_am WITH (autovacuum_enabled = TRUE, FILLFACTOR = 80)
                TABLESPACE {expectedTablespace} AS SELECT 1 AS id WITH DATA
            """);
        PgMaterializedView unpopulated = Build("""
            CREATE MATERIALIZED VIEW summary (id) WITH (fillfactor = 80, autovacuum_enabled) AS SELECT 1 WITH NO DATA
            """);

        Assert.Equal(explicitDefaults, implicitDefaults);
        Assert.Equal(explicitDefaults.GetHashCode(), implicitDefaults.GetHashCode());
        Assert.NotEqual(implicitDefaults, unpopulated);
        Assert.Equal("custom_am", implicitDefaults.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).AccessMethod!.Name);
        Assert.Equal(expectedTablespace, implicitDefaults.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).Tablespace!.Name);
        Assert.True(implicitDefaults.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).WithData);

        PgMaterializedView Build(string sql)
        {
            var builder = new PgDefinitionBuilder(config, new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance);
            builder.ProcessStatements(ParseStatements(sql), GetSchema(), 261);
            return builder.ToDefinition().MaterializedViews.GetEntry("summary");
        }
    }

    [Theory]
    [InlineData("AS SELECT * FROM items", typeof(DefinitionException.ViewSelectWildcard))]
    [InlineData("AS SELECT id + 1 FROM items", typeof(DefinitionException.ViewSelectWithoutAlias))]
    [InlineData("(a, A) AS SELECT 1, 2", typeof(DefinitionException.ViewNonUniqueSelectionName))]
    [InlineData("WITH (fillfactor = 80, FILLFACTOR = 90) AS SELECT id FROM items", typeof(SqlSyntaxException.SpecifiedMoreThanOnce))]
    public void MaterializedViews_RejectUnstableOutputAndDuplicateStorageParameters(string suffix, Type errorType)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements($"CREATE TABLE items (id INT); CREATE MATERIALIZED VIEW summary {suffix}"), GetSchema(), 262);

        var error = Assert.IsType<SourcedException>(Assert.Throws(errorType, () => builder.ToDefinition()), exactMatch: false);
        Assert.Equal(262, error.ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData("CREATE VIEW summary AS SELECT 1 AS id")]
    [InlineData("CREATE TABLE summary (id INT)")]
    [InlineData("CREATE TYPE summary AS ENUM ('value')")]
    public void MaterializedViews_ShareRelationAndRowTypeNamespaces(string declaration)
    {
        var builder = CreateBuilder();
        builder.ProcessStatements(ParseStatements(declaration), GetSchema(), 263);
        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(() => builder.ProcessStatements(
            ParseStatements("CREATE MATERIALIZED VIEW summary AS SELECT 1 AS id"), GetSchema(), 264));

        Assert.Equal(264, error.ObjectSourceRef?.SourceId);
    }


    private static DataType? GetNestedDeclarationType(Statement statement)
    {
        var block = Assert.IsType<BeginEnd>(statement);
        return Assert.IsType<SubVariableDeclaration>(Assert.Single(block.PgOptions!.Declarations!.NonInert())).PgResolvedDataType;
    }

    private static void AddBaseTypeIo(PgDefinitionBuilder builder, string type, string input, string output)
    {
        builder.ProcessStatements(ParseStatements($"""
            CREATE FUNCTION {input}(CSTRING) RETURNS {type} LANGUAGE C AS 'opaque';
            CREATE FUNCTION {output}({type}) RETURNS CSTRING LANGUAGE C AS 'opaque'
            """), GetSchema(), 0);
    }

    private static void AddSupportFunctions(PgDefinitionBuilder builder, PgDefinition definition)
    {
        builder.ProcessStatements(ParseStatements(string.Join("; ",
            definition.Functions.Values.Select(function => function.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager()).ToSql()))), GetSchema(), 0);
    }

}
