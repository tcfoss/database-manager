using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects;

public record PgTable(ObjectIdentifier Name, SqlValueList<PgColumn> Columns) : IDatabaseObject<CreateTable>
{
    public bool Unlogged { get; init; }
    public Identifier? Owner { get; init; }
    public PgReplicaIdentity? ReplicaIdentity { get; init; }
    public bool? RowSecurityEnabled { get; init; }
    public bool? RowSecurityForced { get; init; }
    public DatabaseComponentDict<PgPolicy> Policies { get; init; } = [];
    public Identifier? AccessMethod { get; init; }
    public Identifier? Tablespace { get; init; }
    public PgPartitioning? PartitionBy { get; init; }
    public PgTablePartition? PartitionOf { get; init; }
    public PgPrimaryKey? PrimaryKey { get; init; }
    public DatabaseComponentDict<PgTableConstraint.Unique> UniqueConstraints { get; init; } = [];
    public DatabaseComponentDict<PgTableConstraint.ForeignKey> ForeignKeys { get; init; } = [];
    public DatabaseComponentDict<PgTableConstraint.Check> Checks { get; init; } = [];
    public DatabaseComponentDict<PgTableConstraint.Exclusion> Exclusions { get; init; } = [];
    public DatabaseComponentDict<PgIndex> Indexes { get; init; } = [];
    public SqlValueList<PgInheritedIndex> InheritedIndexes { get; init; } = [];
    public SqlValueList<PgInheritedConstraint> InheritedConstraints { get; init; } = [];

    public IEnumerable<CreateIndex> ToCreateIndexStatements(bool includeSchema, DifferFormatManager manager)
    {
        return Indexes.Values.Select(index => index.ToCreateStatement(Name, includeSchema, manager));
    }

    public IEnumerable<CreatePolicy> ToCreatePolicyStatements(bool includeSchema)
    {
        ObjectName table = Name.ToObjectName(includeSchema ? 2 : 1);
        return Policies.Values.Select(policy => policy.ToCreateStatement(table));
    }

    public AlterTable? ToAlterStateStatement(bool includeSchema)
    {
        SqlValueList<AlterTableOperation> operations = [];
        if (ReplicaIdentity is { } identity)
        {
            operations.Add(identity switch
            {
                PgReplicaIdentity.Mode mode => new AlterTableOperation.PgReplicaIdentity(mode.Value),
                PgReplicaIdentity.UsingIndex index => new AlterTableOperation.PgReplicaIdentityUsingIndex(index.Index)
            });
        }
        if (RowSecurityEnabled is { } enabled)
        {
            operations.Add(new AlterTableOperation.PgRowSecurity(enabled ? PgRowSecurityMode.Enable : PgRowSecurityMode.Disable));
        }
        if (RowSecurityForced is { } forced)
        {
            operations.Add(new AlterTableOperation.PgRowSecurity(forced ? PgRowSecurityMode.Force : PgRowSecurityMode.NoForce));
        }
        if (Owner is { } owner)
        {
            operations.Add(new AlterTableOperation.PgRelation(new PgAlterRelationOperation.OwnerTo(new Account.Identity(owner))));
        }
        return operations.Count == 0 ? null : new AlterTable(Name.ToObjectName(includeSchema ? 2 : 1), operations);
    }

    public IEnumerable<AlterIndexAttachPartition> ToAttachIndexStatements(bool includeSchema)
    {
        foreach (PgInheritedIndex.Existing inherited in InheritedIndexes.OfType<PgInheritedIndex.Existing>())
        {
            if (!inherited.ExplicitlyAttached)
            {
                continue;
            }
            Identifier parentIndexName = inherited.ParentIndexName
                ?? throw new InvalidOperationException("An explicit index attachment must name the parent index.");
            SqlValueList<Identifier> parentParts = [];
            SqlValueList<Identifier> partitionParts = [];
            if (includeSchema)
            {
                parentParts.Add(inherited.ParentTable.Schema.ToSimpleIdentifier());
                partitionParts.Add(Name.Schema.ToSimpleIdentifier());
            }
            parentParts.Add(parentIndexName);
            partitionParts.Add(inherited.ChildIndexName);
            yield return new AlterIndexAttachPartition(new ObjectName(parentParts), new ObjectName(partitionParts));
        }
    }

