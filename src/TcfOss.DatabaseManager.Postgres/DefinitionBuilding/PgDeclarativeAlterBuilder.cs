using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

internal sealed class PgDeclarativeAlterBuilder(PgConfig config, INormalizeComponents normalizer)
{
    private readonly PgConfig _config = config;
    private readonly INormalizeComponents _normalizer = normalizer;
    private readonly List<PendingTargetedDeclaration<Operation>> _alters = [];
    private readonly Dictionary<ObjectHandle, SourceRef> _sequenceOwnerSources = [];

    /// <summary>The sources of explicit sequence owners, available after <see cref="Apply"/>.</summary>
    public IReadOnlyDictionary<ObjectHandle, SourceRef> SequenceOwnerSources => _sequenceOwnerSources;

    public void Add(AlterTable statement, SchemaIdentifier schema, SourceRef source,
        List<PendingTargetedDeclaration<StatementTableConstraint.PgUsingIndex>> adoptions)
    {
        if (statement.IfExists || statement.Only || statement.Operations.Count == 0)
        {
            throw Unsupported(statement, source);
        }

        var pending = new List<PendingTargetedDeclaration<Operation>>();
        var indexAdoptions = new List<PendingTargetedDeclaration<StatementTableConstraint.PgUsingIndex>>();
        foreach (AlterTableOperation operation in statement.Operations)
        {
            if (operation is AlterTableOperation.PgAddConstraint { Constraint: StatementTableConstraint.PgUsingIndex constraint })
            {
                indexAdoptions.Add(new(statement.Table, schema, constraint, source));
                continue;
            }
            Operation typed = operation switch
            {
                AlterTableOperation.PgRelation { Operation: PgAlterRelationOperation.OwnerTo owner } =>
                    ReadOwner(statement.Table, TargetKind.Table, owner.Owner, source),
                AlterTableOperation.PgReplicaIdentity { Mode: { } mode } =>
                    new Operation.ReplicaIdentity(new PgReplicaIdentity.Mode(mode)),
                AlterTableOperation.PgReplicaIdentityUsingIndex { Index: { } index } =>
                    new Operation.ReplicaIdentity(new PgReplicaIdentity.UsingIndex(index)),
                AlterTableOperation.PgRowSecurity { Mode: { } mode } =>
                    new Operation.RowSecurity(mode),
                _ => throw Unsupported(statement, source)
            };
            pending.Add(new(statement.Table, schema, typed, source));
        }
        _alters.AddRange(pending);
        adoptions.AddRange(indexAdoptions);
    }

    public void AddOwner(Statement statement, SchemaIdentifier schema, SourceRef source)
    {
        (ObjectName name, TargetKind kind, Account owner) = statement switch
        {
            AlterSequence { IfExists: false, Operation: PgAlterSequenceOperation.OwnerTo { Owner: { } role } } sequence =>
                (sequence.Name, TargetKind.Sequence, role),
            AlterMaterializedView { IfExists: false, Operations: [PgAlterRelationOperation.OwnerTo { Owner: { } role }] } view =>
                (view.Name, TargetKind.MaterializedView, role),
            PgAlterObjectOwner { IfExists: false, Owner: { } role } alter =>
                (alter.Name, alter.Kind switch
                {
                    { Kind: PgOwnerObjectKind.ValueKind.View } => TargetKind.View,
                    { Kind: PgOwnerObjectKind.ValueKind.Type } => TargetKind.Type,
                    { Kind: PgOwnerObjectKind.ValueKind.Domain } => TargetKind.Domain,
                    { Kind: PgOwnerObjectKind.ValueKind.Collation } => TargetKind.Collation,
                    _ => throw new DefensiveGuardException("PostgreSQL owner object kind", alter.Kind.ToString())
                }, role),
            _ => throw Unsupported(statement, source)
        };
        _alters.Add(new(name, schema, ReadOwner(name, kind, owner, source), source));
    }

    private Operation.Owner ReadOwner(ObjectName target, TargetKind kind, Account role, SourceRef source)
    {
        Identifier owner = NormalizeNamedRole(role, _normalizer)
            ?? throw new DefinitionException.OwnerRequiresNamedRole(
                kind == TargetKind.MaterializedView ? "MATERIALIZED VIEW" : kind.ToString().ToUpperInvariant(),
                target.ToSql(), role, source);
        return new Operation.Owner(kind, owner);
    }

