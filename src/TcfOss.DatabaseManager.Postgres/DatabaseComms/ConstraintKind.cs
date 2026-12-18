namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

internal static class ConstraintKind
{
    public const char PrimaryKey = 'p';
    public const char Unique = 'u';
    public const char ForeignKey = 'f';
    public const char Check = 'c';
    public const char NotNull = 'n';
    public const char Exclusion = 'x';
}
