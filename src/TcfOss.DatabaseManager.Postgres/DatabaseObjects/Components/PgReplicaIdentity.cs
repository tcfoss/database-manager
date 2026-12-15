using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public closed record PgReplicaIdentity
{
    public sealed record Mode(PgReplicaIdentityMode Value) : PgReplicaIdentity;
    public sealed record UsingIndex(Identifier Index) : PgReplicaIdentity;
}