    /// <summary>Reconstructs index adoptions to emit after the backing indexes have been created.</summary>
    public IEnumerable<AlterTable> ToAddIndexConstraintStatements(bool includeSchema)
    {
        var table = Name.ToObjectName(includeSchema ? 2 : 1);
        if (PrimaryKey is { } primary && ToAdoption(primary.BackingIndex, primary.Name, primary.Options, true) is { } primaryAdoption)
        {
            yield return primaryAdoption;
        }
        foreach (PgTableConstraint.Unique unique in UniqueConstraints.Values)
        {
            if (ToAdoption(unique.BackingIndex, unique.Name, unique.Options, false) is { } uniqueAdoption)
            {
                yield return uniqueAdoption;
            }
        }

        AlterTable? ToAdoption(PgBackingIndex index, Identifier name, PgConstraintOptions options, bool isPrimary)
        {
            if (index.AdoptionHasExplicitConstraintName is not { } explicitName)
            {
                return null;
            }
            Identifier indexName = index.Name ?? throw new InvalidOperationException($"Adopted index for constraint '{name}' must have a name.");
            return new AlterTable(table, [new AlterTableOperation.PgAddConstraint(
                new StatementTableConstraint.PgUsingIndex(indexName, isPrimary, explicitName ? name : null)
                {
                    PgOptions = options.ToStatementOptions()
                })]);
        }
    }

    internal bool IsAdoptedIndex(Identifier name)
    {
        return IsAdopted(PrimaryKey?.BackingIndex) || UniqueConstraints.Values.Any(unique => IsAdopted(unique.BackingIndex));

        bool IsAdopted(PgBackingIndex? backing)
        {
            return backing is { AdoptionHasExplicitConstraintName: not null } && backing.Name == name;
        }
    }

    public ObjectType ObjectType => ObjectType.Table;

    public CreateTable ToCreateStatement(bool includeSchema, DifferFormatManager manager)
    {
        var constraints = new SqlValueList<StatementTableConstraint>();
        if (PrimaryKey != null && PrimaryKey.BackingIndex.AdoptionHasExplicitConstraintName == null)
        {
            constraints.Add(PrimaryKey.ToStatementConstraint());
        }

        bool omitModifiersIfDefault = manager.Formatting.OmitModifiersIfDefault;
        constraints.AddRange(Checks.Values.Select(constraint => constraint.ToStatementConstraint(omitModifiersIfDefault)));
        constraints.AddRange(ForeignKeys.Values
            .Where(foreignKey => PartitionOf?.InheritedForeignKeys.Any(name => name.Name == foreignKey.Name.Name) != true)
            .Select(foreignKey => foreignKey.ToStatementConstraint(omitModifiersIfDefault)));
        constraints.AddRange(UniqueConstraints.Values.Where(unique => unique.BackingIndex.AdoptionHasExplicitConstraintName == null)
            .Select(unique => unique.ToStatementConstraint(omitModifiersIfDefault)));
        constraints.AddRange(Exclusions.Values.Select(exclusion => exclusion.ToStatementConstraint(omitModifiersIfDefault)));

        SqlValueList<StatementColumn> columns = Columns.Map<StatementColumn>(column =>
        {
            if (PartitionOf == null)
            {
                return column.ToStatementColumn(manager);
            }

            StatementColumn.Typed typedStatementColumn = (column with
            {
                Identity = null,
                Default = column.Default is ColumnOption.ColumnDefault.PgSequenceDefault ? null : column.Default
            }).ToStatementColumn(manager);

            SqlValueList<StatementColumnOption> options = typedStatementColumn.Options
                .Filter(opt => opt is not (StatementColumnOption.PgStorage or StatementColumnOption.PgCompression or StatementColumnOption.PgCollation));

            if (PartitionOf.NullDefaultOverrides.Any(name => name.Name == column.Name.Name) && column.Default == null)
            {
                options.Add(new StatementColumnOption.Default.DefaultValue(new Value.Null()));
            }

            return new StatementColumn.PgPartitionOverride(typedStatementColumn.Name, options);
        });
        Identifier? accessMethod = AccessMethod;
        Identifier? tablespace = Tablespace;
        PgTable? parent = manager.ParentTable as PgTable;
        if (omitModifiersIfDefault && manager.PgServerDefaults is { } defaults
            && (PartitionOf == null || parent != null && parent.Name == PartitionOf.Parent))
        {
            bool partitioned = PartitionBy != null;
            accessMethod = PgStorageDefaults.OmitIfDefault(accessMethod,
                PgStorageDefaults.GetTableAccessMethod(defaults, partitioned, parent: PartitionOf == null ? null : parent));
            tablespace = PgStorageDefaults.OmitIfDefault(tablespace,
                PgStorageDefaults.GetTableTablespace(defaults, partitioned, parent: PartitionOf == null ? null : parent));
        }
        return new CreateTable(Name.ToObjectName(includeSchema ? 2 : 1), columns, constraints)
        {
            PgOptions = Unlogged || PartitionBy != null || PartitionOf != null || AccessMethod != null || Tablespace != null
                ? new PgCreateTableOptions(Unlogged, null)
                {
                    PartitionBy = PartitionBy?.ToStatementPartitionBy(),
                    PartitionOf = PartitionOf?.ToStatementPartitionOf(includeSchema),
                    AccessMethod = accessMethod,
                    Tablespace = tablespace
                }
                : null
        };
    }

