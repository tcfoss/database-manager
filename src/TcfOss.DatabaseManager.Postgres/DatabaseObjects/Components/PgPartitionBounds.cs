using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public closed record PgPartitionBounds
{
    public abstract PgPartitionBound ToStatementBound();

    public sealed record DefaultPartition : PgPartitionBounds
    {
        public override PgPartitionBound ToStatementBound()
        {
            return new PgPartitionBound.DefaultPartition();
        }
    }

    public sealed record List(SqlValueList<Expression> Values) : PgPartitionBounds
    {
        public override PgPartitionBound ToStatementBound()
        {
            return new PgPartitionBound.ListValues([.. Values]);
        }
    }

    public sealed record Range(SqlValueList<RangeValue> From, SqlValueList<RangeValue> To) : PgPartitionBounds
    {
        public override PgPartitionBound ToStatementBound()
        {
            return new PgPartitionBound.RangeValues(From.Map(value => value.ToStatementValue()), To.Map(value => value.ToStatementValue()));
        }
    }

    public sealed record Hash(int Modulus, int Remainder) : PgPartitionBounds
    {
        public override PgPartitionBound ToStatementBound()
        {
            return new PgPartitionBound.HashValues(Modulus, Remainder);
        }
    }

    public closed record RangeValue
    {
        public abstract PgPartitionBound.RangeValue ToStatementValue();

        public sealed record MinValue : RangeValue
        {
            public override PgPartitionBound.RangeValue ToStatementValue()
            {
                return new PgPartitionBound.RangeValue.MinValue();
            }
        }

        public sealed record MaxValue : RangeValue
        {
            public override PgPartitionBound.RangeValue ToStatementValue()
            {
                return new PgPartitionBound.RangeValue.MaxValue();
            }
        }

        public sealed record ExpressionValue(Expression Expression) : RangeValue
        {
            public override PgPartitionBound.RangeValue ToStatementValue()
            {
                return new PgPartitionBound.RangeValue.ExpressionValue(Expression);
            }
        }
    }
}
