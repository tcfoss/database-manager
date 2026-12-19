using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Attributes;

namespace TcfOss.DatabaseManager.Core.Statements;

public record PgAlterObjectOwner(ObjectName Name, PgOwnerObjectKind Kind, Account Owner) : Statement
{
    public bool IfExists { get; init; }

    public override void ToSql(SqlTextWriter writer)
    {
        WritePrefix(writer);
        writer.WriteSql($"{Name} OWNER TO {Owner}");
    }

    public override void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        Meta.FormatPreNonSql(writer, manager);
        writer.Write(manager.Indent);
        WritePrefix(writer);
        Name.FormatSql(writer, manager);
        writer.Write(" OWNER TO ");
        Owner.FormatSql(writer, manager);
        Meta.FormatPostNonSql(writer, manager);
    }

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        ItemRef? item = Kind.Kind switch
        {
            PgOwnerObjectKind.ValueKind.View => context.CreateDeclaredObjectRef(Name, ObjectType.View, ItemType.View),
            PgOwnerObjectKind.ValueKind.Collation => context.CreateDeclaredObjectRef(Name, ObjectType.Collation, ItemType.Collation),
            _ => context.CreateDeclaredObjectRef(Name, ObjectType.Type, ItemType.Type)
        };
        if (item != null)
        {
            yield return item;
        }
    }

    private void WritePrefix(SqlTextWriter writer)
    {
        writer.WriteSql($"ALTER {Kind} ");
        if (IfExists)
        {
            writer.Write("IF EXISTS ");
        }
    }
}
