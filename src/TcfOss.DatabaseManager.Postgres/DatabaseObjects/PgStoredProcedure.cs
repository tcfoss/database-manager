using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects;

public record PgStoredProcedure(
    ObjectIdentifier Name,
    SqlValueList<RoutineParameter.Postgres> Parameters,
    Statement Body)
    : StoredProcedure<RoutineParameter.Postgres>(Name, Parameters, Body)
{
    public ObjectHandle Identity => PgRoutineIdentityBuilder.Create(Name, Parameters);

    public PgRoutineOptions.Procedure? Options { get; init; }

    /// <summary>The declared owner role, or null when ownership is unmanaged.</summary>
    public Identifier? Owner { get; init; }

    public override ObjectHandle GetHandle(NameHandling nameHandling)
    {
        return Identity;
    }

    public AlterRoutine? ToAlterOwnerStatement(bool includeSchema)
    {
        return Owner is { } owner
            ? new AlterRoutine(PgRoutineKind.Procedure,
                PgRoutineIdentityBuilder.CreateReference(Name, Parameters, includeSchema, RoutineParameterDirection.In),
                [new PgAlterRoutineOperation.Relation(new PgAlterRelationOperation.OwnerTo(new Account.Identity(owner)))])
            : null;
    }

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        return PgRoutineNameBinder.GetReferencedItems(Name, Parameters, null, Body, Options?.Language, context);
    }

    public override CreateProcedure ToCreateStatement(bool includeSchema, DifferFormatManager? manager = null)
    {
        bool quoteBody = Body is BeginEnd or LabeledStatement.Pg { SubStatement: BeginEnd }
            or PgRoutineBody.StatementBody { UseAsBeforeBody: true };
        return new CreateProcedure(Name.ToObjectName(includeSchema ? 2 : 1),
            Parameters.Map<StatementRoutineParameter>(parameter => parameter.ToStatementParameter()), Body)
        {
            PgOptionsBeforeBody = Options?.ToStatementOptions(),
            PgOptionsAfterBody = [],
            PgQuoteBody = quoteBody ? true : null,
            UseAsBeforeBody = quoteBody || Body is RoutineBodyLiteral or PgRoutineBody.Literal { UseAsBeforeBody: true },
            Meta = new MetaData { RawText = RawBodyText }
        };
    }
}
