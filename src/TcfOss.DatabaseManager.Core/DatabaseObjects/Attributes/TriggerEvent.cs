using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;

namespace TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;

public closed record TriggerEvent : IWriteSql
{
    public abstract void ToSql(SqlTextWriter writer);

    public void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        ToSql(writer);
    }

    public static TriggerEvent Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.ToUpperInvariant() switch
        {
            "INSERT" => new Insert(),
            "UPDATE" => new Update(),
            "DELETE" => new Delete(),
            "TRUNCATE" => new Truncate(),
            _ => throw new ArgumentException(null, nameof(text))
        };
    }

    public sealed record Insert : TriggerEvent
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("INSERT");
        }
    }

    public sealed record Update(SqlValueList<Identifier>? Columns = null) : TriggerEvent
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("UPDATE");
            if (Columns != null)
            {
                writer.WriteSql($" OF {Columns}");
            }
        }
    }

    public sealed record Delete : TriggerEvent
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("DELETE");
        }
    }

    public sealed record Truncate : TriggerEvent
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("TRUNCATE");
        }
    }
}
