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

    public static DifferFormatManager GetDifferFormatManager()
    {
        var config = GetTestConfig();
        return new DifferFormatManager
        {
            QuoteStyle = config.QuoteStyle,
            AttributeDefaults = config.AttributeDefaults,
            Formatting = new DifferFormattingSettings { OmitModifiersIfDefault = false }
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
