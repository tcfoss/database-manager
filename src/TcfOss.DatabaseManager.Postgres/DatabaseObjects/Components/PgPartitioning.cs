using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public sealed record PgPartitioning(PgPartitionStrategy Strategy, SqlValueList<PgPartitionKey> Keys)
{
    public SqlValueList<KeyBinding?> KeyBindings { get; init; } = [];

    public record KeyBinding(DataType DataType, ObjectName? Collation, ObjectName? OperatorClass);

    public bool Equals(PgPartitioning? other)
    {
        return other != null
            && Strategy == other.Strategy
            && KeyBindings.Equals(other.KeyBindings)
            && ComparisonKeys().Equals(other.ComparisonKeys());
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Strategy, KeyBindings, ComparisonKeys());
    }

    private SqlValueList<PgPartitionKey> ComparisonKeys()
    {
        return KeyBindings.Count == 0 ? Keys : [.. Keys.Select((key, index) =>
            key with { OperatorClass = KeyBindings[index]?.OperatorClass ?? key.OperatorClass })];
    }

    public PgPartitionBy ToStatementPartitionBy()
    {
        return new PgPartitionBy(Strategy, [.. Keys]);
    }
}
