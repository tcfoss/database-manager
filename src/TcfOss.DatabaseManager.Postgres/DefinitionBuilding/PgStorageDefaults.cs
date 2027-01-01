using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

/// <summary>The access methods and tablespaces PostgreSQL assigns to relations declared without them.</summary>
public static class PgStorageDefaults
{
    /// <param name="parent">The partitioned table, when the table is declared as a partition.</param>
    public static Identifier? GetTableAccessMethod(PgServerDefaults defaults, bool partitioned, PgTable? parent = null)
    {
        return parent?.AccessMethod ?? (partitioned ? null : defaults.TableAccessMethod);
    }

    /// <param name="parent">The partitioned table, when the table is declared as a partition.</param>
    public static Identifier? GetTableTablespace(PgServerDefaults defaults, bool partitioned, PgTable? parent = null)
    {
        return parent?.Tablespace ?? defaults.Tablespace ?? (partitioned ? null : defaults.CatalogTablespace);
    }

    public static Identifier GetMaterializedViewAccessMethod(PgServerDefaults defaults)
    {
        return defaults.TableAccessMethod;
    }

    public static Identifier GetMaterializedViewTablespace(PgServerDefaults defaults)
    {
        return defaults.Tablespace ?? defaults.CatalogTablespace;
    }

    /// <summary>The tablespace of a standalone index; constraint-backing indexes leave it unset.</summary>
    public static Identifier GetIndexTablespace(PgServerDefaults defaults)
    {
        return defaults.Tablespace ?? defaults.CatalogTablespace;
    }

    internal static Identifier? OmitIfDefault(Identifier? value, Identifier? defaultValue)
    {
        return value != null && string.Equals(value.Name, defaultValue?.Name, StringComparison.Ordinal) ? null : value;
    }
}
