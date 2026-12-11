using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public closed record PgCommentTarget
{
    public abstract PgStatementCommentTarget ToStatementTarget();

    public sealed record DatabaseObject(PgCommentObjectType ObjectType, ObjectIdentifier Name) : PgCommentTarget
    {
        public override PgStatementCommentTarget ToStatementTarget()
        {
            return new PgStatementCommentTarget.DatabaseObject(ObjectType, Name.ToObjectName(2));
        }
    }

    public sealed record Column(ObjectIdentifier Table, Identifier Name) : PgCommentTarget
    {
        public override PgStatementCommentTarget ToStatementTarget()
        {
            return new PgStatementCommentTarget.Column(new ObjectName([.. Table.ToObjectName(2).Values, Name]));
        }
    }

    public sealed record Routine(PgCommentObjectType ObjectType, ObjectIdentifier Name, SqlValueList<DataType> ArgumentTypes) : PgCommentTarget
    {
        public override PgStatementCommentTarget ToStatementTarget()
        {
            RoutineParameterDirection? mode = ObjectType == PgCommentObjectType.Procedure ? RoutineParameterDirection.In : null;
            return new PgStatementCommentTarget.Routine(ObjectType, Name.ToObjectName(2),
                ArgumentTypes.Map<StatementRoutineParameter>(dataType => new StatementRoutineParameter.General(null, dataType, mode, null)));
        }
    }

    public sealed record Trigger(ObjectIdentifier Table, Identifier Name) : PgCommentTarget
    {
        public override PgStatementCommentTarget ToStatementTarget()
        {
            return new PgStatementCommentTarget.Trigger(Name, Table.ToObjectName(2));
        }
    }
}
