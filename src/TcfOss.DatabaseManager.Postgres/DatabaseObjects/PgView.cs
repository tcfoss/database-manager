using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects;

public sealed record PgView(ObjectIdentifier Name, Select Body)
    : View(Name, Body)
{
    public required SqlValueList<Identifier> OutputColumns { get; init; }
    public SqlValueList<Identifier>? DeclaredColumns { get; init; }
    public bool Recursive { get; init; }
    public ViewCheckOptionScope? CheckOption { get; init; }
    public bool SecurityBarrier { get; init; }
    public bool SecurityInvoker { get; init; }
    public Identifier? Owner { get; init; }
    public SqlValueList<ObjectNameKvp>? DeclaredOptions { get; init; }
    public ViewCheckOption? DeclaredCheckOption { get; init; }

    public bool Equals(PgView? other)
    {
        return other != null
            && base.Equals(other)
            && OutputColumns.Equals(other.OutputColumns)
            && Recursive == other.Recursive
            && CheckOption == other.CheckOption
            && SecurityBarrier == other.SecurityBarrier
            && SecurityInvoker == other.SecurityInvoker
            && Owner == other.Owner;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(base.GetHashCode(), OutputColumns, Recursive,
            CheckOption, SecurityBarrier, SecurityInvoker, Owner);
    }

    public PgAlterObjectOwner? ToAlterOwnerStatement(bool includeSchema)
    {
        return Owner is { } owner
            ? new PgAlterObjectOwner(Name.ToObjectName(includeSchema ? 2 : 1), PgOwnerObjectKind.View, new Account.Identity(owner))
            : null;
    }

    public override PseudoTable ToPseudoTable()
    {
        return new PseudoTable(Name.Name, Name, [.. OutputColumns.Select(column => column.Name)], PseudoTableType.View);
    }

    public override CreateView ToCreateStatement(bool includeSchema, DifferFormatManager manager)
    {
        return BuildCreateStatement(includeSchema);
    }

    private CreateView BuildCreateStatement(bool includeSchema)
    {
        return new CreateView(Name.ToObjectName(includeSchema ? 2 : 1), Body)
        {
            Columns = DeclaredColumns,
            Recursive = Recursive,
            PgOptions = DeclaredOptions,
            ViewCheckOption = DeclaredCheckOption
        };
    }

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        return PgObjectReferences.AtCreation(context, () => BuildCreateStatement(includeSchema: true).GetReferencedItems(context));
    }
}
