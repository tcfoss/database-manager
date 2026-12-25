using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.Errors;

namespace TcfOss.DatabaseManager.Core.Tests.ErrorTests;

public class DiagnosticDialectTests
{
    [Theory]
    [InlineData(SqlDialect.Generic, "generic")]
    [InlineData(SqlDialect.MySql, "MySQL")]
    [InlineData(SqlDialect.MariaDb, "MariaDB")]
    [InlineData(SqlDialect.MsSql, "SQL Server")]
    [InlineData(SqlDialect.Postgres, "PostgreSQL")]
    public void IndividualDialectsUseConsistentNames(SqlDialect dialect, string expected)
    {
        DiagnosticDialect diagnosticDialect = dialect;

        Assert.Equal(expected, dialect.ToUserFriendlyName());
        Assert.Equal(expected, diagnosticDialect.ToUserFriendlyName());
        var exception = new SqlSyntaxException.UnsupportedDialect(dialect, "test syntax");
        Assert.Equal(expected, exception.Dialect);
        Assert.Contains(expected, exception.Message);
    }

    [Fact]
    public void DialectGroupsAreFormattedInDiagnostics()
    {
        DiagnosticDialect dialect = SqlDialectGroup.MySqlFamily;

        Assert.Equal("MySQL/MariaDB", dialect.ToUserFriendlyName());
        var exception = new SqlSyntaxException.UnsupportedDialectClause(SqlDialectGroup.MySqlFamily, "test clause");
        Assert.Equal("MySQL/MariaDB", exception.Dialect);
        Assert.Contains("MySQL/MariaDB", exception.Message);
    }

    [Fact]
    public void OptionalDialectDistinguishesOmittedAndSpecifiedValues()
    {
        var name = new Identifier("column");
        var withoutDialect = new SqlSyntaxException.ConstraintNameNotAllowedException("constraint", "UNIQUE", "column", name);
        var withDialect = new SqlSyntaxException.ConstraintNameNotAllowedException("constraint", "UNIQUE", "column", name, SqlDialect.MySql);

        Assert.DoesNotContain("MySQL", withoutDialect.Message);
        Assert.Contains("MySQL", withDialect.Message);
        Assert.Throws<ArgumentException>(() =>
            new SqlSyntaxException.ConstraintNameNotAllowedException("constraint", "UNIQUE", "column", name, default(DiagnosticDialect)));
    }

    [Fact]
    public void InvalidDialectIsRejected()
    {
        DiagnosticDialect dialect = (SqlDialect)int.MaxValue;

        Assert.Throws<ArgumentOutOfRangeException>(() => dialect.ToUserFriendlyName());
        Assert.Throws<ArgumentOutOfRangeException>(() => new CommandException.NotImplementedForDialect("test", dialect));
    }

    [Fact]
    public void InvalidDialectGroupIsRejected()
    {
        DiagnosticDialect dialect = (SqlDialectGroup)int.MaxValue;

        Assert.Throws<ArgumentOutOfRangeException>(() => dialect.ToUserFriendlyName());
    }

    [Fact]
    public void DefaultDiagnosticDialectIsRejected()
    {
        DiagnosticDialect dialect = default;

        Assert.Throws<ArgumentException>(() => dialect.ToUserFriendlyName());
        Assert.Throws<ArgumentException>(() => new CommandException.NotImplementedForDialect("test", dialect));
    }
}