    public void Apply(PgDefinition definition)
    {
        foreach ((ObjectName target, SchemaIdentifier schema, Operation operation, SourceRef source) in _alters)
        {
            TargetKind kind = operation is Operation.Owner ownership ? ownership.Kind : TargetKind.Table;
            ObjectHandle handle = ResolveTarget(definition, target, schema, kind, source);
            switch (operation)
            {
                case Operation.Owner owner:
                    ApplyOwner(definition, handle, owner, source);
                    if (owner.Kind == TargetKind.Sequence)
                    {
                        _sequenceOwnerSources.Add(handle, source);
                    }
                    break;
                case Operation.ReplicaIdentity identity:
                    PgTable table = definition.Tables[handle];
                    RequireUnset(table.ReplicaIdentity != null, "REPLICA IDENTITY", handle, source);
                    PgReplicaIdentity binding = identity.Value is PgReplicaIdentity.UsingIndex index
                        ? new PgReplicaIdentity.UsingIndex(ResolveReplicaIndex(table, index.Index, source))
                        : identity.Value;
                    definition.Tables[handle] = table with { ReplicaIdentity = binding };
                    break;
                case Operation.RowSecurity security:
                    definition.Tables[handle] = ApplyRowSecurity(definition.Tables[handle], handle, security.Mode, source);
                    break;
            }
        }
    }

    internal static ObjectHandle ResolveTable(PgDefinition definition, PgConfig config, ObjectName target,
        SchemaIdentifier schema, SourceRef source)
    {
        return ResolveTarget(definition, config, target, schema, TargetKind.Table, source);
    }

    private ObjectHandle ResolveTarget(PgDefinition definition, ObjectName target, SchemaIdentifier schema,
        TargetKind kind, SourceRef source)
    {
        return ResolveTarget(definition, _config, target, schema, kind, source);
    }

    private static ObjectHandle ResolveTarget(PgDefinition definition, PgConfig config, ObjectName target,
        SchemaIdentifier schema, TargetKind kind, SourceRef source)
    {
        bool isType = kind is TargetKind.Type or TargetKind.Domain;
        foreach (ObjectHandle candidate in config.GetCandidateHandles(target, schema))
        {
            if (kind == TargetKind.Collation)
            {
                ObjectHandle collation = candidate with { NameScope = PgNameScopes.Collation };
                if (definition.Collations.ContainsKey(collation))
                {
                    return collation;
                }
            }
            else if (isType)
            {
                ObjectHandle type = candidate with { NameScope = PgNameScopes.Type };
                if (definition.CustomTypes.TryGetValue(type, out PgCustomType? declaration)
                    && (declaration is PgCustomType.Domain) == (kind == TargetKind.Domain))
                {
                    return type;
                }
                if (definition.TypeIdentities.ContainsKey(type))
                {
                    break;
                }
            }
            else
            {
                bool table = definition.Tables.ContainsKey(candidate);
                bool view = definition.Views.ContainsKey(candidate);
                bool materialized = definition.MaterializedViews.ContainsKey(candidate);
                bool sequence = definition.Sequences.ContainsKey(candidate);
                if (kind switch
                {
                    TargetKind.Table => table,
                    TargetKind.View => view,
                    TargetKind.MaterializedView => materialized,
                    TargetKind.Sequence => sequence,
                    _ => throw new DefensiveGuardException("PostgreSQL relation target kind", kind.ToString(), "Type and domain targets are resolved before relation targets.")
                })
                {
                    return candidate;
                }
                if (table || view || materialized || sequence)
                {
                    break;
                }
            }
        }
        throw new SqlSyntaxException.SelectIdentifierNotFound($"{kind} {target.ToSql()}", source);
    }

    private static void ApplyOwner(PgDefinition definition, ObjectHandle handle, Operation.Owner operation, SourceRef source)
    {
        Identifier owner = operation.Role;
        Identifier? previous = operation.Kind switch
        {
            TargetKind.Table => definition.Tables[handle].Owner,
            TargetKind.View => definition.Views[handle].Owner,
            TargetKind.MaterializedView => definition.MaterializedViews[handle].Owner,
            TargetKind.Sequence => definition.Sequences[handle].Owner,
            TargetKind.Collation => definition.Collations[handle].Owner,
            _ => definition.CustomTypes[handle].Owner
        };
        RequireUnset(previous != null, "OWNER TO", handle, source);
        switch (operation.Kind)
        {
            case TargetKind.Table:
                definition.Tables[handle] = definition.Tables[handle] with { Owner = owner };
                break;
            case TargetKind.View:
                definition.Views[handle] = definition.Views[handle] with { Owner = owner };
                break;
            case TargetKind.MaterializedView:
                definition.MaterializedViews[handle] = definition.MaterializedViews[handle] with { Owner = owner };
                break;
            case TargetKind.Sequence:
                definition.Sequences[handle] = definition.Sequences[handle] with { Owner = owner };
                break;
            case TargetKind.Collation:
                definition.Collations[handle] = definition.Collations[handle] with { Owner = owner };
                break;
            default:
                definition.CustomTypes[handle] = definition.CustomTypes[handle] with { Owner = owner };
                break;
        }
    }

