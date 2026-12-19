using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseComms;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Tests;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgDbDefinitionLoaderTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;

    [Fact]
    public async Task LoadsAllMappedObjectsFromConfiguredSchemas()
    {
        PgConfig config = PgTestConfig.GetTestConfig();
        string[] schemaNames = ["library_catalog", "library_identity", "library_activity"];
        config = config with
        {
            Schemas = schemaNames.ToDictionary(
                name =>
                {
                    var schema = new SchemaIdentifier(name, new CatalogIdentifier(config.CatalogName));
                    return schema;
                },
                name =>
                {
                    var schema = new SchemaIdentifier(name, new CatalogIdentifier(config.CatalogName));
                    return new PgSchemaMapping { SchemaName = schema, RootPath = "." };
                })
        };
        var repo = new PgObjectRepo(_fixture.CreateFactory(), new RecordedDeparsedTextRetriever());
        var loader = new PgDbDefinitionLoader(config, repo, NullLogger<PgDbDefinitionLoader>.Instance);

        PgDefinition definition = await loader.LoadDefinitionAsync(TestContext.Current.CancellationToken);

        Assert.NotEmpty(definition.Tables);
        Assert.NotEmpty(definition.Views);
        Assert.NotEmpty(definition.MaterializedViews);
        Assert.NotEmpty(definition.Sequences);
        Assert.NotEmpty(definition.CustomTypes);
        Assert.NotEmpty(definition.TypeIdentities);
        Assert.NotEmpty(definition.Collations);
        Assert.NotEmpty(definition.Functions);
        Assert.NotEmpty(definition.Procedures);
        Assert.NotEmpty(definition.Triggers);
        Assert.NotEmpty(definition.Comments);

        PgView view = definition.Views[Handle(config, "library_activity", "available_books")];
        Assert.Contains(
            "\"library_catalog\".\"book\"",
            Assert.IsType<Select>(view.NormalizedBody).ToSql());

        PgMaterializedView materializedView =
            definition.MaterializedViews[Handle(config, "library_activity", "book_rental_totals")];
        Assert.Contains(
            "\"library_activity\".\"rental_log\"",
            Assert.IsType<Select>(materializedView.NormalizedBody).ToSql());
    }

    [Fact]
    public async Task ExcludesStoredMetadataTables()
    {
        Assert.NotEmpty(_fixture.ObjectIds(PgSystemTableIds.Relation, "library_catalog", StoredMetadataConstants.TableName));
        var repo = new PgObjectRepo(_fixture.CreateFactory(), new RecordedDeparsedTextRetriever());
        var loader = new PgDbDefinitionLoader(GetLibraryConfig(), repo, NullLogger<PgDbDefinitionLoader>.Instance);

        PgDefinition definition = await loader.LoadDefinitionAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(definition.Tables.Values, table => table.Name.Name == StoredMetadataConstants.TableName);
    }

    [Fact]
    public async Task LoadsOwnersForEveryOwnedObjectKind()
    {
        PgConfig config = PgTestConfig.GetTestConfig();
        config = config with
        {
            Schemas = new[] { "library_catalog", "library_identity", "library_activity" }.ToDictionary(
                name => new SchemaIdentifier(name, new CatalogIdentifier(config.CatalogName)),
                name => new PgSchemaMapping
                {
                    SchemaName = new SchemaIdentifier(name, new CatalogIdentifier(config.CatalogName)),
                    RootPath = "."
                })
        };
        var repo = new PgObjectRepo(_fixture.CreateFactory(), new RecordedDeparsedTextRetriever());
        var loader = new PgDbDefinitionLoader(config, repo, NullLogger<PgDbDefinitionLoader>.Instance);

        PgDefinition definition = await loader.LoadDefinitionAsync(TestContext.Current.CancellationToken);

        (string Name, Identifier? Owner)[] owners =
        [
            .. definition.Tables.Values.Select(table => (table.Name.Name, table.Owner)),
            .. definition.Views.Values.Select(view => (view.Name.Name, view.Owner)),
            .. definition.MaterializedViews.Values.Select(view => (view.Name.Name, view.Owner)),
            .. definition.Sequences.Values.Select(sequence => (sequence.Name.Name, sequence.Owner)),
            .. definition.CustomTypes.Values.Select(type => (type.Name.Name, type.Owner)),
            .. definition.Collations.Values.Select(collation => (collation.Name.Name, collation.Owner)),
            .. definition.Functions.Values.Select(function => (function.Name.Name, function.Owner)),
            .. definition.Procedures.Values.Select(procedure => (procedure.Name.Name, procedure.Owner))
        ];
        Assert.Equal(
            ["accession_code", "accession_number", "employee", "get_late_charge"],
            owners.Where(owner => owner.Owner?.Name == "librarian").Select(owner => owner.Name).Order(StringComparer.Ordinal));
        Assert.All(
            owners.Where(owner => owner.Owner?.Name != "librarian"),
            owner => Assert.Equal(new Identifier("admin", QuoteStyle.None), owner.Owner));
    }

    [Fact]
    public async Task SkipsAndReportsUnsupportedRoutineKinds()
    {
        using var fixture = new PgContextFixture();
        RoutineEntity routine = fixture.Context.Routines.Single(row => row.RoutineId
            == fixture.ObjectId(PgSystemTableIds.Routine, "library_activity", "get_late_charge"));
        routine.RoutineKind = 'a';
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var logger = new TestLogger();
        var loader = new PgDbDefinitionLoader(GetLibraryConfig(),
            new PgObjectRepo(fixture.CreateFactory(), new RecordedDeparsedTextRetriever()), new TypedLogger(logger));

        PgDefinition definition = await loader.LoadDefinitionAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(definition.Functions.Values, function => function.Name.Name == "get_late_charge");
        TestLogger.LogEntry warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains("aggregate", warning.Message, StringComparison.Ordinal);
        Assert.Contains("get_late_charge", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("available_books", "view")]
    [InlineData("book_rental_totals", "materialized view")]
    public async Task ReportsViewsThatCannotBeNormalized(string viewName, string kind)
    {
        uint relationId = _fixture.ObjectId(PgSystemTableIds.Relation, "library_activity", viewName);
        var repo = new PgObjectRepo(_fixture.CreateFactory(), new BrokenViewDeparsedTextRetriever(relationId));
        var loader = new PgDbDefinitionLoader(GetLibraryConfig(), repo, NullLogger<PgDbDefinitionLoader>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => loader.LoadDefinitionAsync(TestContext.Current.CancellationToken));

        Assert.StartsWith($"Failed to normalize PostgreSQL {kind} ", error.Message, StringComparison.Ordinal);
        Assert.Contains(viewName, error.Message, StringComparison.Ordinal);
        Assert.NotNull(error.InnerException);
    }

    private static PgConfig GetLibraryConfig()
    {
        PgConfig config = PgTestConfig.GetTestConfig();
        return config with
        {
            Schemas = new[] { "library_catalog", "library_identity", "library_activity" }.ToDictionary(
                name => new SchemaIdentifier(name, new CatalogIdentifier(config.CatalogName)),
                name => new PgSchemaMapping
                {
                    SchemaName = new SchemaIdentifier(name, new CatalogIdentifier(config.CatalogName)),
                    RootPath = "."
                })
        };
    }

    private static ObjectHandle Handle(PgConfig config, string schema, string name)
    {
        return ObjectHandle.Create(
            ObjectIdentifier.FromStrings(config.CatalogName, schema, name, config.QuoteStyle),
            config.NameHandling);
    }

    private sealed class TypedLogger(TestLogger inner) : ILogger<PgDbDefinitionLoader>
    {
        private readonly TestLogger _inner = inner;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return _inner.BeginScope(state);
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel != LogLevel.Trace && _inner.IsEnabled(logLevel);
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            _inner.Log(logLevel, eventId, state, exception, formatter);
        }
    }

    private sealed class BrokenViewDeparsedTextRetriever(uint relationId) : IRetrieveDeparsedText
    {
        private readonly uint _relationId = relationId;

        public async Task<PgDeparsedText> GetDeparsedTextAsync(
            PgContext context, IReadOnlyCollection<string> schemas, CancellationToken cancellationToken = default)
        {
            PgDeparsedText text = await new RecordedDeparsedTextRetriever().GetDeparsedTextAsync(context, schemas, cancellationToken);
            return text with
            {
                Relations = [.. text.Relations.Select(relation => relation.RelationId == _relationId
                    ? relation with { ViewQuery = " SELECT missing_a, missing_b FROM library_catalog.book" }
                    : relation)]
            };
        }
    }
}
