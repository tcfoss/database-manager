using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects;

public sealed record PgSequence(
    ObjectIdentifier Name,
    PgSequenceDataType DataType,
    long Start,
    long Increment,
    long MinValue,
    long MaxValue,
    long Cache,
    bool Cycle) : IDatabaseObject<CreateSequence>
{
    public ObjectType ObjectType => ObjectType.Sequence;
    public bool Unlogged { get; init; }
    public Identifier? Owner { get; init; }
    public ColumnIdentifier? OwnedBy { get; init; }

    public AlterSequence? ToAlterOwnerStatement(bool includeSchema)
    {
        return Owner is { } owner
            ? new AlterSequence(Name.ToObjectName(includeSchema ? 2 : 1), new PgAlterSequenceOperation.OwnerTo(new Account.Identity(owner)))
            : null;
    }

    public CreateSequence ToCreateStatement(bool includeSchema, DifferFormatManager manager)
    {
        SqlValueList<PgStatementSequenceOption> options =
        [
            new PgStatementSequenceOption.DataType(DataType),
            new PgStatementSequenceOption.Increment(Increment) { UseBy = true },
            new PgStatementSequenceOption.MinValue(MinValue),
            new PgStatementSequenceOption.MaxValue(MaxValue),
            new PgStatementSequenceOption.Start(Start) { UseWith = true },
            new PgStatementSequenceOption.Cache(Cache),
            new PgStatementSequenceOption.Cycle(Cycle),
        ];
        if (OwnedBy is { } column)
        {
            options.Add(GetOwnershipOption(column, includeSchema));
        }
        return new CreateSequence(Name.ToObjectName(includeSchema ? 2 : 1), options) { Unlogged = Unlogged };
    }

    public IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        return OwnedBy is { } column
            ? PgObjectReferences.AtCreation(context, () => GetOwnershipOption(column, true).GetReferencedItems(context))
            : [];
    }

    private static PgStatementSequenceOption.OwnedBy GetOwnershipOption(ColumnIdentifier column, bool includeSchema)
    {
        return new PgStatementSequenceOption.OwnedBy(
            new ObjectName([.. column.Table.ToObjectName(includeSchema ? 2 : 1).Values, column.ToSimpleIdentifier()]));
    }
}
