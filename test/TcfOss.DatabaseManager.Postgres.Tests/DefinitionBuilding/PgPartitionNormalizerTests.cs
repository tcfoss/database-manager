using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.Tests.DefinitionBuilding;

public class PgPartitionNormalizerTests
{
    [Fact]
    public void Normalize_RejectsUnknownPartitionBounds()
    {
        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => CreateNormalizer().Normalize(new UnknownBound(), null));

        Assert.Contains(nameof(UnknownBound), error.Clause);
    }

    [Fact]
    public void Normalize_RejectsUnknownRangeValues()
    {
        var bound = new PgPartitionBound.RangeValues([new UnknownRangeValue()], [new PgPartitionBound.RangeValue.MaxValue()]);

        var error = Assert.Throws<SqlSyntaxException.UnsupportedDialectClause>(() => CreateNormalizer().Normalize(bound, null));

        Assert.Contains(nameof(UnknownRangeValue), error.Clause);
    }

    private static PgPartitionNormalizer CreateNormalizer()
    {
        var config = PgTestConfig.GetTestConfig();
        return new PgPartitionNormalizer(new PgComponentNormalizer(config),
            new PgExpressionNormalizer(config, new PgComponentNormalizer(config)));
    }

    private sealed record UnknownBound : PgPartitionBound
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("UNKNOWN");
        }
    }

    private sealed record UnknownRangeValue : PgPartitionBound.RangeValue
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("UNKNOWN");
        }
    }
}
