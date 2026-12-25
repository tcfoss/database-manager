using TcfOss.DatabaseManager.Core.Configuration.Attributes;

namespace TcfOss.DatabaseManager.Core.Errors;

public enum SqlDialectGroup
{
    MySqlFamily,
}

public readonly union DiagnosticDialect(SqlDialect, SqlDialectGroup);

public static class DiagnosticDialectExtensions
{
    public static string ToUserFriendlyName(this DiagnosticDialect dialect)
    {
        return dialect.Value switch
        {
            SqlDialect sqlDialect => sqlDialect.ToUserFriendlyName(),
            SqlDialectGroup group => group switch
            {
                SqlDialectGroup.MySqlFamily => "MySQL/MariaDB",
                _ => throw new ArgumentOutOfRangeException(nameof(dialect), group, "Unknown SQL dialect group."),
            },
            null => throw new ArgumentException("A diagnostic dialect must be specified.", nameof(dialect)),
            _ => throw new ArgumentException("Unknown diagnostic dialect.", nameof(dialect)),
        };
    }

    public static string ToUserFriendlyName(this SqlDialect dialect)
    {
        return dialect switch
        {
            SqlDialect.Generic => "generic",
            SqlDialect.MySql => "MySQL",
            SqlDialect.MariaDb => "MariaDB",
            SqlDialect.MsSql => "SQL Server",
            SqlDialect.Postgres => "PostgreSQL",
            _ => throw new ArgumentOutOfRangeException(nameof(dialect), dialect, "Unknown SQL dialect."),
        };
    }
}
