using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Core.Statements;

/// <summary>A PostgreSQL <c>CREATE COLLATION</c> statement.</summary>
public closed record CreateCollation(ObjectName Name) : Statement, ICreateStatement
{
    public bool IfNotExists { get; init; }

    public override void ToSql(SqlTextWriter writer)
    {
        writer.Write("CREATE ");
        WriteHeader(writer);
        Name.ToSql(writer);
        WriteBody(writer);
    }

    public override void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        Meta.FormatPreNonSql(writer, manager);
        writer.WriteSqlI("CREATE ");
        WriteHeader(writer);
        Name.FormatSql(writer, manager);
        WriteBody(writer);
        Meta.FormatPostNonSql(writer, manager);
    }

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        return [];
    }

    protected abstract void WriteBody(SqlTextWriter writer);

    private void WriteHeader(SqlTextWriter writer)
    {
        writer.Write("COLLATION ");
        if (IfNotExists)
        {
            writer.Write("IF NOT EXISTS ");
        }
    }

    /// <summary>A collation defined by an explicit option list.</summary>
    public record Defined(ObjectName Name, SqlValueList<PgStatementCollationOption> Options) : CreateCollation(Name)
    {
        protected override void WriteBody(SqlTextWriter writer)
        {
            writer.WriteSql($" ({Options})");
        }
    }

    /// <summary>A collation that copies the settings of <paramref name="Source"/> when created.</summary>
    public record Copy(ObjectName Name, ObjectName Source) : CreateCollation(Name)
    {
        /// <summary>Whether the source is written as <c>(FROM = source)</c> rather than <c>FROM source</c>.</summary>
        public bool UseDefinitionList { get; init; }

        protected override void WriteBody(SqlTextWriter writer)
        {
            if (UseDefinitionList)
            {
                writer.WriteSql($" (FROM = {Source})");
            }
            else
            {
                writer.WriteSql($" FROM {Source}");
            }
        }
    }
}
