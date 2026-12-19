namespace TcfOss.DatabaseManager.Postgres.Configuration.Attributes;

/// <summary>PostgreSQL <c>pg_type.typcategory</c> codes.</summary>
public static class TypeCategory
{
    public const char Array = 'A';
    public const char Composite = 'C';
    public const char Range = 'R';
    public const char StringTypes = 'S';
    public const char UserDefined = 'U';
}
