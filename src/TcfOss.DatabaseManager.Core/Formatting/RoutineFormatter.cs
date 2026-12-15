using System.Text;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using CreateOrLabel = TcfOss.DatabaseManager.Core.Statements.LabelAttributes.CreateOrLabel;

namespace TcfOss.DatabaseManager.Core.Formatting;

internal static class RoutineFormatter
{
    /// <summary>
    /// Writes <c>CREATE [createOrLabel]</c> then, indented one level, an optional
    /// <c>DEFINER = ...</c> line. Does not write any trailing newline.
    /// </summary>
    public static void FormatCreateAndDefiner(
        SqlTextWriter writer,
        FormatManager manager,
        CreateOrLabel? createOrLabel,
        Definer? definer)
    {
        writer.WriteSqlI("CREATE");
        if (createOrLabel != null)
        {
            writer.WriteSql($" {createOrLabel}");
        }

        if (definer != null)
        {
            writer.WriteLine();
            manager.IncreaseIndent();
            writer.WriteSqlI($"{definer}");
            manager.DecreaseIndent();
        }
    }

    /// <summary>
    /// Formats the header common to both CREATE FUNCTION and CREATE PROCEDURE:
    /// <code>
    /// CREATE [CreateOrLabel]
    ///     [Definer]
    /// routine_keyword routine_name (parameters)
    ///     [IF NOT EXISTS]
    ///     [characteristic]
    /// </code>
    /// The indents shown are relative to the overall statement indent. If
    /// the number of parameters is greater than or equal to
    /// <see cref="Configuration.FormattingSettings.RoutineParameterMultiLineThreshold"/>,
    /// parameters are placed one per line, indented from the routine name line.
    /// </summary>
    public static void FormatHeader(
        SqlTextWriter writer,
        FormatManager manager,
        CreateOrLabel? createOrLabel,
        Definer? definer,
        string routineKeyword,
        ObjectName name,
        SqlValueList<StatementRoutineParameter> parameters,
        bool ifNotExists,
        StatementFunctionReturn? returnType,
        MyRoutineCharacteristic? characteristic,
        MsRoutineWithOptions? msOptions,
        SqlValueList<PgStatementRoutineOption>? pgOptions = null)
    {
        // CREATE [OR REPLACE / OR ALTER] [Definer]
        FormatCreateAndDefiner(writer, manager, createOrLabel, definer);

        // routine_keyword routine_name
        writer.WriteLine();
        writer.WriteSqlI($"{routineKeyword} ");
        name.FormatSql(writer, manager);

        // (parameters)
        int paramCount = parameters.Count;
        bool multiLine = manager.Formatting.RoutineParameterMultiLineThreshold.HasValue
                         && paramCount >= manager.Formatting.RoutineParameterMultiLineThreshold.Value
                         && paramCount > 0;

        if (multiLine)
        {
            writer.Write(" (");
            writer.WriteLine();
            manager.IncreaseIndent();
            for (int i = 0; i < paramCount; i++)
            {
                writer.Write(manager.Indent);
                parameters[i].FormatSql(writer, manager);
                if (i < paramCount - 1)
                {
                    writer.WriteLine(",");
                }
            }
            writer.WriteLine();
            manager.DecreaseIndent();
            writer.Write(manager.Indent);
            writer.Write(")");
        }
        else
        {
            writer.Write(" (");
            for (int i = 0; i < paramCount; i++)
            {
                if (i > 0)
                {
                    writer.Write(", ");
                }
                parameters[i].FormatSql(writer, manager);
            }
            writer.Write(")");
        }

        if (ifNotExists)
        {
            writer.WriteLine();
            manager.IncreaseIndent();
            writer.WriteSqlI("IF NOT EXISTS");
            manager.DecreaseIndent();
        }

        if (returnType != null)
        {
            writer.WriteLine();
            writer.WriteSqlI("RETURNS ");
            returnType.FormatSql(writer, manager);
        }

        if (characteristic != null)
        {
            writer.WriteLine();
            manager.IncreaseIndent();
            writer.WriteSqlI($"{characteristic}");
            manager.DecreaseIndent();
        }

        if (msOptions != null)
        {
            writer.WriteLine();
            manager.IncreaseIndent();
            msOptions.FormatSql(writer, manager);
            manager.DecreaseIndent();
        }

        FormatPgOptions(writer, manager, pgOptions);
    }

    public static void WritePgOptions(SqlTextWriter writer, SqlValueList<PgStatementRoutineOption>? options)
    {
        foreach (PgStatementRoutineOption option in options ?? [])
        {
            writer.WriteSql($" {option}");
        }
    }

    public static void FormatPgOptions(SqlTextWriter writer, FormatManager manager, SqlValueList<PgStatementRoutineOption>? options)
    {
        foreach (PgStatementRoutineOption option in options ?? [])
        {
            writer.WriteLine();
            writer.Write(manager.Indent);
            option.FormatSql(writer, manager);
        }
    }

    public static void WriteBody(SqlTextWriter writer, Statement body, bool useAsBeforeBody, bool pgQuoteBody)
    {
        writer.Write(" ");
        if (useAsBeforeBody || pgQuoteBody)
        {
            writer.Write("AS ");
        }
        if (pgQuoteBody)
        {
            string sql = body.ToSql();
            string delimiter = GetPgBodyDelimiter(sql);
            writer.Write(delimiter);
            writer.WriteLine(sql);
            writer.Write(delimiter);
            return;
        }
        writer.WriteSql($"{body}");
    }

    public static void FormatBody(SqlTextWriter writer, FormatManager manager, Statement body,
        bool useAsBeforeBody = false)
    {
        if (body is not BeginAtomic || body.Meta.PreNonSql?.OfType<NonSql.Newlines>().Any() != true)
        {
            writer.WriteLine();
        }
        if (useAsBeforeBody)
        {
            writer.WriteSqlI("AS");
            writer.WriteLine();
        }
        if (body is BeginEnd or BeginAtomic)
        {
            body.FormatSql(writer, manager);
        }
        else
        {
            manager.IncreaseIndent();
            body.FormatSql(writer, manager);
            manager.DecreaseIndent();
        }
    }

    public static void FormatBodyQuoted(SqlTextWriter writer, FormatManager manager, Statement body)
    {
        using var bodyWriter = new SqlTextWriter(new StringBuilder(), manager.Indenter);
        manager.ExpectingNewLineBeforeStatement = false;
        body.FormatSql(bodyWriter, manager);
        string sql = bodyWriter.ToString();
        string delimiter = GetPgBodyDelimiter(sql);

        writer.WriteLine();
        writer.WriteSqlI($"AS {delimiter}");
        writer.WriteLine();
        writer.Write(sql);
        if (!bodyWriter.EndWithNewLine())
        {
            writer.WriteLine();
        }
        writer.WriteSqlI($"{delimiter}");
        manager.ExpectingNewLineBeforeStatement = false;
    }

    private static string GetPgBodyDelimiter(string sql)
    {
        string delimiter = "$$";
        for (int index = 1; sql.Contains(delimiter, StringComparison.Ordinal); index++)
        {
            delimiter = FormattableString.Invariant($"$body{index}$");
        }
        return delimiter;
    }
}
