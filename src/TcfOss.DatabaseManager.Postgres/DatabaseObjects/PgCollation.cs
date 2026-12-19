using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects;

/// <summary>A declared PostgreSQL collation, mirroring a <c>pg_collation</c> row.</summary>
/// <param name="Locale">The ICU or builtin locale (<c>colllocale</c>); <see langword="null"/> for libc.</param>
/// <param name="LcCollate">The libc <c>LC_COLLATE</c> locale; <see langword="null"/> for other providers.</param>
/// <param name="LcCtype">The libc <c>LC_CTYPE</c> locale; <see langword="null"/> for other providers.</param>
public sealed record PgCollation(
    ObjectIdentifier Name,
    PgCollationProvider Provider,
    string? Locale,
    string? LcCollate,
    string? LcCtype) : IDatabaseObject<CreateCollation.Defined>
{
    public ObjectType ObjectType => ObjectType.Collation;
    public bool Deterministic { get; init; } = true;
    public string? Rules { get; init; }

    /// <summary>The declared collation version, or <see langword="null"/> to let the server record the provider's version.</summary>
    public string? Version { get; init; }

    public Identifier? Owner { get; init; }

    public ObjectHandle GetHandle(NameHandling nameHandling)
    {
        return ObjectHandle.Create(Name, nameHandling, PgNameScopes.Collation);
    }

    public CreateCollation.Defined ToCreateStatement(bool includeSchema, DifferFormatManager manager)
    {
        SqlValueList<PgStatementCollationOption> options = [new PgStatementCollationOption.Provider(Provider)];
        if (!Deterministic)
        {
            options.Add(new PgStatementCollationOption.Deterministic(false));
        }
        if (Locale != null)
        {
            options.Add(new PgStatementCollationOption.Locale(Locale));
        }
        else if (LcCollate != null && LcCollate == LcCtype)
        {
            options.Add(new PgStatementCollationOption.Locale(LcCollate));
        }
        else
        {
            if (LcCollate != null)
            {
                options.Add(new PgStatementCollationOption.LcCollate(LcCollate));
            }
            if (LcCtype != null)
            {
                options.Add(new PgStatementCollationOption.LcCtype(LcCtype));
            }
        }
        if (Rules != null)
        {
            options.Add(new PgStatementCollationOption.Rules(Rules));
        }
        if (Version != null)
        {
            options.Add(new PgStatementCollationOption.Version(Version));
        }
        return new CreateCollation.Defined(Name.ToObjectName(includeSchema ? 2 : 1), options);
    }

    public PgAlterObjectOwner? ToAlterOwnerStatement(bool includeSchema)
    {
        return Owner is { } owner
            ? new PgAlterObjectOwner(Name.ToObjectName(includeSchema ? 2 : 1), PgOwnerObjectKind.Collation, new Account.Identity(owner))
            : null;
    }

    public IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        return [];
    }
}