    internal static Identifier? NormalizeNamedRole(Account role, INormalizeComponents normalizer)
    {
        if (role is not Account.Identity { Name: { QuoteStyle: ExtendedQuoteStyle.None or ExtendedQuoteStyle.Ansi } name })
        {
            return null;
        }
        var identifier = new Identifier(name.Name, name.QuoteStyle == ExtendedQuoteStyle.Ansi ? QuoteStyle.Ansi : QuoteStyle.None)
        {
            Source = name.Source
        };
        return NormalizeNamedRole(identifier, normalizer);
    }

    /// <summary>
    /// Normalizes a role name so source declarations, configuration, and catalog role names compare equal.
    /// Returns null for names that PostgreSQL treats as PUBLIC or rejects as reserved.
    /// </summary>
    internal static Identifier? NormalizeNamedRole(Identifier role, INormalizeComponents normalizer)
    {
        Identifier normalized = normalizer.NormalizeSingleIdentifier(role, IdentifierQuotationHandling.OnlyIfSpecial);
        return normalized.Name is "" or "public" or "none" ? null : normalized;
    }

    private static PgTable ApplyRowSecurity(PgTable table, ObjectHandle handle, PgRowSecurityMode mode, SourceRef source)
    {
        if (mode == PgRowSecurityMode.Enable || mode == PgRowSecurityMode.Disable)
        {
            RequireUnset(table.RowSecurityEnabled.HasValue, "ROW LEVEL SECURITY", handle, source);
            return table with { RowSecurityEnabled = mode == PgRowSecurityMode.Enable };
        }
        RequireUnset(table.RowSecurityForced.HasValue, "FORCE ROW LEVEL SECURITY", handle, source);
        return table with { RowSecurityForced = mode == PgRowSecurityMode.Force };
    }

    private Identifier ResolveReplicaIndex(PgTable table, Identifier name, SourceRef source)
    {
        Handle handle = Handle.Create(name, _config.NameHandling);
        bool Matches(Identifier indexName)
        {
            return Handle.Create(indexName, _config.NameHandling) == handle;
        }

        PgPrimaryKey? primary = table.PrimaryKey;
        PgTableConstraint.Unique? unique = table.UniqueConstraints.Values.FirstOrDefault(item => Matches(item.BackingIndex.Name ?? item.Name));
        bool isPrimary = primary != null && Matches(primary.BackingIndex.Name ?? primary.Name);
        PgConstraintOptions? constraint = isPrimary ? primary!.Options : unique?.Options;
        Identifier resolved;
        IEnumerable<Identifier> columns;
        if (table.Indexes.TryGetValue(name, out PgIndex? index))
        {
            PgIndexDefinition definition = index.Definition;
            if (!definition.Unique || definition.Predicate != null || definition.Columns.Any(key => key is not PgKeyPart.Column))
            {
                throw Invalid("the index must be unique, non-partial, and use only plain column keys");
            }
            resolved = index.Name;
            columns = definition.Columns.Cast<PgKeyPart.Column>().Select(key => key.Name);
        }
        else if (isPrimary)
        {
            // Adopted backing indexes remain in Indexes, so inline constraint indexes take the constraint name.
            resolved = primary!.Name;
            columns = primary.Columns;
        }
        else if (unique != null)
        {
            resolved = unique.Name;
            columns = unique.Columns;
        }
        else
        {
            throw Invalid("the index is not declared on the table");
        }
        if (constraint?.Deferrable == true)
        {
            throw Invalid("the index backs a deferrable constraint");
        }
        if (columns.Any(key => !table.Columns.Any(column => column.Name.Name == key.Name
            && column.Nullability is ColumnOption.Nullability.NotNull)))
        {
            throw Invalid("all index key columns must be NOT NULL");
        }
        return resolved;

        DefinitionException.InvalidReplicaIdentity Invalid(string reason)
        {
            return new DefinitionException.InvalidReplicaIdentity(table.Name, name, reason, source);
        }
    }

    private static void RequireUnset(bool isSet, string attribute, ObjectHandle target, SourceRef source)
    {
        if (isSet)
        {
            throw new SqlSyntaxException.DuplicateObject($"{attribute} for {target}", source);
        }
    }

    private static DefinitionException Unsupported(Statement statement, SourceRef source)
    {
        return new DefinitionException($"{statement.GetType().Name} statement", source);
    }

    private enum TargetKind
    {
        Table,
        View,
        MaterializedView,
        Sequence,
        Type,
        Domain,
        Collation
    }

    private closed record Operation
    {
        public sealed record Owner(TargetKind Kind, Identifier Role) : Operation;
        public sealed record ReplicaIdentity(PgReplicaIdentity Value) : Operation;
        public sealed record RowSecurity(PgRowSecurityMode Mode) : Operation;
    }
}
