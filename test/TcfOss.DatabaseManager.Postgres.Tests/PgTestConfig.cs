using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.Tests;

public static class PgTestConfig
{
    public static Identifier DefaultOwner => new("postgres", QuoteStyle.None);

    public static DifferFormatManager GetDifferFormatManager(bool omitModifiersIfDefault = false, bool includeServerDefaults = false)
    {
        var config = GetTestConfig();
        return new DifferFormatManager
        {
            QuoteStyle = config.QuoteStyle,
            AttributeDefaults = config.AttributeDefaults,
            Formatting = new DifferFormattingSettings { OmitModifiersIfDefault = omitModifiersIfDefault },
            PgServerDefaults = includeServerDefaults ? config.ServerDefaults : null
        };
    }

    public static PgConfig GetTestConfig(SqlValueList<Identifier>? searchPath = null, FormattingSettings? formatSettings = null)
    {
        var catalog = new CatalogIdentifier("catalog");
        var config = new PgConfig
        {
            ProjectDirectory = ".",
            Version = new Version(18, 0),
            ServerDefaults = new FallbackDatabaseDefaultLoader(NullLogger.Instance).GetServerDefaults(),
            Schemas =
            {
                {
                    new SchemaIdentifier("schema1", catalog, QuoteStyle.Ansi),
                    new PgSchemaMapping
                    {
                        SchemaName = new SchemaIdentifier("schema1", catalog, QuoteStyle.Ansi),
                        RootPath = "/fake/path/to/schema1",
                        IncludeFilePatterns = ["**/*.sql"],
                        ExcludeFilePatterns = ["**/*badfile.sql"],
                        ExcludeDatabaseObjectNames = ["excluded_table"],
                        Refactors = [],
                    }
                },
                {
                    new SchemaIdentifier("schema2", catalog, QuoteStyle.Ansi),
                    new PgSchemaMapping
                    {
                        SchemaName = new SchemaIdentifier("schema2", catalog, QuoteStyle.Ansi),
                        RootPath = "/fake/path/to/schema2",
                        IncludeFilePatterns = ["**/*.sql"],
                        ExcludeFilePatterns = [],
                        ExcludeDatabaseObjectNames = [],
                        Refactors = [],
                    }
                }
            },
            NameHandling = NameHandling.Postgres,
            QuoteStyle = QuoteStyle.Ansi,
            Catalog = catalog,
            CatalogName = Handle.GetNamePart(catalog, NameHandling.Postgres),
            DatabaseCredentials = new PgDatabaseCredentials
            {
                Hostname = "localhost",
                Port = 5432,
                Username = "postgres",
                ConnectionTimeout = 30,
                SslMode = SslMode.Prefer,
                DatabaseName = "catalog"
            },
            DatabaseAvailable = false,
            ValidationSettings = new ValidationSettings(),
            AttributeDefaults = DefaultSettings.GetAttributeDefaults(),
            NormalizationSettings = DefaultSettings.GetNormalizationDefaults(),
            SearchPath = searchPath ?? [new Identifier("public", QuoteStyle.None)],
            DefaultOwner = DefaultOwner,
            Formatting = formatSettings ?? new FormattingSettings()
        };
        return config;
    }
}
