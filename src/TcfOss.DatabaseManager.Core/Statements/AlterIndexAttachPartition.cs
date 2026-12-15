using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;

namespace TcfOss.DatabaseManager.Core.Statements;

public record AlterIndexAttachPartition(ObjectName Index, ObjectName Partition) : Statement
{
    public override void ToSql(SqlTextWriter writer)
    {
        writer.WriteSql($"ALTER INDEX {Index} ATTACH PARTITION {Partition}");
    }

    public override void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        Meta.FormatPreNonSql(writer, manager);
        writer.Write(manager.Indent);
        writer.Write("ALTER INDEX ");
        Index.FormatSql(writer, manager);
        writer.Write(" ATTACH PARTITION ");
        Partition.FormatSql(writer, manager);
        Meta.FormatPostNonSql(writer, manager);
    }

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        using (context.Enter(ReferencedItemsContext.AlterIndexTarget))
        {
            if (context.CreateObjectRef(Index) is { } index)
            {
                yield return index;
            }
            if (context.CreateObjectRef(Partition) is { } partition)
            {
                yield return partition;
            }
        }
    }
}
