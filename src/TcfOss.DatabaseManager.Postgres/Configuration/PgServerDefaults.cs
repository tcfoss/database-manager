using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Postgres.Configuration;

public record PgServerDefaults
{
    public required bool Float8PassByValue { get; init; }
    public required Identifier TableAccessMethod { get; init; }
    public required Identifier CatalogTablespace { get; init; }
    // Null represents an empty default_tablespace setting, retaining PostgreSQL's inheritance rules.
    public required Identifier? Tablespace { get; init; }
    public required string DatabaseEncoding { get; init; }
    public required string DatabaseCollation { get; init; }
    public required string DatabaseCharacterType { get; init; }
    public PgOperatorClassCatalog OperatorClasses { get; init; } = PgOperatorClassCatalog.Empty;
}
