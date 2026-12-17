using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements.Attributes;

namespace TcfOss.DatabaseManager.Core.Statements.Components;

/// <summary>An option in the definition list of a PostgreSQL <c>CREATE COLLATION</c> statement.</summary>
public closed record PgStatementCollationOption(PgCollationOptionName Name) : IWriteSql
{
    /// <summary>The value's original spelling, preserved for round-tripping.</summary>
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

    public void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        ToSql(writer);
    }

    protected abstract void WriteValue(SqlTextWriter writer);

    protected static void WriteText(SqlTextWriter writer, string text)
    {
        Value.SingleQuotedString.FromDecoded(text).ToSql(writer);
    }

    /// <param name="Text">The decoded option value, with unquoted identifiers folded to lowercase.</param>
    public record Locale(string Text) : PgStatementCollationOption(PgCollationOptionName.Locale)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            WriteText(writer, Text);
        }
    }

    /// <inheritdoc cref="Locale"/>
    public record LcCollate(string Text) : PgStatementCollationOption(PgCollationOptionName.LcCollate)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            WriteText(writer, Text);
        }
    }

    /// <inheritdoc cref="Locale"/>
    public record LcCtype(string Text) : PgStatementCollationOption(PgCollationOptionName.LcCtype)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            WriteText(writer, Text);
        }
    }

    /// <inheritdoc cref="Locale"/>
    public record Rules(string Text) : PgStatementCollationOption(PgCollationOptionName.Rules)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            WriteText(writer, Text);
        }
    }

    /// <inheritdoc cref="Locale"/>
    public record Version(string Text) : PgStatementCollationOption(PgCollationOptionName.Version)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            WriteText(writer, Text);
        }
    }

    public record Provider(PgCollationProvider Value) : PgStatementCollationOption(PgCollationOptionName.Provider)
    {
        protected override void WriteValue(SqlTextWriter writer)
        {
            writer.WriteSql($"{Value}");
        }
    }

    public record Deterministic(bool Value) : PgStatementCollationOption(PgCollationOptionName.Deterministic)
    {
        /// <summary>Whether the option was written without a value, which means <see langword="true"/>.</summary>
        public bool IsBare { get; init; }

        public override void ToSql(SqlTextWriter writer)
        {
            if (IsBare && Value)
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
}
