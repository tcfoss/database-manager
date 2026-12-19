using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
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

    private static ObjectHandle Handle(PgConfig config, string schema, string name)
    {
        return ObjectHandle.Create(
            ObjectIdentifier.FromStrings(config.CatalogName, schema, name, config.QuoteStyle),
            config.NameHandling);
    }
}
