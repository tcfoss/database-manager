namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

public static class RelationKind
{
    public const char Table = 'r';
    public const char PartitionedTable = 'p';
    public const char View = 'v';
    public const char MaterializedView = 'm';

    public const char CompositeType = 'c';

    public const char Sequence = 'S';

    public const char Index = 'i';
    public const char PartitionedIndex = 'I';
}
