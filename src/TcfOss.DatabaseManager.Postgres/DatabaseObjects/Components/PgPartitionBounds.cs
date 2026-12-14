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
        public SqlValueList<Expression?>? NormalizedValues { get; init; }

        public bool Equals(List? other)
        {
            return other != null && base.Equals(other) && ComparisonValues().Equals(other.ComparisonValues());
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(base.GetHashCode(), ComparisonValues());
        }

        private SqlValueList<Expression> ComparisonValues()
        {
            return NormalizedValues == null ? Values : [.. Values.Select((value, index) => NormalizedValues[index] ?? value)];
        }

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
            public Expression? NormalizedExpression { get; init; }

            public bool Equals(ExpressionValue? other)
            {
                return other != null && base.Equals(other)
                    && (NormalizedExpression ?? Expression) == (other.NormalizedExpression ?? other.Expression);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(base.GetHashCode(), NormalizedExpression ?? Expression);
            }

            public override PgPartitionBound.RangeValue ToStatementValue()
            {
                return new PgPartitionBound.RangeValue.ExpressionValue(Expression);
            }
        }
    }
}
