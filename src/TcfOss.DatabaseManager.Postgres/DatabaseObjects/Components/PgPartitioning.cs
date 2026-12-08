using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public record PgPartitioning(PgPartitionStrategy Strategy, SqlValueList<PgPartitionKey> Keys)
{
    public PgPartitionBy ToStatementPartitionBy()
    {
        return new PgPartitionBy(Strategy, [.. Keys]);
    }
}
