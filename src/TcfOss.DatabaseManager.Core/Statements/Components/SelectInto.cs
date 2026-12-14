using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;

namespace TcfOss.DatabaseManager.Core.Statements.Components;

public closed record SelectInto() : IWriteSql
{
    public abstract void ToSql(SqlTextWriter writer);
    public virtual void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        writer.Write(manager.Indent);
        ToSql(writer);
    }
    public virtual IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        return [];
    }

    public sealed record SelectIntoTable(ObjectName Name) : SelectInto
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.WriteSql($"INTO {Name}");
        }

        public override void FormatSql(SqlTextWriter writer, FormatManager manager)
        {
            writer.WriteSqlI("INTO ");
            Name.FormatSql(writer, manager);
        }
    }

    public sealed record SelectIntoVariables(SqlValueList<Identifier> Variables) : SelectInto
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.WriteSql($"INTO {Variables}");
        }

        public override void FormatSql(SqlTextWriter writer, FormatManager manager)
        {
            writer.WriteSqlI("INTO ");
            for (int i = 0; i < Variables.Count; i++)
            {
                Variables[i].FormatSql(writer, manager);
                if (i < Variables.Count - 1)
                {
                    writer.Write(", ");
                }
            }
        }
    }

    public sealed record PgVariables(SqlValueList<ObjectName> Targets) : SelectInto
    {
        public bool Strict { get; init; }

        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write(Strict ? "INTO STRICT " : "INTO ");
            writer.WriteDelimited(Targets);
        }

        public override void FormatSql(SqlTextWriter writer, FormatManager manager)
        {
            writer.WriteSqlI(Strict ? "INTO STRICT " : "INTO ");
            writer.FormatDelimited(Targets, manager);
        }

        public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
        {
            return context.GetLocalTargetReferences(Targets);
        }
    }

    public sealed record SelectIntoFile(string FilePath) : SelectInto
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.WriteSql($"INTO OUTFILE '{FilePath}'");
        }
    }
}
