using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public sealed record PgPolicy(Identifier Name, bool Restrictive, PgPolicyCommand Command, SqlValueList<Account> Roles)
{
    public Expression? Using { get; init; }
    public Expression? WithCheck { get; init; }
    public Expression? NormalizedUsing { get; init; }
    public Expression? NormalizedWithCheck { get; init; }

    public bool Equals(PgPolicy? other)
    {
        return other is not null && Name == other.Name && Restrictive == other.Restrictive && Command == other.Command
            && Roles.Equals(other.Roles)
            && (NormalizedUsing ?? Using) == (other.NormalizedUsing ?? other.Using)
            && (NormalizedWithCheck ?? WithCheck) == (other.NormalizedWithCheck ?? other.WithCheck);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Name, Restrictive, Command, Roles, NormalizedUsing ?? Using, NormalizedWithCheck ?? WithCheck);
    }

    internal CreatePolicy ToCreateStatement(ObjectName table)
    {
        return new CreatePolicy(Name, table)
        {
            Mode = Restrictive ? PgPolicyMode.Restrictive : null,
            Command = Command,
            Roles = Roles.Count == 0 ? null : Roles,
            Using = Using,
            WithCheck = WithCheck
        };
    }
}
