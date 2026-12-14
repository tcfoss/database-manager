namespace TcfOss.DatabaseManager.Postgres.Configuration.Attributes;

/// <summary>PostgreSQL <c>pg_type.typtype</c> codes.</summary>
public static class TypeKind
{
    public const string Base = "b";
    public const string Composite = "c";
    public const string Domain = "d";
    public const string Enum = "e";
    public const string Multirange = "m";
    public const string Range = "r";
}
