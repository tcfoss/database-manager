using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;

namespace TcfOss.DatabaseManager.Postgres.Configuration;

public record PgConfig : ConfigWithSchemaMapsBase<PgSchemaMapping>
{
    public required Version Version { get; init; }
    public required PgServerDefaults ServerDefaults { get; init; }
    public PgAttributeDefaults AttributeDefaults { get; init; } = new();
    public required PgDatabaseCredentials DatabaseCredentials { get; init; }
    public string ConnectionString => DatabaseCredentials.ConnectionString;

    /// <summary>
    /// The effective schema search path. As in PostgreSQL, <c>pg_catalog</c> is searched first unless it is listed
    /// explicitly, so assigning a path without it prepends it.
    /// </summary>
    public SqlValueList<Identifier> SearchPath
    {
        get;
        init
        {
            field = WithImplicitCatalog(value);
        }
    } = [new("pg_catalog"), new("public")];

    public required string CatalogName { get; init; }

    /// <summary>The normalized role that owns objects whose definitions do not declare an owner.</summary>
    public Identifier? DefaultOwner { get; init; }

    private static SqlValueList<Identifier> WithImplicitCatalog(SqlValueList<Identifier> searchPath)
    {
        if (searchPath.Any(schema =>
                schema.Name == "pg_catalog"
                || schema.QuoteStyle == QuoteStyle.None && string.Equals(schema.Name, "pg_catalog", StringComparison.OrdinalIgnoreCase)))
        {
            return searchPath;
        }
        return [new Identifier("pg_catalog"), .. searchPath];
    }
}
