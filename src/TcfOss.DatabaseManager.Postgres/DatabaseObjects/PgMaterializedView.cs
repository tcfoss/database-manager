using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects;

public sealed record PgMaterializedView(ObjectIdentifier Name, Select Body) : IDatabaseObject<CreateMaterializedView>
{
    public ObjectType ObjectType => ObjectType.MaterializedView;
    public Select? NormalizedBody { get; init; }
    public required SqlValueList<Identifier> OutputColumns { get; init; }
    public SqlValueList<Identifier>? DeclaredColumns { get; init; }
    public required Identifier AccessMethod { get; init; }
    public required Identifier Tablespace { get; init; }
    public SqlValueList<ObjectNameKvp> StorageParameters { get; init; } = [];
    public required bool WithData { get; init; }
    public Identifier? Owner { get; init; }
    public DatabaseComponentDict<PgIndex> Indexes { get; init; } = [];

    public bool Equals(PgMaterializedView? other)
    {
        return other != null
            && Name == other.Name
            && (NormalizedBody ?? Body) == (other.NormalizedBody ?? other.Body)
            && OutputColumns.Equals(other.OutputColumns)
            && AccessMethod == other.AccessMethod
            && Tablespace == other.Tablespace
            && StorageParameters.Equals(other.StorageParameters)
            && WithData == other.WithData
            && Indexes.Equals(other.Indexes)
            && Owner == other.Owner;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(HashCode.Combine(Name, NormalizedBody ?? Body, OutputColumns, AccessMethod, Tablespace,
            StorageParameters, WithData, Indexes), Owner);
    }

    public AlterMaterializedView? ToAlterOwnerStatement(bool includeSchema)
    {
        return Owner is { } owner
            ? new AlterMaterializedView(Name.ToObjectName(includeSchema ? 2 : 1), [new PgAlterRelationOperation.OwnerTo(new Account.Identity(owner))])
            : null;
    }

    public PseudoTable ToPseudoTable()
    {
        return new PseudoTable(Name.Name, Name, [.. OutputColumns.Select(column => column.Name)], PseudoTableType.View);
    }

    public CreateMaterializedView ToCreateStatement(bool includeSchema, DifferFormatManager manager)
    {
        Identifier? accessMethod = AccessMethod;
        Identifier? tablespace = Tablespace;
        if (manager.Formatting.OmitModifiersIfDefault && manager.PgServerDefaults is { } defaults)
        {
            accessMethod = PgStorageDefaults.OmitIfDefault(accessMethod, PgStorageDefaults.GetMaterializedViewAccessMethod(defaults));
            tablespace = PgStorageDefaults.OmitIfDefault(tablespace, PgStorageDefaults.GetMaterializedViewTablespace(defaults));
        }
        return new CreateMaterializedView(Name.ToObjectName(includeSchema ? 2 : 1), Body)
        {
            Columns = DeclaredColumns,
            AccessMethod = accessMethod,
            Tablespace = tablespace,
            StorageParameters = StorageParameters.Count == 0 ? null : StorageParameters,
            WithData = WithData
        };
    }

    public IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        return PgObjectReferences.AtCreation(context, () => GetDeclaredReferences(context));
    }

    private IEnumerable<ItemRef> GetDeclaredReferences(ReferencedItemsManager context)
    {
        foreach (ItemRef item in Body.GetReferencedItems(context))
        {
            yield return item;
        }
        foreach (PgIndex index in Indexes.Values)
        {
            foreach (ItemRef item in index.GetReferencedItems(Name, context))
            {
                yield return item;
            }
        }
    }

    public IEnumerable<CreateIndex> ToCreateIndexStatements(bool includeSchema, DifferFormatManager manager)
    {
        return Indexes.Values.Select(index => index.ToCreateStatement(Name, includeSchema, manager));
    }
}
