using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Core.Tests.ParserTests;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgTableBuilderTests : ParserTestsBase<PgLexer, PgParser>
{
    [Fact]
    public void ApplyCreateTable_NormalizesColumnsAndRetainsPendingTypes()
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (Id INT, \"Mood\" app.mood DEFAULT 'happy')"));
        var builder = CreateBuilder();

        builder.ApplyCreateTable(statement);

        Assert.Equal(2, builder.Columns.Count);
        Assert.Equal("Mood", builder.Columns[1].Name.Name);
        Assert.IsType<DataTypeReference.Named>(builder.Columns[1].DataType);
        Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(builder.Columns[1].Default);
        Assert.Equal("id", builder.Columns[0].Name.Name);
        Assert.Same(builder.ToPseudoTable().Identifier, builder.Columns[0].Name.Table);
        Assert.False(builder.Columns[1].NotNull);
        PseudoTable pseudoTable = builder.ToPseudoTable();
        Assert.Equal(new[] { "id", "Mood" }, pseudoTable.SelectableItems);
        Assert.Equal(PseudoTableType.Table, pseudoTable.Type);
        Assert.Throws<NotImplementedException>(builder.ToTable);
    }

    [Theory]
    [InlineData("Id INT, id INT")]
    [InlineData("Id INT, \"id\" INT")]
    public void ApplyCreateTable_RejectsDuplicateColumns(string columns)
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items ({columns})"));
        var builder = CreateBuilder();

        Assert.Throws<SqlSyntaxException.DuplicateColumn>(() => builder.ApplyCreateTable(statement));
    }

    [Fact]
    public void ApplyCreateTable_PreservesDistinctQuotedColumnNames()
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (Id INT, \"Id\" INT)"));
        var builder = CreateBuilder();

        builder.ApplyCreateTable(statement);

        Assert.Equal(new[] { "id", "Id" }, builder.ToPseudoTable().SelectableItems);
    }

    [Fact]
    public void ApplyCreateTable_RejectsUnimplementedConstraints()
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT, PRIMARY KEY (id))"));
        var primaryKey = Assert.IsType<StatementTableConstraint.PrimaryKey>(Assert.Single(statement.Constraints));
        statement = statement with { Constraints = [new StatementTableConstraint.Standard(primaryKey.Columns, new Identifier("ix"))] };
        var builder = CreateBuilder();

        Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.ApplyCreateTable(statement));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddIndexOrConstraint_RejectsUsingIndexWithSource(bool primaryKey)
    {
        var builder = CreateBuilder();
        var source = new SourceRef(7, 0, 10);
        var constraint = new StatementTableConstraint.PgUsingIndex(new Identifier("items_idx"), primaryKey);

        var exception = Assert.Throws<DefinitionException>(() => builder.AddIndexOrConstraint(constraint, source));

        Assert.Equal(source, exception.ObjectSourceRef);
        Assert.Contains(nameof(CreateTable), exception.Message);
    }

    [Fact]
    public void AddIndexOrConstraint_RequiresExclusionNameWithSource()
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT, EXCLUDE (id WITH =))"));
        var builder = CreateBuilder();
        var source = new SourceRef(7, 0, 10);

        var exception = Assert.Throws<DefinitionException.TableConstraintNameRequired>(() => builder.AddIndexOrConstraint(Assert.Single(statement.Constraints), source));

        Assert.Equal(source, exception.ObjectSourceRef);
        Assert.Contains("EXCLUDE", exception.Message);
    }

    [Fact]
    public void ApplyCreateTable_RejectsUnimplementedOptions()
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT)"));
        statement = statement with { TableOptions = [new TestTableOption()] };
        var builder = CreateBuilder();

        Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.ApplyCreateTable(statement));
    }

    [Fact]
    public void ToTable_ResolvesColumnsAndPreservesDefaultsAndNullability()
    {
        ObjectIdentifier tableName = ObjectIdentifier.FromStrings("catalog", "public", "items");
        ObjectIdentifier typeName = ObjectIdentifier.FromStrings("catalog", "public", "label");
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgComponentNormalizer(config);
        var manager = new PgTypeResolutionManager(config, new Dictionary<ObjectHandle, ObjectIdentifier>
        {
            [new ObjectHandle("catalog", "public", "items", PgNameScopes.Type)] = normalizer.NormalizeObjectIdentifier(tableName),
            [new ObjectHandle("catalog", "public", "label", PgNameScopes.Type)] = normalizer.NormalizeObjectIdentifier(typeName)
        }, [], [], normalizer, new SourceManager());
        var statement = Assert.IsType<CreateTable>(ParseStatement("""
            CREATE TABLE items (
                Id INT CONSTRAINT Required NOT NULL CONSTRAINT DefaultId DEFAULT 1,
                "Label" label NULL CONSTRAINT "DefaultLabel" DEFAULT 'x',
                plain TEXT,
                nullable TEXT DEFAULT NULL,
                calculated INT DEFAULT (1 + 2))
            """));

        var literal = new Value.Number("7", false);
        statement.Columns.Add(new StatementColumn.Typed(new Identifier("literal"), new DataType.Int(),
        [
            new StatementColumnOption.Default.DefaultExpression(new LiteralValue(literal), new Identifier("LiteralDefault"))
        ]));
        var builder = CreateBuilder();
        builder.ApplyCreateTable(statement);

        var table = builder.ToTable(manager, CreateTypeDefaultsResolver(manager, normalizer));

        Assert.Equal("id", table.Columns[0].Name.Name);
        var nullability = Assert.IsType<ColumnOption.Nullability.NotNull>(table.Columns[0].Nullability);
        Assert.Equal("required", nullability.Name?.Name);
        Assert.IsType<DataType.Int>(table.Columns[0].DataType);
        var defaultId = Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(table.Columns[0].Default);
        Assert.Equal("1", defaultId.Value.ToSql());
        Assert.Equal("defaultid", defaultId.Name?.Name);

        Assert.Equal("Label", table.Columns[1].Name.Name);
        Assert.IsType<ColumnOption.Nullability.Null>(table.Columns[1].Nullability);
        Assert.Equal("label", Assert.IsType<PgDataType.Custom>(table.Columns[1].DataType).Name.Name);
        var defaultLabel = Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(table.Columns[1].Default);
        Assert.Equal("'x'", defaultLabel.Value.ToSql());
        Assert.Equal("DefaultLabel", defaultLabel.Name?.Name);

        Assert.IsType<ColumnOption.Nullability.Null>(table.Columns[2].Nullability);
        Assert.Null(table.Columns[2].Default);

        Assert.Null(table.Columns[3].Default);

        var expressionDefault = Assert.IsType<ColumnOption.ColumnDefault.DefaultExpression>(table.Columns[4].Default);
        Expression parsedExpression = Assert.IsType<StatementColumnOption.Default.DefaultExpression>(
            Assert.Single(Assert.IsType<StatementColumn.Typed>(statement.Columns[4]).Options)).Expression;
        Assert.Equal(parsedExpression, expressionDefault.Expression);
        Assert.Equal(ParseExpression("1 + 2"), expressionDefault.NormalizedExpression);

        var literalDefault = Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(table.Columns[5].Default);
        Assert.Same(literal, literalDefault.Value);
        Assert.Equal("literaldefault", literalDefault.Name?.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToTable_NormalizesLiteralDefaultsThroughInjectedComponentNormalizer(bool asExpression)
    {
        ObjectIdentifier tableName = ObjectIdentifier.FromStrings("catalog", "public", "items");
        var expected = new Value.Number("99", false);
        var normalizer = new DefaultValueNormalizer(expected);
        var config = PgTestConfig.GetTestConfig();
        var manager = new PgTypeResolutionManager(config, new Dictionary<ObjectHandle, ObjectIdentifier>
        {
            [new ObjectHandle("catalog", "public", "items", PgNameScopes.Type)] = normalizer.NormalizeObjectIdentifier(tableName)
        }, [], [], normalizer, new SourceManager());
        var literal = new Value.Number("1", false);
        var constraintName = new Identifier("DefaultName");
        StatementColumnOption.Default option = asExpression
            ? new StatementColumnOption.Default.DefaultExpression(new LiteralValue(literal), constraintName)
            : new StatementColumnOption.Default.DefaultValue(literal, constraintName);
        var builder = CreateBuilder(componentNormalizer: normalizer);
        builder.AddColumn(new StatementColumn.Typed(new Identifier("value"), new DataType.Int(), [option]), null);
        var pendingDefault = Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(Assert.Single(builder.Columns).Default);
        Assert.Same(expected, pendingDefault.Value);
        Assert.Equal("defaultname", pendingDefault.Name?.Name);

        var table = builder.ToTable(manager, CreateTypeDefaultsResolver(manager, normalizer));

        var result = Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(Assert.Single(table.Columns).Default);
        Assert.Same(pendingDefault, result);
        Assert.Same(expected, result.Value);
        Assert.Equal("defaultname", result.Name?.Name);
    }

    [Fact]
    public void AddColumn_NormalizesNullabilityDefaultsAndBuiltInArraysImmediately()
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (ID INT[3][4] CONSTRAINT Required NOT NULL CONSTRAINT DefaultId DEFAULT NULL, custom app.mood[])"));
        var builder = CreateBuilder();

        builder.ApplyCreateTable(statement);

        PgTableBuilder.PreColumn column = builder.Columns[0];
        Assert.Equal("id", column.Name.Name);
        Assert.Equal("required", Assert.IsType<ColumnOption.Nullability.NotNull>(column.Nullability).Name!.Name);
        var defaultValue = Assert.IsType<ColumnOption.ColumnDefault.DefaultValue>(column.Default);
        Assert.Equal("defaultid", defaultValue.Name!.Name);
        Assert.IsType<Value.Null>(defaultValue.Value);
        Assert.True(column.NotNull);
        Assert.IsType<DataType.Int>(Assert.IsType<PgDataType.Array>(Assert.IsType<DataTypeReference.BuiltIn>(column.DataType).DataType).ElementType);
        Assert.IsType<DataTypeReference.Named>(Assert.IsType<DataTypeReference.Array>(builder.Columns[1].DataType).ElementType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddColumn_RejectsDuplicateOptionsImmediately(bool defaults)
    {
        var builder = CreateBuilder();
        var source = new SourceRef(7, 0, 10);
        var column = new StatementColumn.Typed(new Identifier("id"), new DataType.Int(),
            [new StatementColumnOption.Nullability.Null(), new StatementColumnOption.Nullability.NotNull()]);
        if (defaults)
        {
            column = column with
            {
                Options = [new StatementColumnOption.Default.DefaultValue(new Value.Null()),
                    new StatementColumnOption.Default.DefaultValue(new Value.Null())]
            };
        }

        var exception = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() => builder.AddColumn(column, source));
        Assert.Equal(source, exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrimaryKeys_SetPendingColumnNotNullInEitherDeclarationOrder(bool keyFirst)
    {
        var builder = CreateBuilder();
        var primaryKey = new StatementTableConstraint.PrimaryKey([new StatementKeyPart.Column(new Identifier("ID"))], new Identifier("pk"));
        var column = Assert.IsType<StatementColumn.Typed>(Assert.Single(
            Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (Id INT NULL)")).Columns));
        if (keyFirst)
        {
            builder.AddIndexOrConstraint(primaryKey, null);
        }
        builder.AddColumn(column, null);
        if (!keyFirst)
        {
            Assert.False(Assert.Single(builder.Columns).NotNull);
            builder.AddIndexOrConstraint(primaryKey, null);
        }

        Assert.True(Assert.Single(builder.Columns).NotNull);
        Assert.IsType<ColumnOption.Nullability.NotNull>(Assert.Single(builder.Columns).Nullability);
        var table = ToTable(builder);
        Assert.Same(builder.ToPseudoTable().Identifier, table.Name);
        Assert.Same(Assert.Single(builder.Columns).Name, Assert.Single(table.Columns).Name);
        Assert.IsType<ColumnOption.Nullability.NotNull>(Assert.Single(table.Columns).Nullability);
    }

    [Fact]
    public void UniqueConstraints_NormalizeAtAddAndDeferColumnExistence()
    {
        var builder = CreateBuilder();
        var tableStatement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT, CONSTRAINT UQ UNIQUE (ID) INCLUDE (Payload))"));
        var unique = Assert.IsType<StatementTableConstraint.UniqueConstraint>(Assert.Single(tableStatement.Constraints));

        builder.AddIndexOrConstraint(unique, null);
        unique.Columns.Clear();
        unique.IncludedColumns!.Columns.Clear();
        Assert.Throws<SqlSyntaxException.IndexColumnNotFound>(() => ToTable(builder));
        builder.AddColumn(new StatementColumn.Typed(new Identifier("Id"), new DataType.Int(), []), null);
        Assert.Throws<SqlSyntaxException.IndexColumnNotFound>(() => ToTable(builder));
        builder.AddColumn(new StatementColumn.Typed(new Identifier("Payload"), new DataType.Text(), []), null);

        var result = Assert.Single(ToTable(builder).UniqueConstraints.Values);
        Assert.Equal("uq", result.Name!.Name);
        Assert.Equal("id", Assert.Single(result.Columns).Name);
        Assert.Equal("payload", Assert.Single(result.IncludedColumns!.Columns).Name);
    }

    [Fact]
    public void Indexes_NormalizeAtAddAndDeferColumnExistence()
    {
        var builder = CreateBuilder();
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX IX ON items (ID DESC) INCLUDE (Payload)"));

        builder.AddIndex(index, null);
        index.Columns.Clear();
        index.IncludedColumns!.Columns.Clear();
        Assert.Throws<SqlSyntaxException.IndexColumnNotFound>(() => ToTable(builder));
        builder.AddColumn(new StatementColumn.Typed(new Identifier("Id"), new DataType.Int(), []), null);
        Assert.Throws<SqlSyntaxException.IndexColumnNotFound>(() => ToTable(builder));
        builder.AddColumn(new StatementColumn.Typed(new Identifier("Payload"), new DataType.Text(), []), null);

        var result = Assert.Single(ToTable(builder).Indexes.Values);
        Assert.Equal("ix", result.Name.Name);
        var part = Assert.IsType<PgKeyPart.Column>(Assert.Single(result.Definition.Columns));
        Assert.Equal("id", part.Name.Name);
        Assert.NotNull(part.Direction);
        Assert.Equal("payload", Assert.Single(result.Definition.IncludedColumns!.Columns).Name);
    }

    [Fact]
    public void AddIndex_RejectsEmptyIncludeWithSourcedSyntaxError()
    {
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items (id) INCLUDE (payload)")) with
        {
            IncludedColumns = new IncludedColumns([])
        };
        var sourceRef = new SourceRef(4, 10, 20);
        var builder = CreateBuilder();

        var exception = Assert.Throws<SqlSyntaxException.EmptyIndexColumnList>(() => builder.AddIndex(index, sourceRef));

        Assert.Contains("INCLUDE", exception.Message);
        Assert.Equal(sourceRef, exception.ObjectSourceRef);
    }

    [Fact]
    public void AddPrimaryKey_RejectsEmptyColumnListWithSourcedSyntaxError()
    {
        var table = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT, CONSTRAINT pk PRIMARY KEY (id))"));
        var constraint = Assert.IsType<StatementTableConstraint.PrimaryKey>(Assert.Single(table.Constraints)) with
        {
            Columns = []
        };
        var sourceRef = new SourceRef(4, 10, 20);
        var builder = CreateBuilder();

        var exception = Assert.Throws<SqlSyntaxException.EmptyIndexColumnList>(() => builder.AddIndexOrConstraint(constraint, sourceRef));

        Assert.Contains("primary key", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sourceRef, exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("CREATE INDEX ix ON items (id DESC)")]
    [InlineData("CREATE INDEX ix ON items ((id + 1))")]
    [InlineData("CREATE INDEX ix ON items (id NULLS LAST)")]
    [InlineData("CREATE INDEX ix ON items (id int4_ops)")]
    public void AddPrimaryKey_RejectsUnsupportedKeyPartsWithSourcedSyntaxError(string sql)
    {
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement(sql));
        var constraint = new StatementTableConstraint.PrimaryKey(index.Columns, new Identifier("pk"));
        var sourceRef = new SourceRef(4, 10, 20);
        var builder = CreateBuilder();

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.AddIndexOrConstraint(constraint, sourceRef));

        Assert.Equal("PostgreSQL", exception.Dialect);
        Assert.Contains("PRIMARY KEY/UNIQUE constraints", exception.Clause);
        Assert.Equal(sourceRef, exception.ObjectSourceRef);
    }

    [Fact]
    public void AddIndex_RejectsEmptyKeyListWithSourcedSyntaxError()
    {
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items (id)")) with
        {
            Columns = []
        };
        var sourceRef = new SourceRef(4, 10, 20);
        var builder = CreateBuilder();

        var exception = Assert.Throws<SqlSyntaxException.EmptyIndexColumnList>(() => builder.AddIndex(index, sourceRef));

        Assert.Contains("index", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sourceRef, exception.ObjectSourceRef);
    }

    [Fact]
    public void AddIndex_RejectsPrefixLengthWithSourcedSyntaxError()
    {
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items (id)")) with
        {
            Columns = [new StatementKeyPart.Column(new Identifier("id")) { Length = 3 }]
        };
        var sourceRef = new SourceRef(4, 10, 20);
        var builder = CreateBuilder();

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.AddIndex(index, sourceRef));

        Assert.Equal("PostgreSQL", exception.Dialect);
        Assert.Equal("index column prefix lengths", exception.Clause);
        Assert.Equal(sourceRef, exception.ObjectSourceRef);
    }

    [Fact]
    public void AddIndex_RejectsUniqueHashIndexWithSourcedSyntaxError()
    {
        var index = Assert.IsType<CreateIndex.Unique>(ParseStatement("CREATE UNIQUE INDEX ix ON items USING HASH (id)"));
        var sourceRef = new SourceRef(4, 10, 20);
        var builder = CreateBuilder();

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.AddIndex(index, sourceRef));

        Assert.Equal("PostgreSQL", exception.Dialect);
        Assert.Equal("UNIQUE USING HASH", exception.Clause);
        Assert.Equal(sourceRef, exception.ObjectSourceRef);
    }

    [Fact]
    public void CheckExpressions_RejectExternalScopesAtAddTime()
    {
        var source = new SourceRef(4, 10, 20);
        var builder = CreateBuilder(source);
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT, CONSTRAINT ck CHECK (other.id > 0))"));

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.AddIndexOrConstraint(Assert.Single(statement.Constraints), null));
        Assert.Equal(source, error.ObjectSourceRef);
        Assert.Contains("other", error.Clause);
    }

    [Fact]
    public void IndexExpressions_RejectExternalScopesAtAddTime()
    {
        var source = new SourceRef(4, 10, 20);
        var builder = CreateBuilder();
        var statement = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items ((other.id + 1))"));

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.AddIndex(statement, source));
        Assert.Equal(source, error.ObjectSourceRef);
        Assert.Contains("other", error.Clause);
    }

    [Theory]
    [InlineData("SMALLINT", true)]
    [InlineData("INT", false)]
    [InlineData("BIGINT", true)]
    public void IdentityOptions_LeaveUnspecifiedBackingNamesAndConfigurationUnmanaged(string type, bool always)
    {
        string mode = always ? "ALWAYS" : "BY DEFAULT";
        var statement = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id {type} GENERATED {mode} AS IDENTITY)"));
        var builder = CreateBuilder();
        builder.ApplyCreateTable(statement);
        PgTableBuilder.PreColumn pending = Assert.Single(builder.Columns);
        Assert.NotNull(pending.Identity);
        Assert.Null(pending.Generated);
        Assert.True(pending.NotNull);

        var table = ToTable(builder);
        var column = Assert.Single(table.Columns);
        var identity = Assert.IsType<PgIdentity>(column.Identity);
        Assert.Equal(always, identity.Always);
        Assert.Null(column.Generated);
        Assert.Null(identity.BackingSequence.Name);
        Assert.Null(identity.BackingSequence.Options);
        Assert.IsType<ColumnOption.Nullability.NotNull>(column.Nullability);
        Assert.DoesNotContain("CACHE", column.ToStatementColumn().ToSql());

        var rebuilt = CreateBuilder();
        rebuilt.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items ({column.ToStatementColumn().ToSql()})")));
        Assert.Equal(identity, Assert.Single(ToTable(rebuilt).Columns).Identity);
    }

    [Theory]
    [InlineData("MINVALUE 10 MAXVALUE 20", null, null, 10L, 20L, null, null)]
    [InlineData("MAXVALUE -5 MINVALUE -20 INCREMENT -3 CACHE 4 CYCLE START -8", -8L, -3L, -20L, -5L, 4L, true)]
    [InlineData("CACHE 2 START WITH 12 MINVALUE 10 MAXVALUE 20 INCREMENT BY 2", 12L, 2L, 10L, 20L, 2L, null)]
    [InlineData("CACHE 10", null, null, null, null, 10L, null)]
    [InlineData("INCREMENT -1", null, -1L, null, null, null, null)]
    [InlineData("SEQUENCE NAME app.ids", null, null, null, null, null, null)]
    public void IdentityOptions_PreserveOnlyExplicitConfiguration(string options, long? start, long? increment,
        long? minimum, long? maximum, long? cache, bool? cycle)
    {
        var builder = CreateBuilder();
        builder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id BIGINT GENERATED ALWAYS AS IDENTITY ({options}))")));
        PgColumn column = Assert.Single(ToTable(builder).Columns);
        var identity = Assert.IsType<PgIdentity>(column.Identity);
        if (options.StartsWith("SEQUENCE NAME", StringComparison.Ordinal))
        {
            Assert.NotNull(identity.BackingSequence.Name);
            Assert.Null(identity.BackingSequence.Options);
        }
        else
        {
            Assert.Equal(new PgIdentityOptions(start, increment,
                minimum is { } min ? new PgIdentityOptions.Bound(min) : null,
                maximum is { } max ? new PgIdentityOptions.Bound(max) : null, cache, cycle), identity.BackingSequence.Options);
        }
        var rebuilt = CreateBuilder();
        rebuilt.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items ({column.ToStatementColumn().ToSql()})")));
        Assert.Equal(column, Assert.Single(ToTable(rebuilt).Columns));
    }

    [Fact]
    public void IdentityOptions_DistinguishExplicitDefaultBoundsFromUnmanagedBounds()
    {
        var builder = CreateBuilder();
        builder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY (INCREMENT -2 NO MINVALUE NO MAXVALUE NO CYCLE))")));
        PgColumn column = Assert.Single(ToTable(builder).Columns);
        PgIdentityOptions options = column.Identity!.BackingSequence.Options!;

        Assert.Equal(new PgIdentityOptions.Bound(int.MinValue), options.MinValue);
        Assert.Equal(new PgIdentityOptions.Bound(-1), options.MaxValue);
        Assert.Null(options.Start);
        Assert.Null(options.Cache);
        Assert.Equal(false, options.Cycle);
        Assert.Contains("MINVALUE -2147483648", column.ToStatementColumn().ToSql());
        Assert.Contains("MAXVALUE -1", column.ToStatementColumn().ToSql());
        var rebuilt = CreateBuilder();
        rebuilt.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items ({column.ToStatementColumn().ToSql()})")));
        Assert.Equal(column, Assert.Single(ToTable(rebuilt).Columns));
    }

    [Theory]
    [InlineData("CACHE 3 START 7 INCREMENT 2 NO MINVALUE MAXVALUE 20 CYCLE")]
    [InlineData("NO CYCLE NO MAXVALUE MINVALUE -20 INCREMENT BY -2 START WITH -5 CACHE 4")]
    public void IdentityStatements_PreserveOptionOrderAndSpelling(string options)
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id BIGINT GENERATED BY DEFAULT AS IDENTITY ({options}))"));
        var column = Assert.IsType<StatementColumn.Typed>(Assert.Single(statement.Columns));
        var identity = Assert.IsType<StatementColumnOption.Generated.PgIdentity>(Assert.Single(column.Options));

        Assert.NotNull(identity.Options);
        Assert.Equal(options, identity.Options.ToSqlDelimited(" "));
        Assert.Equal(statement, ParseStatement(statement.ToSql()));
    }

    [Theory]
    [InlineData("START 1 START WITH 2")]
    [InlineData("INCREMENT 1 INCREMENT BY 2")]
    [InlineData("MINVALUE 1 NO MINVALUE")]
    [InlineData("NO MAXVALUE MAXVALUE 20")]
    [InlineData("CACHE 1 CACHE 2")]
    [InlineData("CYCLE NO CYCLE")]
    public void IdentityStatements_RejectDuplicateCategories(string options)
    {
        Assert.Throws<ParseException.Duplicate>(() => ParseStatement($"CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY ({options}))"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("NO START 1")]
    [InlineData("NO CACHE 1")]
    [InlineData("START")]
    [InlineData("UNKNOWN 1")]
    public void IdentityStatements_RejectMalformedOptions(string options)
    {
        Assert.ThrowsAny<ParseException>(() => ParseStatement($"CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY ({options}))"));
    }

    [Theory]
    [InlineData("INT", "INCREMENT 0")]
    [InlineData("INT", "CACHE 0")]
    [InlineData("INT", "CACHE -1")]
    [InlineData("SMALLINT", "MINVALUE -32769")]
    [InlineData("SMALLINT", "MAXVALUE 32768")]
    [InlineData("SMALLINT", "MINVALUE 32768")]
    [InlineData("SMALLINT", "MAXVALUE -32769")]
    [InlineData("INT", "MINVALUE 10 MAXVALUE 10")]
    [InlineData("INT", "MINVALUE 20 MAXVALUE 10")]
    [InlineData("INT", "START 0")]
    [InlineData("INT", "START 21 MINVALUE 10 MAXVALUE 20")]
    public void IdentityOptions_RejectInvalidEffectiveSequenceValues(string type, string options)
    {
        var builder = CreateBuilder();
        builder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id {type} GENERATED ALWAYS AS IDENTITY ({options}))")));

        Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => ToTable(builder));
    }

    [Fact]
    public void IdentityOptions_RejectNonIntegerTypesAndManualDuplicates()
    {
        var builder = CreateBuilder();
        builder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id TEXT GENERATED ALWAYS AS IDENTITY)")));
        Assert.Throws<SqlSyntaxException.AutoIncrementIntegerOnly>(() => ToTable(builder));

        var duplicateBuilder = CreateBuilder();
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT GENERATED ALWAYS AS IDENTITY (CACHE 1))"));
        var identity = Assert.IsType<StatementColumnOption.Generated.PgIdentity>(Assert.Single(Assert.IsType<StatementColumn.Typed>(Assert.Single(statement.Columns)).Options));
        Assert.NotNull(identity.Options);
        identity.Options.Add(new PgStatementSequenceOption.Cache(2));
        duplicateBuilder.ApplyCreateTable(statement);
        Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() => ToTable(duplicateBuilder));
    }

    [Theory]
    [InlineData("DEFAULT 1 GENERATED ALWAYS AS IDENTITY", "IDENTITY", "DEFAULT")]
    [InlineData("GENERATED ALWAYS AS IDENTITY DEFAULT 1", "IDENTITY", "DEFAULT")]
    [InlineData("NULL GENERATED ALWAYS AS IDENTITY", "IDENTITY", "NULL")]
    [InlineData("GENERATED ALWAYS AS IDENTITY NULL", "IDENTITY", "NULL")]
    [InlineData("DEFAULT 1 GENERATED ALWAYS AS (1) STORED", "GENERATED", "DEFAULT")]
    [InlineData("GENERATED ALWAYS AS (1) STORED DEFAULT 1", "GENERATED", "DEFAULT")]
    public void GeneratedColumns_RejectConflictingDefaultAndNullability(string options, string attribute1, string attribute2)
    {
        var source = new SourceRef(7, 0, 10);
        var builder = CreateBuilder(source);
        var statement = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id INT {options})"));
        var column = Assert.Single(statement.Columns);

        var exception = Assert.Throws<SqlSyntaxException.MutuallyExclusive>(() => builder.AddColumn(column, null));

        Assert.Contains($"The attributes '{attribute1}' and '{attribute2}' are mutually exclusive on column id.", exception.Message);
        Assert.Equal(source, exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("VIRTUAL", false)]
    [InlineData("STORED", true)]
    public void GeneratedExpressions_PreserveEffectiveStorageAndRoundTrip(string storage, bool stored)
    {
        var builder = CreateBuilder();
        builder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id INT, calculated INT GENERATED ALWAYS AS (id + 1) {storage})")));
        var column = ToTable(builder).Columns[1];
        var generated = Assert.IsType<ColumnOption.Generated.AsExpression>(column.Generated);

        Assert.Equal(stored ? GenerationMode.Stored : GenerationMode.Virtual, generated.Mode);
        Assert.Contains(stored ? "STORED" : "VIRTUAL", column.ToStatementColumn().ToSql());
        var rebuilt = CreateBuilder();
        rebuilt.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id INT, {column.ToStatementColumn().ToSql()})")));
        Assert.Equal(generated, ToTable(rebuilt).Columns[1].Generated);
    }

    [Theory]
    [InlineData("AS (1)")]
    [InlineData("IDENTITY")]
    [InlineData("GENERATED ALWAYS AS (1) PERSISTENT")]
    [InlineData("GENERATED BY DEFAULT AS (1)")]
    public void GeneratedColumns_RejectNonPostgresForms(string options)
    {
        Assert.ThrowsAny<ParseException>(() => ParseStatement($"CREATE TABLE items (id INT {options})"));
    }

    [Theory]
    [InlineData("ALWAYS")]
    [InlineData("BY DEFAULT")]
    public void IdentityStatements_WithoutOptions_RoundTrip(string mode)
    {
        string sql = $"CREATE TABLE items (id INT GENERATED {mode} AS IDENTITY)";
        var statement = Assert.IsType<CreateTable>(ParseStatement(sql));
        var column = Assert.IsType<StatementColumn.Typed>(Assert.Single(statement.Columns));
        var identity = Assert.IsType<StatementColumnOption.Generated.PgIdentity>(Assert.Single(column.Options));

        Assert.Null(identity.Options);
        Assert.Equal(sql, statement.ToSql());
        Assert.Equal(statement, ParseStatement(statement.ToSql()));
    }

    [Theory]
    [InlineData("CONSTRAINT \"Pk\" PRIMARY KEY (id)")]
    [InlineData("CONSTRAINT pk PRIMARY KEY (id)")]
    public void PrimaryKeys_AllowIndexesWithDistinctNames(string constraint)
    {
        var builder = CreateBuilder();
        builder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id INT, {constraint})")));
        builder.AddIndex(Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items (id)")), null);

        var table = ToTable(builder);

        Assert.NotNull(table.PrimaryKey);
        Assert.Equal("ix", Assert.Single(table.Indexes.Values).Name.Name);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("items.id")]
    [InlineData("public.items.id")]
    [InlineData("catalog.public.items.id")]
    public void CheckExpressions_AcceptOwnColumnReferencesAtEveryQualificationLevel(string reference)
    {
        var builder = CreateBuilder(new SourceRef(7, 0, 10));
        builder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id INT, CONSTRAINT ck CHECK ({reference} > 0))")));

        Assert.Single(ToTable(builder).Checks.Values);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("(id + 1)")]
    public void HashIndexes_AcceptKeyPartsWithoutSortDirections(string columns)
    {
        var builder = CreateBuilder();
        builder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT)")));
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement($"CREATE INDEX ix ON items USING HASH ({columns})")) with { Options = [] };
        builder.AddIndex(index, null);

        Assert.Equal(BuiltInIndexMethod.Hash, Assert.Single(ToTable(builder).Indexes.Values).Definition.Method);
    }

    [Fact]
    public void AddColumn_RejectsComputedDeclarationsAndUnsupportedOptions()
    {
        var builder = CreateBuilder();
        var expression = new LiteralValue(new Value.Number("1", false));

        Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.AddColumn(new StatementColumn.MsComputed(new Identifier("computed"), expression, []), null));
        Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.AddColumn(new StatementColumn.Typed(new Identifier("id"), new DataType.Int(), [new StatementColumnOption.AutoIncrement()]), null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddIndex_RejectsMissingNamesWithTableSourceFallback(bool unique)
    {
        var source = new SourceRef(7, 0, 10);
        var builder = CreateBuilder(source);
        CreateIndex index = unique
            ? Assert.IsType<CreateIndex.Unique>(ParseStatement("CREATE UNIQUE INDEX ix ON items (id)"))
            : Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items (id)"));
        index = index with { Name = null };

        var error = Assert.Throws<DefinitionException.TableConstraintNameRequired>(() => builder.AddIndex(index, null));

        Assert.Equal(source, error.ObjectSourceRef);
        Assert.Contains("INDEX", error.Message);
    }

    [Fact]
    public void AddIndex_RejectsUnsupportedIndexVariants()
    {
        var index = new CreateIndex.FullText([new StatementKeyPart.Column(new Identifier("id"))], new Identifier("ix"), new ObjectName(new Identifier("items")));

        Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => CreateBuilder().AddIndex(index, null));
    }

    [Theory]
    [InlineData("CONSTRAINT ix PRIMARY KEY (id)", false)]
    [InlineData("CONSTRAINT ix PRIMARY KEY (id)", true)]
    [InlineData("CONSTRAINT ix UNIQUE (id)", false)]
    [InlineData("CONSTRAINT ix UNIQUE (id)", true)]
    [InlineData("CONSTRAINT ix EXCLUDE (id WITH =)", false)]
    [InlineData("CONSTRAINT ix EXCLUDE (id WITH =)", true)]
    public void IndexAndConstraintNames_RejectCollisionsInBothDeclarationOrders(string constraintSql, bool indexFirst)
    {
        var source = new SourceRef(7, 0, 10);
        var builder = CreateBuilder(source);
        var table = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id INT, {constraintSql})"));
        builder.AddColumn(Assert.Single(table.Columns), null);
        StatementTableConstraint constraint = Assert.Single(table.Constraints);
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items (id)"));

        void addConstraint()
        {
            builder.AddIndexOrConstraint(constraint, null);
        }

        void addIndex()
        {
            builder.AddIndex(index, null);
        }

        if (indexFirst)
        {
            addIndex();
        }
        else
        {
            addConstraint();
        }

        var error = Assert.Throws<SqlSyntaxException.DuplicateObject>(indexFirst ? addConstraint : addIndex);

        Assert.Contains("ix", error.Message);
        Assert.Equal(source, error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("id DESC")]
    [InlineData("(id + 1) DESC")]
    public void HashIndexes_RejectSortDirections(string columns)
    {
        var source = new SourceRef(7, 0, 10);
        var builder = CreateBuilder(source);
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement($"CREATE INDEX ix ON items USING HASH ({columns})"));

        var error = Assert.Throws<SqlSyntaxException.IndexDirectionNotSupported>(() => builder.AddIndex(index, null));

        Assert.Contains("HASH", error.Message);
        Assert.Equal(source, error.ObjectSourceRef);
    }

    [Fact]
    public void PrimaryKeys_RejectDuplicateColumns()
    {
        var builder = CreateBuilder();
        var table = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT, CONSTRAINT pk PRIMARY KEY (id, id))"));

        Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() => builder.ApplyCreateTable(table));
    }

    [Theory]
    [InlineData("other.items.id")]
    [InlineData("other.public.items.id")]
    [InlineData("extra.catalog.public.items.id")]
    public void CheckExpressions_RejectWrongSchemaCatalogAndExcessQualification(string reference)
    {
        var builder = CreateBuilder();
        var table = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (id INT, CONSTRAINT ck CHECK ({reference} > 0))"));

        Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.ApplyCreateTable(table));
    }

    [Fact]
    public void IdentityOptions_RejectUnknownPublicAstVariants()
    {
        var source = new SourceRef(7, 0, 10);
        var builder = CreateBuilder(source);
        builder.AddColumn(new StatementColumn.Typed(new Identifier("id"), new DataType.Int(),
            [new StatementColumnOption.Generated.PgIdentity(true, [new TestSequenceOption()])]), null);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => ToTable(builder));

        Assert.Equal("identity sequence option TEST", error.Clause);
        Assert.Equal(source, error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("locale", "\"locale\"")]
    [InlineData("App.Locale", "\"app\".\"locale\"")]
    [InlineData("\"C\"", "\"C\"")]
    [InlineData("\"App\".\"Locale\"", "\"App\".\"Locale\"")]
    public void ColumnCollations_PreserveNormalizedNamesAndRoundTrip(string collation, string expected)
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (label TEXT COLLATE {collation} NOT NULL DEFAULT 'text')"));
        var builder = CreateBuilder();
        builder.ApplyCreateTable(statement);

        PgColumn column = Assert.Single(ToTable(builder).Columns);

        Assert.Equal(expected, column.Collation?.ToSql());
        StatementColumn.Typed canonical = column.ToStatementColumn();
        Assert.Single(canonical.Options.OfType<StatementColumnOption.PgCollation>());
        var rebuilt = CreateBuilder();
        var reparsed = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items ({canonical.ToSql()})"));
        rebuilt.ApplyCreateTable(reparsed);
        Assert.Equal(column.Collation, Assert.Single(ToTable(rebuilt).Columns).Collation);
    }

    [Theory]
    [InlineData("pg_catalog.\"default\"", false)]
    [InlineData("\"C\"", true)]
    [InlineData("app.\"default\"", true)]
    [InlineData("pg_catalog.\"C\"", true)]
    public void ColumnCollations_OmitOnlyTheCatalogDefaultWhenOmittingDefaults(string collation, bool emitted)
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (label TEXT COLLATE {collation})"));
        var builder = CreateBuilder();
        builder.ApplyCreateTable(statement);
        PgColumn column = Assert.Single(ToTable(builder).Columns);
        DifferFormatManager manager = PgTestConfig.GetDifferFormatManager() with
        {
            Formatting = new DifferFormattingSettings { OmitModifiersIfDefault = true }
        };

        StatementColumn.Typed canonical = column.ToStatementColumn(manager);

        Assert.Equal(emitted, canonical.Options.OfType<StatementColumnOption.PgCollation>().Any());
    }

    [Fact]
    public void ColumnCollations_RejectDuplicateManualOptionsWithSource()
    {
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (label TEXT COLLATE \"C\")"));
        var column = Assert.IsType<StatementColumn.Typed>(Assert.Single(statement.Columns));
        StatementColumnOption option = Assert.Single(column.Options);
        var source = new SourceRef(18, 0, 10);
        var builder = CreateBuilder();

        var exception = Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() =>
            builder.AddColumn(column with { Options = [option, option] }, source));

        Assert.Equal(source, exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("missing NOT NULL NO INHERIT", typeof(SqlSyntaxException.TypeNotFound))]
    [InlineData("SMALLINT GENERATED ALWAYS AS IDENTITY (MAXVALUE 999999)", typeof(SqlSyntaxException.UnsupportedDialectClause))]
    [InlineData("INT GENERATED ALWAYS AS (missing + 1)", typeof(SqlSyntaxException.SelectIdentifierNotFound))]
    public void PendingColumns_RetainTheirSourceForFinalizationFailures(string definition, Type errorType)
    {
        var builder = CreateBuilder(new SourceRef(63, 0, 10));
        var source = new SourceRef(64, 20, 40);
        var statement = Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items (value {definition})"));

        builder.AddColumn(Assert.Single(statement.Columns), source);

        PgTableBuilder.PreColumn pending = Assert.Single(builder.Columns);
        Assert.Equal(source, pending.SourceRef);
        var error = Assert.ThrowsAny<SourcedException>(() => ToTable(builder));
        Assert.IsType(errorType, error);
        SourceRef expectedSource = pending.DataType is DataTypeReference.Named { Name.Source: { } location }
            ? location with { SourceId = source.SourceId }
            : source;
        Assert.Equal(expectedSource, error.ObjectSourceRef);
    }

    [Fact]
    public void PrimaryKeyIncludes_RejectDuplicateAndMissingColumns()
    {
        var duplicateBuilder = CreateBuilder();
        var duplicate = Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE items (id INT, CONSTRAINT pk PRIMARY KEY (id) INCLUDE (id))"));
        Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() => duplicateBuilder.ApplyCreateTable(duplicate));
        var missingBuilder = CreateBuilder();
        missingBuilder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE items (id INT, CONSTRAINT pk PRIMARY KEY (id) INCLUDE (missing))")));

        Assert.Throws<SqlSyntaxException.IndexColumnNotFound>(() => ToTable(missingBuilder));
    }

    [Theory]
    [InlineData("DEFAULT")]
    [InlineData("FOR VALUES IN (1, 2, NULL)")]
    [InlineData("FOR VALUES FROM (MINVALUE, 1) TO (MAXVALUE, 9)")]
    [InlineData("FOR VALUES WITH (MODULUS 4, REMAINDER 1)")]
    [InlineData("FOR VALUES WITH (REMAINDER 1, MODULUS 4)")]
    public void PendingPartitions_PreserveBoundsOverridesAndSourceAndEmitCanonicalMetadata(string bound)
    {
        var source = new SourceRef(73, 10, 200);
        var statement = Assert.IsType<CreateTable>(ParseStatement(
            $"CREATE TABLE items PARTITION OF App.Parent (Id WITH OPTIONS DEFAULT 1, CONSTRAINT ck CHECK (id > 0)) {bound} PARTITION BY HASH (Id)"));
        var builder = CreateBuilder(source);

        builder.ApplyCreateTable(statement);

        PgTableBuilder.PrePartition pending = Assert.IsType<PgTableBuilder.PrePartition>(builder.PartitionOf);
        Assert.Equal("\"app\".\"parent\"", pending.Parent.ToSql());
        Assert.Same(statement, pending.Statement);
        Assert.IsType<StatementColumn.PgPartitionOverride>(Assert.Single(pending.Statement.Columns));
        Assert.Single(pending.Statement.Constraints);
        Assert.Equal(source, pending.SourceRef);
        Assert.Equal(source, Assert.Throws<DefinitionException>(() => ToTable(builder)).ObjectSourceRef);

        var table = new PgTable(ObjectIdentifier.FromStrings("catalog", "app", "items"), [])
        {
            PartitionOf = new PgTablePartition(ObjectIdentifier.FromStrings("catalog", "app", "parent"), pending.Bound),
            PartitionBy = builder.PartitionBy
        };
        CreateTable emitted = table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        Assert.Equal("app.parent", emitted.PgOptions!.PartitionOf!.Parent.ToSql());
        Assert.Equal("parent", table.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager()).PgOptions!.PartitionOf!.Parent.ToSql());
        var rebuilt = CreateBuilder();
        rebuilt.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement(emitted.ToSql())));
        Assert.Equal(pending.Bound, rebuilt.PartitionOf!.Bound);
        Assert.Equal(pending.Bound.GetHashCode(), rebuilt.PartitionOf.Bound.GetHashCode());
        Assert.Equal(builder.PartitionBy, rebuilt.PartitionBy);
    }

    [Fact]
    public void PartitionBounds_IgnoreHashOptionOrderButPreserveValues()
    {
        var first = CreateBuilder();
        var second = CreateBuilder();
        first.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE items PARTITION OF parent FOR VALUES WITH (MODULUS 4, REMAINDER 1)")));
        second.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE items PARTITION OF parent FOR VALUES WITH (REMAINDER 1, MODULUS 4)")));

        var bounds = Assert.IsType<PgPartitionBounds.Hash>(first.PartitionOf!.Bound);

        Assert.Equal(bounds, second.PartitionOf!.Bound);
        Assert.Equal(bounds.GetHashCode(), second.PartitionOf.Bound.GetHashCode());
        Assert.NotEqual(bounds, bounds with { Modulus = 8 });
        Assert.NotEqual(bounds, bounds with { Remainder = 2 });
    }

    [Fact]
    public void RangeBoundExpressions_CompareAndHashUnnormalizedValuesByExpression()
    {
        Expression one = new LiteralValue(new Value.Number("1", false));
        var unnormalized = new PgPartitionBounds.RangeValue.ExpressionValue(one);
        var normalized = new PgPartitionBounds.RangeValue.ExpressionValue(new LiteralValue(new Value.Number("01", false)))
        {
            NormalizedExpression = one
        };

        Assert.Equal(unnormalized, normalized);
        Assert.Equal(unnormalized.GetHashCode(), normalized.GetHashCode());
    }

    [Theory]
    [InlineData("DEFAULT", "FOR VALUES IN (1)")]
    [InlineData("FOR VALUES IN (1)", "FOR VALUES IN (2)")]
    [InlineData("FOR VALUES FROM (1) TO (2)", "FOR VALUES FROM (1) TO (3)")]
    [InlineData("FOR VALUES FROM (MINVALUE) TO (2)", "FOR VALUES FROM (1) TO (2)")]
    public void PartitionBounds_PreserveMeaningfulDifferences(string left, string right)
    {
        var first = CreateBuilder();
        var second = CreateBuilder();
        first.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items PARTITION OF parent {left}")));
        second.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement($"CREATE TABLE items PARTITION OF parent {right}")));
        var parent = ObjectIdentifier.FromStrings("catalog", "public", "parent");
        var partition = new PgTablePartition(parent, first.PartitionOf!.Bound);

        Assert.NotEqual(partition, new PgTablePartition(parent, second.PartitionOf!.Bound));
        Assert.NotEqual(partition, partition with { Parent = ObjectIdentifier.FromStrings("catalog", "public", "other") });
    }

    [Fact]
    public void PartitionEmission_UsesColumnOverridesInsteadOfTypeDeclarations()
    {
        var builder = CreateBuilder();
        builder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE items (id TEXT STORAGE EXTENDED COMPRESSION lz4 COLLATE \"C\" DEFAULT 'x' NOT NULL)")));
        PgTable table = ToTable(builder) with
        {
            PartitionOf = new PgTablePartition(ObjectIdentifier.FromStrings("catalog", "public", "parent"), new PgPartitionBounds.DefaultPartition())
        };

        CreateTable emitted = table.ToCreateStatement(true, PgTestConfig.GetDifferFormatManager());
        var reparsed = Assert.IsType<CreateTable>(ParseStatement(emitted.ToSql()));

        var column = Assert.IsType<StatementColumn.PgPartitionOverride>(Assert.Single(reparsed.Columns));
        Assert.Equal("id", column.Name.Name);
        Assert.Equal(2, column.Options.Count);
        Assert.DoesNotContain(column.Options, option => option is StatementColumnOption.PgStorage
            or StatementColumnOption.PgCompression or StatementColumnOption.PgCollation);
        Assert.Equal(emitted, reparsed);
        var context = new ReferencedItemsManager { Filters = ObjectNameFilters.All };
        Assert.Contains(table.GetReferencedItems(context),
            reference => reference is ItemRef.ObjectNameRef { Name: var name } && name.ToSql() == "public.parent");
    }

    [Fact]
    public void ToTable_ExclusionColumnErrorsRetainConstraintSource()
    {
        var builder = CreateBuilder(new SourceRef(95, 0, 10));
        builder.ApplyCreateTable(Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT)")));
        var declaration = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE ((missing + 1) WITH =))"));
        var source = new SourceRef(96, 20, 80);
        builder.AddIndexOrConstraint(Assert.Single(declaration.Constraints), source);

        var error = Assert.Throws<SqlSyntaxException.SelectIdentifierNotFound>(() => ToTable(builder));

        Assert.Equal(source, error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("sqlserver", typeof(SqlSyntaxException.UnsupportedDialectClause))]
    [InlineData("gin", typeof(SqlSyntaxException.UnsupportedDialectClause))]
    [InlineData("duplicate", typeof(SqlSyntaxException.SpecifiedMoreThanOnce))]
    public void AddIndexOrConstraint_RejectsUnrepresentedOrDuplicateExclusionOptions(string option, Type expectedType)
    {
        var builder = CreateBuilder();
        var declaration = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (id WITH =))"));
        var exclusion = Assert.IsType<StatementTableConstraint.PgExclusion>(Assert.Single(declaration.Constraints));
        SqlValueList<StatementIndexOption> parameters = option switch
        {
            "sqlserver" => [new StatementIndexOption.PadIndex(true)],
            "gin" => [new StatementIndexOption.PgFastUpdate(true)],
            _ => [new StatementIndexOption.FillFactor(70), new StatementIndexOption.FillFactor(80)]
        };
        var source = new SourceRef(97, 20, 80);

        var error = Assert.ThrowsAny<SqlSyntaxException>(() => builder.AddIndexOrConstraint(exclusion with
        {
            IndexParameters = new PgConstraintIndexParameters(parameters, null)
        }, source));

        Assert.IsType(expectedType, error);
        Assert.Equal(source, error.ObjectSourceRef);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void PgKeyParts_EmissionPreservesOperatorClassAndNullOrdering(bool expressionKey, bool descending, bool removeOptionalElements)
    {
        var name = new Identifier("label");
        var expression = new Nested(new SingleIdentifier(name));
        PgKeyPart key = expressionKey ? new PgKeyPart.IndexExpression(expression) : new PgKeyPart.Column(name);
        key = key with
        {
            Direction = descending ? Direction.Descending : Direction.Ascending,
            NullsOrder = NullsOrder.First,
            OperatorClass = new PgKeyPart.OperatorClassOptions(new ObjectName([new Identifier("app"), new Identifier("text_ops")]))
            {
                SignatureLength = 32
            }
        };

        StatementKeyPart emitted = key.ToStatementKeyPart(removeOptionalElements);

        string direction = descending ? " DESC" : removeOptionalElements ? "" : " ASC";
        string expected = (expressionKey ? "(label)" : "label") + " app.text_ops (siglen = 32)" + direction + " NULLS FIRST";
        Assert.Equal(expected, emitted.ToSql());
        var statement = Assert.IsType<CreateIndex.Standard>(ParseStatement($"CREATE INDEX ix ON items USING gist ({expected})"));
        Assert.Equal(emitted, Assert.Single(statement.Columns));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TableEmission_PreservesAbsentOrExplicitPhysicalOptions(bool explicitTablespace)
    {
        var table = new PgTable(ObjectIdentifier.FromStrings("catalog", "public", "items"), [])
        {
            Tablespace = explicitTablespace ? new Identifier("fast") : null
        };

        CreateTable statement = table.ToCreateStatement(false, PgTestConfig.GetDifferFormatManager());

        Assert.Equal("items", statement.Name.ToSql());
        if (explicitTablespace)
        {
            Assert.Equal("fast", statement.PgOptions?.Tablespace?.Name);
        }
        else
        {
            Assert.Null(statement.PgOptions);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndexEmission_PreservesUnqualifiedTargetsAndUnmanagedTablespaces(bool unique)
    {
        var definition = new PgIndexDefinition([new PgKeyPart.Column(new Identifier("id"))])
        {
            Unique = unique,
            FillFactor = 70,
            DeduplicateItems = false
        };
        var index = new PgIndex(definition) { Name = new Identifier("ix") };

        CreateIndex statement = index.ToCreateStatement(ObjectIdentifier.FromStrings("catalog", "public", "items"),
            false, PgTestConfig.GetDifferFormatManager());

        Assert.Equal("items", statement.TableName.ToSql());
        Assert.Null(statement.PgOptions);
        Assert.Equal(unique, statement is CreateIndex.Unique);
        Assert.Equal(statement, ParseStatement(statement.ToSql()));
        Assert.Equal(index.ToStatementIndexOptions(), statement switch
        {
            CreateIndex.Unique uniqueIndex => uniqueIndex.Options,
            CreateIndex.Standard standard => standard.Options,
            _ => throw new InvalidOperationException()
        });
        var predicate = new LiteralValue(new Value.Boolean(true));
        PgIndex printable = index with { Definition = definition with { Predicate = predicate } };
        PgIndex comparison = index with { Definition = definition with { NormalizedPredicate = predicate } };
        Assert.Equal(printable, comparison);
        Assert.Equal(printable.GetHashCode(), comparison.GetHashCode());
    }

    [Fact]
    public void IndexExpressionEquality_IncludesComparisonExpressionAndKeyAttributes()
    {
        var expression = new PgKeyPart.IndexExpression(ParseExpression("(id + 1)"))
        {
            NormalizedExpression = ParseExpression("id + 1")
        };

        Assert.False(expression.Equals((PgKeyPart.IndexExpression?)null));
        Assert.NotEqual(expression, expression with { Direction = Direction.Descending });
        Assert.NotEqual(expression, expression with { NormalizedExpression = ParseExpression("id + 2") });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddIndexOrConstraint_RejectsEmptyOrPrefixLengthExclusionKeysWithSource(bool prefixLength)
    {
        var builder = CreateBuilder();
        var declaration = Assert.IsType<CreateTable>(ParseStatement(
            "CREATE TABLE items (id INT, CONSTRAINT ex EXCLUDE (id WITH =))"));
        var exclusion = Assert.IsType<StatementTableConstraint.PgExclusion>(Assert.Single(declaration.Constraints));
        var source = new SourceRef(101, 10, 80);
        var element = Assert.Single(exclusion.Elements);
        exclusion = exclusion with
        {
            Elements = prefixLength
                ? [element with { Key = new StatementKeyPart.Column(new Identifier("id")) { Length = 2 } }]
                : []
        };

        var error = Assert.ThrowsAny<SqlSyntaxException>(() => builder.AddIndexOrConstraint(exclusion, source));

        if (prefixLength)
        {
            Assert.IsType<SqlSyntaxException.UnsupportedDialectClause>(error);
        }
        else
        {
            Assert.IsType<SqlSyntaxException.EmptyIndexColumnList>(error);
        }
        Assert.Equal(source, error.ObjectSourceRef);
    }

    [Fact]
    public void AddIndex_RejectsNullsOrderingOnHashIndexes()
    {
        var builder = CreateBuilder();
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items USING hash (id NULLS FIRST)"));
        var source = new SourceRef(102, 10, 80);

        var error = Assert.Throws<SqlSyntaxException.IndexDirectionNotSupported>(() => builder.AddIndex(index, source));

        Assert.Equal(source, error.ObjectSourceRef);
    }

    [Fact]
    public void AddIndex_EmptyStorageOptionsMatchOmission()
    {
        var statement = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items (id)"));
        var table = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items (id INT)"));

        var first = CreateBuilder();
        first.ApplyCreateTable(table);
        first.AddIndex(statement, null);

        var second = CreateBuilder();
        second.ApplyCreateTable(table);
        second.AddIndex(statement with { Options = [] }, null);

        Assert.Equal(ToTable(first), ToTable(second));
    }

    [Fact]
    public void AddIndex_RejectsDuplicateStorageOptions()
    {
        var builder = CreateBuilder();
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items (id)"));

        Assert.Throws<SqlSyntaxException.SpecifiedMoreThanOnce>(() => builder.AddIndex(index with
        {
            Options = [new StatementIndexOption.FillFactor(70), new StatementIndexOption.FillFactor(80)]
        }, null));
    }

    [Fact]
    public void AddIndex_RejectsUnrepresentedStorageOptionsWithSource()
    {
        var builder = CreateBuilder();
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement("CREATE INDEX ix ON items (id)"));
        var source = new SourceRef(103, 10, 80);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            builder.AddIndex(index with { Options = [new StatementIndexOption.PadIndex(true)] }, source));

        Assert.Equal(source, error.ObjectSourceRef);
        Assert.Contains("PAD_INDEX", error.Clause);
    }

    [Theory]
    [InlineData("CREATE INDEX CONCURRENTLY ix ON items (id)", "CONCURRENTLY")]
    public void AddIndex_RejectsConcurrentCreation(string sql, string clause)
    {
        var builder = CreateBuilder();
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement(sql));
        var source = new SourceRef(104, 10, 80);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => builder.AddIndex(index, source));
        Assert.Contains(clause, error.Clause);
        Assert.Equal(source, error.ObjectSourceRef);
    }

    [Theory]
    [InlineData("CREATE INDEX ix ON items (id)", "(id) NULLS NOT DISTINCT", "nonunique index")]
    [InlineData("CREATE INDEX ix ON items USING HASH (id)", "(id) WITH (deduplicate_items = OFF)", "storage parameters")]
    [InlineData("CREATE INDEX ix ON items USING GIN (id)", "(id) WITH (fillfactor = 70)", "storage parameters")]
    public void AddIndex_RejectsIncompatibleOptionsOnSuppliedAsts(string sql, string options, string clause)
    {
        var builder = CreateBuilder();
        var index = Assert.IsType<CreateIndex.Standard>(ParseStatement(sql));
        var template = Assert.IsType<CreateIndex.Unique>(ParseStatement($"CREATE UNIQUE INDEX template ON items {options}"));
        var source = new SourceRef(105, 10, 80);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            builder.AddIndex(index with { PgOptions = template.PgOptions, Options = template.Options }, source));
        Assert.Contains(clause, error.Clause);
        Assert.Equal(source, error.ObjectSourceRef);
    }

    [Fact]
    public void PendingPartitions_RejectUnsupportedTableOptions()
    {
        var builder = CreateBuilder();
        var statement = Assert.IsType<CreateTable>(ParseStatement("CREATE TABLE items PARTITION OF parent DEFAULT"));

        Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            builder.ApplyCreateTable(statement with { TableOptions = [new TestTableOption()] }));
    }

    private static PgTable ToTable(PgTableBuilder builder)
    {
        var config = PgTestConfig.GetTestConfig();
        var normalizer = new PgComponentNormalizer(config);
        var manager = new PgTypeResolutionManager(config, [], [], [], normalizer, new SourceManager());
        return builder.ToTable(manager, CreateTypeDefaultsResolver(manager, normalizer));
    }

    private static PgTypeDefaultsResolver CreateTypeDefaultsResolver(PgTypeResolutionManager manager, ComponentNormalizer normalizer)
    {
        var config = PgTestConfig.GetTestConfig();
        return new PgTypeDefaultsResolver(config, manager, [with(config.NameHandling)],
            normalizer, new SourceManager());
    }

    private static PgTableBuilder CreateBuilder(SourceRef? sourceRef = null, ComponentNormalizer? componentNormalizer = null)
    {
        SourceRef tableSource = sourceRef ?? new SourceRef(0, 0, 0);
        ComponentNormalizer normalizer = componentNormalizer ?? new PgComponentNormalizer(PgTestConfig.GetTestConfig());
        ObjectIdentifier tableName = normalizer.NormalizeObjectIdentifier(ObjectIdentifier.FromStrings("catalog", "public", "items"));
        var registry = new RelationNameRegistry();
        registry.Register(tableName.ToSimpleIdentifier(), tableName.Schema, tableSource);
        return new PgTableBuilder(tableName,
            NameHandling.Postgres, normalizer, PgTestConfig.GetTestConfig().AttributeDefaults,
            PgTestConfig.GetTestConfig().ServerDefaults, new PgExpressionNormalizer(PgTestConfig.GetTestConfig(), normalizer),
            registry.Register, tableSource);
    }

    private sealed class RelationNameRegistry()
        : PgDefinitionBuilder(PgTestConfig.GetTestConfig(), new SourceManager(), NullLogger<PgDefinitionBuilder>.Instance)
    {
        public ObjectNameAndHandle Register(Identifier name, SchemaIdentifier schema, SourceRef sourceRef)
        {
            return RegisterRelationName(name, schema, sourceRef);
        }
    }

    private sealed class DefaultValueNormalizer(Value normalizedValue)
        : ComponentNormalizer(QuoteStyle.Ansi, new FunctionNameProvider(), NameHandling.Postgres)
    {
        public override Value NormalizeValue(Value value)
        {
            return normalizedValue;
        }
    }

    private record TestSequenceOption : PgStatementSequenceOption
    {
        public override string DuplicateCheckKey => "TEST";

        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("TEST");
        }
    }

    private record TestTableOption : StatementTableOption
    {
        public override string DuplicateCheckKey
        {
            get
            {
                return "test";
            }
        }

        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("TEST");
        }
    }
}
