using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public sealed record Declaration<TStatement>(
    ObjectIdentifier Name,
    TStatement Statement,
    SourceRef SourceRef)
    where TStatement : Statement, ICreateStatement;

public sealed record PendingDeclaration<TStatement>(
    SchemaIdentifier Schema,
    TStatement Statement,
    SourceRef SourceRef)
    where TStatement : Statement;
