namespace TcfOss.DatabaseManager.Postgres.Configuration.Attributes;

/// <summary>PostgreSQL <c>pg_type.typtype</c> codes.</summary>
public static class TypeKind
{
    public const char Base = 'b';
    public const char Composite = 'c';
    public const char Domain = 'd';
    public const char Enum = 'e';
    public const char Multirange = 'm';
    public const char Range = 'r';
}