    public IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        return PgObjectReferences.AtCreation(context, () => GetDeclaredReferences(context));
    }

    private IEnumerable<ItemRef> GetDeclaredReferences(ReferencedItemsManager context)
    {
        if (PartitionOf != null)
        {
            using (context.Enter(ReferencedItemsContext.CreateTablePartitionParent))
            {
                ItemRef? parent = context.CreateObjectRef(PartitionOf.Parent.ToObjectName(2));
                if (parent != null)
                {
                    yield return parent;
                }
            }
        }
        using (context.Enter(ReferencedItemsContext.CreateTablePartitionExpression))
        {
            foreach (ItemRef item in GetExpressionReferences(PartitionBy?.Keys.Select(key => key.Expression) ?? [], context))
            {
                yield return item;
            }
            IEnumerable<Expression> bounds = PartitionOf?.Bound switch
            {
                PgPartitionBounds.List list => list.Values,
                PgPartitionBounds.Range range => range.From.Concat(range.To)
                    .OfType<PgPartitionBounds.RangeValue.ExpressionValue>().Select(value => value.Expression),
                _ => []
            };
            foreach (ItemRef item in GetExpressionReferences(bounds, context))
            {
                yield return item;
            }
        }
        using (context.Enter(ReferencedItemsContext.AlterColumnExpression))
        {
            foreach (PgColumn column in Columns)
            {
                foreach (ItemRef item in PgObjectReferences.GetTypeReferences(column.DataType, context))
                {
                    yield return item;
                }
                if (column.Collation is { } collation && context.CreateCollationRef(collation) is { } collationReference)
                {
                    yield return collationReference;
                }
                if (column.DefaultSequence is { } sequence && context.CreateSequenceRef(sequence) is { } sequenceRef)
                {
                    yield return sequenceRef;
                }
                if (column.Default is ColumnOption.ColumnDefault.DefaultExpression defaultExpression)
                {
                    foreach (ItemRef item in GetExpressionReferences([defaultExpression.Expression], context))
                    {
                        yield return item;
                    }
                }
                if (column.Generated is ColumnOption.Generated.AsExpression generated)
                {
                    foreach (ItemRef item in GetExpressionReferences([generated.Expression], context))
                    {
                        yield return item;
                    }
                }
            }
        }
        using (context.Enter(ReferencedItemsContext.ConstraintTable))
        {
            foreach (PgTableConstraint.ForeignKey foreignKey in ForeignKeys.Values)
            {
                ItemRef? table = context.CreateObjectRef(foreignKey.ReferencedTable.ToObjectName(2));
                if (table != null)
                {
                    yield return table;
                }
            }
        }
        using (context.Enter(ReferencedItemsContext.ConstraintExpression))
        {
            foreach (ItemRef item in GetExpressionReferences(Checks.Values.Select(check => check.Expression), context))
            {
                yield return item;
            }
            foreach (PgTableConstraint.Exclusion exclusion in Exclusions.Values)
            {
                foreach (ItemRef item in GetExpressionReferences(
                    GetIndexExpressions(exclusion.Elements.Select(element => element.Key), exclusion.Predicate), context))
                {
                    yield return item;
                }
            }
        }
        foreach (PgIndex index in Indexes.Values)
        {
            foreach (ItemRef item in index.GetReferencedItems(Name, context))
            {
                yield return item;
            }
        }
        foreach (PgPolicy policy in Policies.Values)
        {
            using (context.Enter(ReferencedItemsContext.ConstraintExpression))
            {
                Expression?[] expressions = [policy.Using, policy.WithCheck];
                foreach (ItemRef item in GetExpressionReferences(expressions.OfType<Expression>(), context))
                {
                    yield return item;
                }
            }
        }
    }

    private static IEnumerable<Expression> GetIndexExpressions(IEnumerable<PgKeyPart> keys, Expression? predicate)
    {
        foreach (PgKeyPart.IndexExpression key in keys.OfType<PgKeyPart.IndexExpression>())
        {
            yield return key.Expression;
        }
        if (predicate != null)
        {
            yield return predicate;
        }
    }

    private static IEnumerable<ItemRef.ObjectNameRef> GetExpressionReferences(IEnumerable<Expression> expressions,
        ReferencedItemsManager context)
    {
        return expressions.SelectMany(expression => expression.GetReferencedItems(context)).OfType<ItemRef.ObjectNameRef>();
    }

    public PseudoTable ToPseudoTable()
    {
        return new PseudoTable(Name.Name, Name, [.. Columns.Select(column => column.Name.Name)], PseudoTableType.Table);
    }
}
