namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>
/// The OIDs of the system tables that <c>pg_depend</c> and <c>pg_description</c> use as class IDs.
/// They are fixed across PostgreSQL versions.
/// </summary>
public static class PgSystemTableIds
{
    public const uint DataType = 1247;
    public const uint Routine = 1255;
    public const uint Relation = 1259;
    public const uint Constraint = 2606;
    public const uint AttributeDefault = 2604;
    public const uint Schema = 2615;
    public const uint Trigger = 2620;
    public const uint Extension = 3079;
    public const uint Collation = 3456;
}
