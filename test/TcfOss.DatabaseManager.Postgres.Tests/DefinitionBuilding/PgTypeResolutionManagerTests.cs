using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Core.Tests.ParserTests;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgTypeResolutionManagerTests : ParserTestsBase<PgLexer, PgParser>
{
    [Theory]
    [InlineData("mood", "app", "mood")]
    [InlineData("MOOD", "app", "mood")]
    [InlineData("public.mood", "public", "mood")]
    [InlineData("catalog.app.mood", "app", "mood")]
    [InlineData("\"App\".\"Mood\"", "App", "Mood")]
    public void Resolve_HonorsSearchPathAndQuotedNames(string sql, string expectedSchema, string expectedName)
    {
        var config = CreateConfig();
        var names = new Dictionary<ObjectHandle, ObjectIdentifier>
        {
            [new ObjectHandle("catalog", "app", "mood", PgNameScopes.Type)] = ObjectIdentifier.FromStrings("catalog", "app", "mood"),
            [new ObjectHandle("catalog", "public", "mood", PgNameScopes.Type)] = ObjectIdentifier.FromStrings("catalog", "public", "mood"),
            [new ObjectHandle("catalog", "App", "Mood", PgNameScopes.Type)] = ObjectIdentifier.FromStrings("catalog", "App", "Mood", QuoteStyle.Ansi),
        };
        var manager = CreateManager(config, names);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState(sql));

        var resolved = Assert.IsType<PgDataType.Custom>(manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog)));

        Assert.Equal(expectedSchema, resolved.Name.Schema.Name);
        Assert.Equal(expectedName, resolved.Name.Name);
    }

    [Fact]
    public void Resolve_PreservesBuiltInType()
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        var dataType = new DataType.Text();

        DataType resolved = manager.Resolve(dataType, new SchemaIdentifier("public", config.Catalog));

        Assert.Same(dataType, resolved);
    }

    [Fact]
    public void Resolve_RejectsMissingTypes()
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState("missing"));

        var exception = Assert.Throws<SqlSyntaxException.TypeNotFound>(() => manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog)));
        Assert.Equal("missing", exception.TypeName.Values[0].Name);
        Assert.Equal(new[] { "pg_catalog", "app", "public" }, exception.SearchedSchemas.Select(schema => schema.Name));
        Assert.Equal("Syntax Error: The type 'missing' could not be resolved. Searched schemas: [catalog.pg_catalog, catalog.app, catalog.public].", exception.Message);
    }

    [Theory]
    [InlineData("mood")]
    [InlineData("app.mood")]
    [InlineData("other_catalog.app.mood")]
    [InlineData("\"Mood\"")]
    public void Resolve_DoesNotGuessMissingSchemaCatalogOrQuotedName(string sql)
    {
        var config = CreateConfig() with { SearchPath = [new Identifier("absent")] };
        var names = new Dictionary<ObjectHandle, ObjectIdentifier>
        {
            [new ObjectHandle("catalog", "public", "mood", PgNameScopes.Type)] = ObjectIdentifier.FromStrings("catalog", "public", "mood")
        };
        var manager = CreateManager(config, names);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState(sql));

        Assert.Throws<SqlSyntaxException.TypeNotFound>(() => manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog)));
    }

    [Fact]
    public void Resolve_FallsThroughAbsentSearchPathEntries()
    {
        var config = CreateConfig();
        var names = new Dictionary<ObjectHandle, ObjectIdentifier>
        {
            [new ObjectHandle("catalog", "public", "mood", PgNameScopes.Type)] = ObjectIdentifier.FromStrings("catalog", "public", "mood")
        };
        var manager = CreateManager(config, names);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState("mood"));

        var resolved = Assert.IsType<PgDataType.Custom>(manager.Resolve(reference, new SchemaIdentifier("other", config.Catalog)));

        Assert.Equal("public", resolved.Name.Schema.Name);
    }

    [Fact]
    public void Resolve_PreservesQuotedSearchPathSchema()
    {
        var config = CreateConfig() with { SearchPath = [new Identifier("App", QuoteStyle.Ansi)] };
        var names = new Dictionary<ObjectHandle, ObjectIdentifier>
        {
            [new ObjectHandle("catalog", "App", "mood", PgNameScopes.Type)] = ObjectIdentifier.FromStrings("catalog", "App", "mood", QuoteStyle.Ansi)
        };
        var manager = CreateManager(config, names);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState("mood"));

        var resolved = Assert.IsType<PgDataType.Custom>(manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog)));

        Assert.Equal("App", resolved.Name.Schema.Name);
    }

    [Fact]
    public void Resolve_EmptySearchPathDoesNotImplicitlySearchOwnerSchema()
    {
        var config = CreateConfig() with { SearchPath = [] };
        var names = new Dictionary<ObjectHandle, ObjectIdentifier>
        {
            [new ObjectHandle("catalog", "public", "mood", PgNameScopes.Type)] = ObjectIdentifier.FromStrings("catalog", "public", "mood")
        };
        var manager = CreateManager(config, names);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState("mood"));

        var exception = Assert.Throws<SqlSyntaxException.TypeNotFound>(() => manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog)));
        Assert.Equal("pg_catalog", Assert.Single(exception.SearchedSchemas).Name);
        Assert.Contains("Searched schemas: [catalog.pg_catalog]", exception.Message);
    }

    [Theory]
    [InlineData("app.missing", "catalog", "app")]
    [InlineData("\"App\".\"Missing\"", "catalog", "App")]
    [InlineData("other_catalog.other.missing", "other_catalog", "other")]
    public void Resolve_QualifiedMissingTypeReportsOnlyTheExplicitSchema(string sql, string catalog, string schema)
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState(sql));

        var exception = Assert.Throws<SqlSyntaxException.TypeNotFound>(() => manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog)));

        Assert.Equal(sql, exception.TypeName.ToSql());
        SchemaIdentifier searched = Assert.Single(exception.SearchedSchemas);
        Assert.Equal(catalog, searched.Catalog.Name);
        Assert.Equal(schema, searched.Name);
        Assert.Equal(Assert.IsType<DataTypeReference.Named>(reference).Name.Values[^2].QuoteStyle, searched.QuoteStyle);
        Assert.Equal(0, exception.ObjectSourceRef?.Start);
        Assert.Equal(sql.Length, exception.ObjectSourceRef?.End);
    }

    [Theory]
    [InlineData("INT[]")]
    [InlineData("INT[][]")]
    [InlineData("INT[3][4]")]
    [InlineData("INT ARRAY")]
    [InlineData("INT ARRAY[4]")]
    public void Resolve_ArraysIgnoreDeclaredSizesAndDimensions(string sql)
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState(sql));

        var resolved = Assert.IsType<PgDataType.Array>(manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog)));

        Assert.IsType<DataType.Int>(resolved.ElementType);
        Assert.Equal(DataTypeClass.Array, resolved.Class);
        Assert.Equal("INT[]", resolved.ToSql());
        Assert.Equal(new PgDataType.Array(new DataType.Int()), resolved);
    }

    [Fact]
    public void Resolve_ArrayElementsUseTheConfiguredSearchPath()
    {
        var config = CreateConfig();
        var manager = CreateManager(config, new Dictionary<ObjectHandle, ObjectIdentifier>
        {
            [new ObjectHandle("catalog", "app", "mood", PgNameScopes.Type)] = ObjectIdentifier.FromStrings("catalog", "app", "mood")
        });
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState("mood[][]"));

        var resolved = Assert.IsType<PgDataType.Array>(manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog)));

        Assert.Equal("app", Assert.IsType<PgDataType.Custom>(resolved.ElementType).Name.Schema.Name);
        Assert.Equal("\"app\".\"mood\"[]", resolved.ToSql());
    }

    [Fact]
    public void Resolve_UsesCurrentConfiguredSearchPathForLookupAndDiagnostics()
    {
        var config = CreateConfig();
        var manager = CreateManager(config, new Dictionary<ObjectHandle, ObjectIdentifier>
        {
            [new ObjectHandle("catalog", "app", "mood", PgNameScopes.Type)] = ObjectIdentifier.FromStrings("catalog", "app", "mood"),
            [new ObjectHandle("catalog", "public", "mood", PgNameScopes.Type)] = ObjectIdentifier.FromStrings("catalog", "public", "mood")
        });
        var activeSchema = new SchemaIdentifier("public", config.Catalog);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState("mood"));
        Assert.Equal("app", Assert.IsType<PgDataType.Custom>(manager.Resolve(reference, activeSchema)).Name.Schema.Name);

        config.SearchPath[1] = new Identifier("Missing", QuoteStyle.Ansi);

        Assert.Equal("public", Assert.IsType<PgDataType.Custom>(manager.Resolve(reference, activeSchema)).Name.Schema.Name);
        DataTypeReference missing = new PgParser().DataTypeParser.ParseDataTypeReference(GetState("missing"));
        var exception = Assert.Throws<SqlSyntaxException.TypeNotFound>(() => manager.Resolve(missing, activeSchema));
        Assert.Equal(["pg_catalog", "Missing", "public"], exception.SearchedSchemas.Select(schema => schema.Name));
        Assert.Equal(QuoteStyle.Ansi, exception.SearchedSchemas[1].QuoteStyle);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Resolve_MissingTypeUsesNameLocationOrStatementFallback(bool hasNameSource, bool hasStatementSource)
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        SourceRef? nameSource = hasNameSource ? new SourceRef(0, 5, 12) : null;
        SourceRef? statementSource = hasStatementSource ? new SourceRef(49, 0, 20) : null;
        var reference = new DataTypeReference.Named(new ObjectName(new Identifier("missing") { Source = nameSource }));

        var exception = Assert.Throws<SqlSyntaxException.TypeNotFound>(() => manager.Resolve(reference,
            new SchemaIdentifier("public", config.Catalog), statementSource));

        SourceRef? expected = nameSource is { } location && statementSource is { } statement
            ? location with { SourceId = statement.SourceId } : statementSource;
        Assert.Equal(expected, exception.ObjectSourceRef);
    }

    [Theory]
    [InlineData("pg_catalog.int4", "INT")]
    [InlineData("pg_catalog.\"int4\"", "INT")]
    [InlineData("\"int4\"", "INT")]
    [InlineData("pg_catalog._int4", "INT[]")]
    [InlineData("_int4", "INT[]")]
    [InlineData("pg_catalog._timestamptz", "TIMESTAMP WITH TIME ZONE[]")]
    [InlineData("pg_catalog.int4range", "INT4RANGE")]
    [InlineData("pg_catalog._int4multirange", "INT4MULTIRANGE[]")]
    [InlineData("pg_catalog.bpchar", "BPCHAR")]
    public void Resolve_CatalogBuiltInNamesAndArraysMatchSqlTypes(string sql, string expected)
    {
        var config = CreateConfig() with { SearchPath = [] };
        var manager = CreateManager(config);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState(sql));

        DataType type = manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog));

        Assert.Equal(expected, type.ToSql());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resolve_PgCatalogIsImplicitlyFirstButHonorsExplicitSearchPathPosition(bool catalogExplicit)
    {
        var config = CreateConfig() with
        {
            SearchPath = catalogExplicit ? [new Identifier("app"), new Identifier("pg_catalog")] : [new Identifier("app")]
        };
        ObjectIdentifier name = ObjectIdentifier.FromStrings("catalog", "app", "_int4");
        var manager = CreateManager(config, new Dictionary<ObjectHandle, ObjectIdentifier>
        {
            [ObjectHandle.Create(name, config.NameHandling, PgNameScopes.Type)] = name
        });
        var reference = new DataTypeReference.Named(new ObjectName(new Identifier("_int4")));

        DataType resolved = manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog));

        if (catalogExplicit)
        {
            Assert.Equal(name.Strings, Assert.IsType<PgDataType.Custom>(resolved).Name.Strings);
        }
        else
        {
            Assert.IsType<DataType.Int>(Assert.IsType<PgDataType.Array>(resolved).ElementType);
        }
    }

    [Fact]
    public void Config_SearchPathIncludesImplicitCatalogUnlessListed()
    {
        PgConfig config = CreateConfig();
        var folded = new Identifier("PG_CATALOG");
        var quoted = new Identifier("PG_CATALOG", QuoteStyle.Ansi);

        Assert.Equal(["pg_catalog"], (config with { SearchPath = [] }).SearchPath.Select(schema => schema.Name));
        Assert.Equal(["pg_catalog", "app"], (config with { SearchPath = [new Identifier("app")] }).SearchPath.Select(schema => schema.Name));
        Assert.Equal([new Identifier("app"), folded], (config with { SearchPath = [new Identifier("app"), folded] }).SearchPath);
        Assert.Equal(["pg_catalog", "app", "PG_CATALOG"],
            (config with { SearchPath = [new Identifier("app"), quoted] }).SearchPath.Select(schema => schema.Name));
    }

    [Theory]
    [InlineData("public._int4")]
    [InlineData("other_catalog.pg_catalog._int4")]
    [InlineData("pg_catalog.\"INT4\"")]
    [InlineData("pg_catalog._int4[]")]
    public void Resolve_DoesNotInventBuiltInCatalogAliasesOrArraysOfArrays(string sql)
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseDataTypeReference(GetState(sql));

        Assert.Throws<SqlSyntaxException.TypeNotFound>(() => manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog)));
    }

    [Fact]
    public void Resolve_PreservesAlreadyResolvedArrayTypes()
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        var type = new PgDataType.Array(new DataType.Int());

        DataType resolved = manager.Resolve(type, new SchemaIdentifier("public", config.Catalog));

        Assert.Same(type, resolved);
    }

    [Fact]
    public void Resolve_RejectsAlreadyResolvedArrayElementTypes()
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        var source = new SourceRef(17, 5, 20);
        var element = new DataTypeReference.BuiltIn(new PgDataType.Array(new DataType.Int()));
        var reference = new DataTypeReference.Array(element, [new(null)]);

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog), source));

        Assert.Equal(source, exception.ObjectSourceRef);
        Assert.Contains(reference.ToSql(), exception.Message);
    }

    [Fact]
    public void Resolve_RejectsAlreadyResolvedShellArrayElements()
    {
        var config = CreateConfig();
        var normalizer = new PgComponentNormalizer(config);
        ObjectIdentifier name = normalizer.NormalizeObjectIdentifier(ObjectIdentifier.FromStrings("catalog", "app", "pending"));
        ObjectHandle handle = ObjectHandle.Create(name, config.NameHandling, PgNameScopes.Type);
        var declarationSource = new SourceRef(17, 0, 20);
        var shell = Assert.IsType<CreateType.PgShell>(ParseStatement("CREATE TYPE app.pending"));
        var manager = new PgTypeResolutionManager(config, [],
            new Dictionary<ObjectHandle, Declaration<CreateType>>
            {
                [handle] = new(name, shell, declarationSource)
            }, [], normalizer, new SourceManager());
        var source = new SourceRef(18, 5, 20);
        var reference = new DataTypeReference.Array(new PgDataType.Custom(name), [new(null)]);

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog), source));

        Assert.Equal(source, exception.ObjectSourceRef);
        Assert.Contains(reference.ToSql(), exception.Message);
    }

    [Theory]
    [InlineData("ANYELEMENT[]", typeof(SqlSyntaxException.UnsupportedDialectClause))]
    [InlineData("ANYARRAY[]", typeof(SqlSyntaxException.UnsupportedDialectClause))]
    [InlineData("pg_catalog.anycompatiblearray[]", typeof(SqlSyntaxException.TypeNotFound))]
    [InlineData("pg_catalog._record[]", typeof(SqlSyntaxException.TypeNotFound))]
    [InlineData("pg_catalog._cstring[]", typeof(SqlSyntaxException.TypeNotFound))]
    public void Resolve_DoesNotInventPseudoTypeArrays(string sql, Type errorType)
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseRoutineDataTypeReference(GetState(sql));
        var source = new SourceRef(19, 0, sql.Length);

        Exception exception = Assert.Throws(errorType, () => manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog), source));

        Assert.Equal(19, Assert.IsType<SourcedException>(exception, exactMatch: false).ObjectSourceRef?.SourceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resolve_RejectsAlreadyResolvedArraysOfPolymorphicPseudoTypes(bool nested)
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        var source = new SourceRef(20, 0, 10);
        var type = new PgDataType.Array(new PgDataType.PseudoType(PgPseudoType.AnyElement));
        if (nested)
        {
            type = new PgDataType.Array(type);
        }

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            manager.Resolve(type, new SchemaIdentifier("public", config.Catalog), source));

        Assert.Equal(source, exception.ObjectSourceRef);
    }

    [Fact]
    public void Resolve_RejectsAnchoredTypesWithoutRoutineContext()
    {
        var config = CreateConfig();
        var manager = CreateManager(config);
        var source = new SourceRef(21, 0, 20);
        DataTypeReference reference = new PgParser().DataTypeParser.ParseRoutineDataTypeReference(GetState("app.items.id%TYPE"));

        var exception = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            manager.Resolve(reference, new SchemaIdentifier("public", config.Catalog), source));

        Assert.Equal(source, exception.ObjectSourceRef);
        Assert.Contains(reference.ToSql(), exception.Message);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void RoutineTypeOf_PreservesAvailableSourceWhenOneLocationIsAbsent(bool referenceSource, bool callerSource)
    {
        var config = CreateConfig();
        var resolver = new PgRoutineTypeResolver(config, CreateManager(config), [], []);
        SourceRef? location = referenceSource ? new SourceRef(3, 10, 20) : null;
        SourceRef? caller = callerSource ? new SourceRef(4, 0, 100) : null;
        var reference = new DataTypeReference.PgTypeOf(new ObjectName([
            new Identifier("missing") { Source = location },
            new Identifier("id") { Source = location }
        ]));

        var error = Assert.Throws<SqlSyntaxException.TypeOfRelationNotFound>(() =>
            resolver.Resolve(reference, new SchemaIdentifier("public", config.Catalog), caller));
        Assert.Equal(location ?? caller, error.ObjectSourceRef);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void RoutineTypeOf_RejectsUnsupportedAnchorsAtTheRoutineResolverBoundary(int count)
    {
        var config = CreateConfig();
        var resolver = new PgRoutineTypeResolver(config, CreateManager(config), [], []);
        var reference = new DataTypeReference.PgTypeOf(new ObjectName(
            [.. Enumerable.Range(0, count).Select(index => new Identifier("part" + index))]));
        var source = new SourceRef(31, 0, 20);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() =>
            resolver.Resolve(reference, new SchemaIdentifier("public", config.Catalog), source));
        Assert.Equal(source, error.ObjectSourceRef);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NormalizeIdentityType_RemovesTemporalPrecisionAndDefaultsAnUnspecifiedTimeZone(bool timestamp)
    {
        DataType type = timestamp ? new PgDataType.PgTimestamp(3) : new PgDataType.PgTime(3);

        DataType normalized = PgRoutineIdentityBuilder.NormalizeIdentityType(type);

        if (timestamp)
        {
            Assert.Equal(new PgDataType.PgTimestamp(null, false), normalized);
        }
        else
        {
            Assert.Equal(new PgDataType.PgTime(null, false), normalized);
        }
        Assert.NotEqual(type, normalized);
    }

    private static PgTypeResolutionManager CreateManager(PgConfig config, Dictionary<ObjectHandle, ObjectIdentifier>? names = null)
    {
        var normalizer = new PgComponentNormalizer(config);
        Dictionary<ObjectHandle, ObjectIdentifier> tableNames = names?.ToDictionary(
            entry => entry.Key, entry => normalizer.NormalizeObjectIdentifier(entry.Value)) ?? [];
        return new PgTypeResolutionManager(config, tableNames, [], [], normalizer, new SourceManager());
    }

    private static PgConfig CreateConfig()
    {
        return PgTestConfig.GetTestConfig(searchPath: [new Identifier("app"), new Identifier("public")]);
    }
}
