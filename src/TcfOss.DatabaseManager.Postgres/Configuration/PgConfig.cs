using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;

namespace TcfOss.DatabaseManager.Postgres.Configuration;

public record PgConfig : ConfigWithSchemaMapsBase<PgSchemaMapping>
{
    public required Version Version { get; init; }
    public required PgServerDefaults ServerDefaults { get; init; }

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

    private static SqlValueList<Identifier> WithImplicitCatalog(SqlValueList<Identifier> searchPath)
    {
        if (searchPath.Any(schema => Handle.GetNamePart(schema, NameHandling.Postgres) == "pg_catalog"))
        {
            return searchPath;
        }
        return [new Identifier("pg_catalog"), .. searchPath];
    }
}
