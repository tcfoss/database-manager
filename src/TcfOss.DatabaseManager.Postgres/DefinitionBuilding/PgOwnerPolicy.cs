using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

/// <summary>
/// Completes object ownership after explicit <c>OWNER TO</c> declarations have been applied: objects without an
/// explicit owner take <see cref="PgConfig.DefaultOwner"/>, and sequences owned by a table column take the table's
/// owner, as PostgreSQL requires.
/// </summary>
internal sealed class PgOwnerPolicy(PgConfig config, SourceManager sourceManager,
    IReadOnlyDictionary<ObjectHandle, SourceRef> sequenceOwnerSources)
{
    private readonly PgConfig _config = config;
    private readonly SourceManager _sourceManager = sourceManager;
    private readonly IReadOnlyDictionary<ObjectHandle, SourceRef> _sequenceOwnerSources = sequenceOwnerSources;
    private readonly List<SourcedException> _errors = [];

    /// <returns>Errors for objects that have neither an explicit nor a default owner.</returns>
    public List<SourcedException> Apply(PgDefinition definition)
    {
        Complete(definition.Tables, "TABLE", table => table.Owner, (table, owner) => table with { Owner = owner });
        Complete(definition.Views, "VIEW", view => view.Owner, (view, owner) => view with { Owner = owner });
        Complete(definition.MaterializedViews, "MATERIALIZED VIEW", view => view.Owner,
            (view, owner) => view with { Owner = owner });
        Complete(definition.Collations, "COLLATION", collation => collation.Owner,
            (collation, owner) => collation with { Owner = owner });
        foreach ((ObjectHandle handle, PgCustomType type) in definition.CustomTypes.ToList())
        {
            if (Resolve(handle, type is PgCustomType.Domain ? "DOMAIN" : "TYPE", type.Name.ToString(), type.Owner) is { } owner)
            {
                definition.CustomTypes[handle] = type with { Owner = owner };
            }
        }
        Complete(definition.Functions, "FUNCTION", function => function.Owner,
            (function, owner) => function with { Owner = owner });
        Complete(definition.Procedures, "PROCEDURE", procedure => procedure.Owner,
            (procedure, owner) => procedure with { Owner = owner });
        CompleteSequences(definition);
        return _errors;
    }

    private void CompleteSequences(PgDefinition definition)
    {
        foreach ((ObjectHandle handle, PgSequence sequence) in definition.Sequences.ToList())
        {
            if (sequence.OwnedBy is not { } column
                || !definition.Tables.TryGetValue(ObjectHandle.Create(column.Table, _config.NameHandling), out PgTable? table))
            {
                if (Resolve(handle, "SEQUENCE", sequence.Name.ToString(), sequence.Owner) is { } owner)
                {
                    definition.Sequences[handle] = sequence with { Owner = owner };
                }
                continue;
            }

            if (table.Owner is not { } tableOwner)
            {
                // The table's missing owner has already been reported.
                continue;
            }
            if (sequence.Owner == null)
            {
                definition.Sequences[handle] = sequence with { Owner = tableOwner };
            }
            else if (sequence.Owner != tableOwner)
            {
                // Sequence owners at this point come only from ALTER SEQUENCE ... OWNER TO.
                throw new DefinitionException.ConflictingOwnedSequenceOwner(sequence.Name, column.Table,
                    _sequenceOwnerSources[handle]);
            }
        }
    }

    private void Complete<T>(DatabaseObjectDict<T> objects, string objectType, Func<T, Identifier?> getOwner,
        Func<T, Identifier, T> withOwner)
        where T : IHaveObjectIdentifierName, IEquatable<T>
    {
        foreach ((ObjectHandle handle, T value) in objects.ToList())
        {
            string name = value is PgStoredFunction or PgStoredProcedure ? handle.ToString() : value.Name.ToString();
            if (Resolve(handle, objectType, name, getOwner(value)) is { } owner)
            {
                objects[handle] = withOwner(value, owner);
            }
        }
    }

    private Identifier? Resolve(ObjectHandle handle, string objectType, string name, Identifier? explicitOwner)
    {
        if (explicitOwner != null)
        {
            return null;
        }
        if (_config.DefaultOwner is { } defaultOwner)
        {
            return defaultOwner;
        }
        _errors.Add(new DefinitionException.MissingOwner(objectType, name, _sourceManager.GetSourceRef(handle)));
        return null;
    }
}
