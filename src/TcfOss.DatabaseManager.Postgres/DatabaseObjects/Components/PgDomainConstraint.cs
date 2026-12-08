using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Expressions;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public closed record PgDomainConstraint(Identifier? Name = null)
{
    public sealed record Nullability(bool NotNull, Identifier? Name = null) : PgDomainConstraint(Name);

    public sealed record Check(Expression Expression, Identifier Name) : PgDomainConstraint(Name)
    {
        public Expression NormalizedExpression { get; init; } = Expression;

        public bool Equals(Check? other)
        {
            return other is not null && base.Equals(other) && NormalizedExpression == other.NormalizedExpression;
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(base.GetHashCode(), NormalizedExpression);
        }
    }
}
