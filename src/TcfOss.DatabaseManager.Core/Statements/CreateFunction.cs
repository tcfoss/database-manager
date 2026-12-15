using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using CreateOrLabel = TcfOss.DatabaseManager.Core.Statements.LabelAttributes.CreateOrLabel;

namespace TcfOss.DatabaseManager.Core.Statements;

public record CreateFunction(ObjectName Name, SqlValueList<StatementRoutineParameter> Parameters, StatementFunctionReturn? ReturnType, Statement Body) : Statement, ICreateStatement, IHaveBodyStatement, IWriteSqlWithOptions
{
    public CreateOrLabel? CreateOrLabel { get; init; }
    public bool IfNotExists { get; init; }
    public Definer? Definer { get; init; }
    public bool Aggregate { get; init; }
    public MyRoutineCharacteristic? MyCharacteristic { get; init; }
    public MsRoutineWithOptions? MsOptions { get; init; }
    public SqlValueList<PgStatementRoutineOption>? PgOptionsBeforeBody { get; init; }
    public SqlValueList<PgStatementRoutineOption>? PgOptionsAfterBody { get; init; }

    /// <summary>Emit the structured body as a PostgreSQL dollar-quoted string.</summary>
    public bool? PgQuoteBody { get; init; }

    /// <summary>
    /// PostgreSQL can have additional keywords after the statement body, pushing the real
    /// end of the statement to a later point.
    /// </summary>
    public MetaData RoutineTailMeta { get; init; } = new();

    /// <summary>If true, emit <c>AS</c> between the function header and body
    /// (T-SQL syntax). MySQL/MariaDB use no separator and leave this false.</summary>
    public bool UseAsBeforeBody { get; init; }

    public override void ToSql(SqlTextWriter writer)
    {
        ToSql(writer, new WriteOptions());
    }

    public void ToSql(SqlTextWriter writer, WriteOptions options)
    {
        writer.Write("CREATE");
        if (CreateOrLabel != null)
        {
            writer.WriteSql($" {CreateOrLabel}");
        }
        if (Definer != null)
        {
            writer.WriteSql($" {Definer}");
        }
        if (Aggregate)
        {
            writer.Write(" AGGREGATE");
        }
        writer.Write(" FUNCTION");
        if (IfNotExists)
        {
            writer.Write(" IF NOT EXISTS");
        }
        writer.WriteSql($" {Name} ({Parameters})");
        if (ReturnType != null)
        {
            writer.WriteSql($" RETURNS {ReturnType}");
        }

        if (MyCharacteristic != null)
        {
            writer.WriteSql($" {MyCharacteristic}");
        }
        if (MsOptions != null)
        {
            writer.WriteSql($" {MsOptions}");
        }

        if (options.PreferRawText && Meta.RawText != null)
        {
            if (!IWriteSql.StartsWithWhitespaceRegex.IsMatch(Meta.RawText))
            {
                writer.WriteLine();
            }
            writer.WriteSql($"{Meta.RawText}");
        }
        else
        {
            RoutineFormatter.WritePgOptions(writer, PgOptionsBeforeBody);
            RoutineFormatter.WriteBody(writer, Body, UseAsBeforeBody, PgQuoteBody == true);
            RoutineFormatter.WritePgOptions(writer, PgOptionsAfterBody);
        }
    }

    public override void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        Meta.FormatPreNonSql(writer, manager);
        string routineKeyword = Aggregate ? "AGGREGATE FUNCTION" : "FUNCTION";
        RoutineFormatter.FormatHeader(writer, manager, CreateOrLabel, Definer, routineKeyword, Name, Parameters, IfNotExists, ReturnType, MyCharacteristic, MsOptions, PgOptionsBeforeBody);
        if (PgQuoteBody == true)
        {
            RoutineFormatter.FormatBodyQuoted(writer, manager, Body);
        }
        else
        {
            RoutineFormatter.FormatBody(writer, manager, Body, UseAsBeforeBody);
        }
        RoutineFormatter.FormatPgOptions(writer, manager, PgOptionsAfterBody);
        Meta.FormatPostNonSql(writer, manager);
    }

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        foreach (ItemRef item in Body.GetReferencedItems(context))
        {
            yield return item;
        }
    }
}
