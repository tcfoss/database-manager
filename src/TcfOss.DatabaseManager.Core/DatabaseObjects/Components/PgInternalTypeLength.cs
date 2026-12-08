using TcfOss.DatabaseManager.Core.IO;

namespace TcfOss.DatabaseManager.Core.DatabaseObjects.Components;

public abstract record PgInternalTypeLength : IWriteSql
{
    public abstract void ToSql(SqlTextWriter writer);

    public record Variable : PgInternalTypeLength
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("VARIABLE");
        }
    }

    public record Fixed(uint Value) : PgInternalTypeLength
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write(Value);
        }
    }
}
