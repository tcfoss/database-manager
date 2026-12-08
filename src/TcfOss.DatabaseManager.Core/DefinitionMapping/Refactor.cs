using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Core.DefinitionMapping;

public closed record Refactor(string UniqueId, SchemaIdentifier SchemaId)
{
    public sealed record TableRename(string UniqueId, SchemaIdentifier SchemaId, ObjectIdentifier OldName, ObjectIdentifier NewName) : Refactor(UniqueId, SchemaId);

    public sealed record ColumnRename(string UniqueId, SchemaIdentifier SchemaId, ColumnIdentifier OldName, ColumnIdentifier NewName) : Refactor(UniqueId, SchemaId);
}
