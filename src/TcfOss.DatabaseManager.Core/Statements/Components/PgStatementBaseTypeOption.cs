using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements.Attributes;

#pragma warning disable CA1716 // Identifiers should not match keywords

namespace TcfOss.DatabaseManager.Core.Statements.Components;

public abstract record PgStatementBaseTypeOption(PgBaseTypeOptionName Name) : IWriteSql
{
    public string? OriginalValueSql { get; init; }

    public virtual void ToSql(SqlTextWriter writer)
    {
        writer.WriteSql($"{Name} = ");
        if (OriginalValueSql != null)
        {
            writer.Write(OriginalValueSql);
        }
        else
        {
            WriteValue(writer);
        }
    }

    public virtual void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        ToSql(writer);
    }

    protected abstract void WriteValue(SqlTextWriter writer);

    public abstract record Function(PgBaseTypeOptionName Name, ObjectName Value) : PgStatementBaseTypeOption(Name)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            Value.ToSql(writer);
        }
    }

    public record Input(ObjectName Value) : Function(PgBaseTypeOptionName.Input, Value);
    public record Output(ObjectName Value) : Function(PgBaseTypeOptionName.Output, Value);
    public record Receive(ObjectName Value) : Function(PgBaseTypeOptionName.Receive, Value);
    public record Send(ObjectName Value) : Function(PgBaseTypeOptionName.Send, Value);
    public record TypmodIn(ObjectName Value) : Function(PgBaseTypeOptionName.TypmodIn, Value);
    public record TypmodOut(ObjectName Value) : Function(PgBaseTypeOptionName.TypmodOut, Value);
    public record Analyze(ObjectName Value) : Function(PgBaseTypeOptionName.Analyze, Value);
    public record Subscript(ObjectName Value) : Function(PgBaseTypeOptionName.Subscript, Value);

    public abstract record TypeReference(PgBaseTypeOptionName Name, DataTypeReference Value) : PgStatementBaseTypeOption(Name)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            Value.ToSql(writer);
        }

        public override void FormatSql(SqlTextWriter writer, FormatManager manager)
        {
            if (OriginalValueSql != null)
            {
                ToSql(writer);
            }
            else
            {
                writer.WriteSql($"{Name} = ");
                Value.FormatSql(writer, manager);
            }
        }
    }

    public record Like(DataTypeReference Value) : TypeReference(PgBaseTypeOptionName.Like, Value);
    public record Element(DataTypeReference Value) : TypeReference(PgBaseTypeOptionName.Element, Value);

    public abstract record Boolean(PgBaseTypeOptionName Name, bool Value) : PgStatementBaseTypeOption(Name)
    {
        public bool IsBare { get; init; }

        public override void ToSql(SqlTextWriter writer)
        {
            if (IsBare)
            {
                writer.WriteSql($"{Name}");
            }
            else
            {
                base.ToSql(writer);
            }
        }

        protected override void WriteValue(SqlTextWriter writer)
        {
            writer.Write(Value ? "TRUE" : "FALSE");
        }
    }

    public record PassedByValue(bool Value) : Boolean(PgBaseTypeOptionName.PassedByValue, Value);
    public record Preferred(bool Value) : Boolean(PgBaseTypeOptionName.Preferred, Value);
    public record Collatable(bool Value) : Boolean(PgBaseTypeOptionName.Collatable, Value);

    public abstract record Text(PgBaseTypeOptionName Name, Value.StringBasedValue Value) : PgStatementBaseTypeOption(Name)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            Value.ToSql(writer);
        }
    }

    public record Default(Value.StringBasedValue Value) : Text(PgBaseTypeOptionName.Default, Value);
    public record Delimiter(Value.StringBasedValue Value) : Text(PgBaseTypeOptionName.Delimiter, Value);

    public record InternalLength(PgInternalTypeLength Length) : PgStatementBaseTypeOption(PgBaseTypeOptionName.InternalLength)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            Length.ToSql(writer);
        }
    }

    public record Alignment(PgTypeAlignment Value) : PgStatementBaseTypeOption(PgBaseTypeOptionName.Alignment)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            writer.WriteSql($"{Value}");
        }
    }

    public record Storage(PgColumnStorageMode Value) : PgStatementBaseTypeOption(PgBaseTypeOptionName.Storage)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            writer.WriteSql($"{Value}");
        }
    }

    public record Category(Value.StringBasedValue Value) : Text(PgBaseTypeOptionName.Category, Value);
}
