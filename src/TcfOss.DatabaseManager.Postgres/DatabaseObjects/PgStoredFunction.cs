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

public record PgStoredFunction(ObjectIdentifier Name, SqlValueList<RoutineParameter.Postgres> Parameters,
    FunctionReturn ReturnType, Statement Body)
    : StoredFunction<RoutineParameter.Postgres>(Name, Parameters, ReturnType, Body)
{
    public ObjectHandle Identity => PgRoutineIdentityBuilder.Create(Name, Parameters);

    public PgRoutineOptions.Function? Options { get; init; }

    /// <summary>The declared owner role, or null when ownership is unmanaged.</summary>
    public Identifier? Owner { get; init; }

    public override ObjectHandle GetHandle(NameHandling nameHandling)
    {
        return Identity;
    }

    public AlterRoutine? ToAlterOwnerStatement(bool includeSchema)
    {
        return Owner is { } owner
            ? new AlterRoutine(PgRoutineKind.Function, PgRoutineIdentityBuilder.CreateReference(Name, Parameters, includeSchema, null),
                [new PgAlterRoutineOperation.Relation(new PgAlterRelationOperation.OwnerTo(new Account.Identity(owner)))])
            : null;
    }

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        bool isTriggerFunction = ReturnType is FunctionReturn.PseudoType { Type.Kind: PgPseudoType.ValueKind.Trigger };
        return PgRoutineNameBinder.GetReferencedItems(Name, Parameters, ReturnType, Body, Options?.Language, context,
            isTriggerFunction);
    }

    public override CreateFunction ToCreateStatement(bool includeSchema, DifferFormatManager? manager = null)
    {
        bool quoteBody = Body is BeginEnd or LabeledStatement.Pg { SubStatement: BeginEnd }
            or PgRoutineBody.StatementBody { UseAsBeforeBody: true };
        return new CreateFunction(Name.ToObjectName(includeSchema ? 2 : 1),
            Parameters.Map<StatementRoutineParameter>(parameter => parameter.ToStatementParameter()), ReturnType.ToStatementReturn(), Body)
        {
            PgOptionsBeforeBody = Options?.ToStatementOptions(),
            PgOptionsAfterBody = [],
            PgQuoteBody = quoteBody ? true : null,
            UseAsBeforeBody = quoteBody || Body is RoutineBodyLiteral or PgRoutineBody.Literal { UseAsBeforeBody: true },
            Meta = new MetaData { RawText = RawBodyText }
        };
    }
}
