using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgPartitionResolver(
    PgConfig config,
    IReadOnlyDictionary<ObjectHandle, PgTableBuilder> tableBuilders,
    PgTypeResolutionManager typeManager,
    PgTypeDefaultsResolver typeDefaultResolver,
    ComponentNormalizer componentNormalizer,
    SourceManager sources,
    IReadOnlyList<PendingDeclaration<AlterIndexAttachPartition>> indexAttachments)
{
    private readonly PgConfig _config = config;
    private readonly IReadOnlyDictionary<ObjectHandle, PgTableBuilder> _tableBuilders = tableBuilders;
    private readonly PgTypeResolutionManager _typeManager = typeManager;
    private readonly PgTypeDefaultsResolver _typeDefaultResolver = typeDefaultResolver;
    private readonly ComponentNormalizer _componentNormalizer = componentNormalizer;
    private readonly SourceManager _sources = sources;
    private readonly IReadOnlyList<PendingDeclaration<AlterIndexAttachPartition>> _indexAttachments = indexAttachments;

    private readonly DatabaseObjectDict<PgTable> _tables = [with(config.NameHandling)];
    private readonly List<ObjectHandle> _resolving = [];
    private readonly HashSet<ObjectHandle> _defaultParents = [];

    public DatabaseObjectDict<PgTable> Resolve()
    {
        foreach (ObjectHandle handle in _tableBuilders.Keys)
        {
            Resolve(handle);
        }
        foreach (PendingDeclaration<AlterIndexAttachPartition> attachment in _indexAttachments)
        {
            AttachIndex(attachment);
        }
        return _tables;
    }

    private PgTable Resolve(ObjectHandle handle)
    {
        if (_tables.TryGetValue(handle, out PgTable? table))
        {
            return table;
        }
        PgTableBuilder builder = _tableBuilders[handle];
        int cycleStart = _resolving.IndexOf(handle);
        if (cycleStart >= 0)
        {
            ObjectIdentifier[] cycle = [.. _resolving.Skip(cycleStart).Append(handle).Select(item => _tableBuilders[item].Name)];
            throw new SqlSyntaxException.CyclicPartitionDependency(cycle, _sources.GetSourceRef(handle));
        }

        _resolving.Add(handle);
        try
        {
            if (builder.PartitionOf is { } partition)
            {
                if (partition.Parent.Values.Count is < 1 or > 3)
                {
                    throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "partition parent " + partition.Parent.ToSql(), partition.SourceRef);
                }
                ObjectHandle? parentHandle = null;
                foreach (ObjectHandle candidate in _config.GetCandidateHandles(partition.Parent, builder.Name.Schema))
                {
                    if (_tableBuilders.ContainsKey(candidate))
                    {
                        parentHandle = candidate;
                        break;
                    }
                }
                if (parentHandle == null)
                {
                    throw new SqlSyntaxException.PartitionParentNotFound(partition.Parent, builder.Name, partition.SourceRef);
                }

                PgTable parent = Resolve(parentHandle.Value);
                if (parent.PartitionBy == null)
                {
                    throw new SqlSyntaxException.InvalidPartitionDefinition(builder.Name, "the parent is not partitioned", partition.SourceRef);
                }

                if (builder.HasPrimaryKey && HasInheritedPrimaryKey(parent))
                {
                    throw new SqlSyntaxException.InvalidPartitionDefinition(builder.Name,
                        "a local primary key conflicts with the automatically inherited primary key", partition.SourceRef);
                }

                ValidateBound(builder.Name, partition.Bound, parent.PartitionBy, partition.SourceRef);
                if (partition.Bound is PgPartitionBounds.DefaultPartition && !_defaultParents.Add(parentHandle.Value))
                {
                    throw new SqlSyntaxException.InvalidPartitionDefinition(builder.Name, "the parent already has a DEFAULT partition", partition.SourceRef);
                }

                table = BuildPartitionOfTable(builder, parent, partition,
                    new InheritedExpressionNormalizer(_config, _componentNormalizer, parent.Name, builder.Name));
            }
            else
            {
                table = builder.ToTable(_typeManager, _typeDefaultResolver);
            }
            ValidateKeys(table, _sources.GetSourceRef(handle));
            _tables.Add(handle, table);
            return table;
        }
        finally
        {
            _resolving.RemoveAt(_resolving.Count - 1);
        }
    }

    private PgTable BuildPartitionOfTable(PgTableBuilder tableBuilder, PgTable parent, PgTableBuilder.PrePartition partitionOf,
        INormalizeSql inheritedExpressionNormalizer)
    {
        ObjectIdentifier name = tableBuilder.Name;
        var helper = new PgTableBuildingHelper(_componentNormalizer, inheritedExpressionNormalizer);
        var overrides = new Dictionary<string, StatementColumn.PgPartitionOverride>();

        foreach (StatementColumn column in partitionOf.Statement.Columns)
        {
            if (column is not StatementColumn.PgPartitionOverride localPartitionOverride)
            {
                throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "typed partition columns", partitionOf.SourceRef);
            }

            string columnName = Handle.GetNamePart(_componentNormalizer.NormalizeSingleIdentifier(localPartitionOverride.Name), _config.NameHandling);
            if (!parent.Columns.Any(item => item.Name.Name == columnName))
            {
                throw new SqlSyntaxException.SelectIdentifierNotFound(columnName, partitionOf.SourceRef);
            }

            if (!overrides.TryAdd(columnName, localPartitionOverride))
            {
                throw new SqlSyntaxException.DuplicateColumn(columnName, name, partitionOf.SourceRef);
            }
        }

        var updatedColumns = new SqlValueList<PgColumn>(parent.Columns.Count);

        foreach (PgColumn parentCol in parent.Columns)
        {
            ColumnIdentifier newName = parentCol.Name with { Table = name, Source = partitionOf.SourceRef };
            overrides.TryGetValue(newName.Name, out StatementColumn.PgPartitionOverride? columnOverrides);
            SqlValueList<StatementColumnOption> localOptions = columnOverrides?.Options ?? [];

            PgColumn column = parentCol with
            {
                Name = newName,
                Nullability = parentCol.NullabilityOptions.NoInherit ? new ColumnOption.Nullability.Null() : parentCol.Nullability,
                NullabilityOptions = parentCol.NullabilityOptions.NoInherit ? new PgConstraintOptions() : parentCol.NullabilityOptions,
                Generated = parentCol.Generated is { } generated ? generated with
                {
                    Expression = inheritedExpressionNormalizer.NormalizeExpressionNoFlatten(generated.Expression),
                    NormalizedExpression = inheritedExpressionNormalizer.NormalizeExpression(generated.Expression)
                } : null,
                Default = parentCol.Default is ColumnOption.ColumnDefault.DefaultExpression expression ? expression with
                {
                    Expression = inheritedExpressionNormalizer.NormalizeExpressionNoFlatten(expression.Expression),
                    NormalizedExpression = inheritedExpressionNormalizer.NormalizeExpression(expression.Expression)
                } : parentCol.Default
            };

            var seenOptions = new BuilderDuplicateGuard("column", newName.ToSimpleIdentifier());
            foreach (StatementColumnOption option in localOptions)
            {
                seenOptions.AddGuarded(option, partitionOf.SourceRef);
                switch (option)
                {
                    case StatementColumnOption.Default stmtDefault:
                        if (stmtDefault.PgOptions != null)
                        {
                            throw new DefinitionException("CreateTable PostgreSQL column constraint options", partitionOf.SourceRef);
                        }
                        if (parentCol.Generated != null)
                        {
                            throw new SqlSyntaxException.InvalidPartitionDefinition(name, "a generated column cannot acquire an ordinary default", partitionOf.SourceRef);
                        }
                        if (parentCol.Identity != null)
                        {
                            throw new SqlSyntaxException.MutuallyExclusive("IDENTITY", "DEFAULT", "column", newName.Name, partitionOf.SourceRef);
                        }
                        if (stmtDefault is StatementColumnOption.Default.DefaultExpression defExpr)
                        {
                            ValidatePartitionLocalExpression(defExpr.Expression, name, partitionOf.SourceRef);
                        }
                        ColumnOption.ColumnDefault colDefault = helper.ConstructColumnDefault(stmtDefault);
                        column = column with { Default = PgTableBuildingHelper.FinalizeColumnDefault(colDefault, column.DataType, _typeDefaultResolver) };
                        break;
                    case StatementColumnOption.Generated.AsExpression stmtGen:
                        GenerationMode mode = stmtGen.ModeGiven ? stmtGen.Mode : _config.AttributeDefaults.GeneratedColumnMode;
                        if (parentCol.Generated == null || mode != parentCol.Generated.Mode)
                        {
                            throw new SqlSyntaxException.InvalidPartitionDefinition(name, "local generation must match the parent's generation kind", partitionOf.SourceRef);
                        }
                        ValidatePartitionLocalExpression(stmtGen.Expression, name, partitionOf.SourceRef);
                        (Expression genNorm, Expression genFlat) = helper.GetNormalizedExpressions(stmtGen.Expression);
                        ColumnOption.Generated.AsExpression colGen = new(genNorm, mode)
                        {
                            NormalizedExpression = genFlat
                        };
                        column = column with { Generated = colGen };
                        break;
                    case StatementColumnOption.Nullability nullability:
                        if (nullability is StatementColumnOption.Nullability.Null && parentCol.Nullability is ColumnOption.Nullability.NotNull && !parentCol.NullabilityOptions.NoInherit)
                        {
                            throw new SqlSyntaxException.InvalidPartitionDefinition(name, "a local NULL clause cannot weaken inherited NOT NULL", partitionOf.SourceRef);
                        }
                        (PgConstraintOptions nOpts, ColumnOption.Nullability realNullability) = helper.ConstructNullability(nullability, newName, partitionOf.SourceRef);
                        column = column with { NullabilityOptions = nOpts, Nullability = realNullability };
                        break;
                    case StatementColumnOption.PrimaryKey or StatementColumnOption.Unique:
                        break;
                    case StatementColumnOption.CheckConstraint check:
                        ValidatePartitionLocalExpression(check.Expression, name, partitionOf.SourceRef);
                        break;
                    default:
                        throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "partition column " + option.DuplicateCheckKey, partitionOf.SourceRef);
                }
            }

            updatedColumns.Add(column);
        }

        foreach (StatementTableConstraint constraint in partitionOf.Statement.Constraints)
        {
            IEnumerable<Expression> localExpressions = constraint switch
            {
                StatementTableConstraint.Check check => [check.Expression],
                StatementTableConstraint.PgExclusion exclusion => exclusion.Elements.Select(element => element.Key)
                    .OfType<StatementKeyPart.IndexExpression>().Select(key => key.Expression)
                    .Concat(exclusion.Predicate == null ? [] : new[] { exclusion.Predicate }),
                _ => []
            };
            foreach (Expression expression in localExpressions)
            {
                ValidatePartitionLocalExpression(expression, name, partitionOf.SourceRef);
            }
        }

        PgTable result = tableBuilder.ToTable(updatedColumns, _typeManager);

        DatabaseComponentDict<PgTableConstraint.Check> checks = result.Checks.Map(c => c with
        {
            Expression = inheritedExpressionNormalizer.NormalizeExpressionNoFlatten(c.Expression),
            NormalizedExpression = inheritedExpressionNormalizer.NormalizeExpression(c.Expression)
        });

        DatabaseComponentDict<PgTableConstraint.Exclusion> exclusions = result.Exclusions.Map(e => e with
        {
            Elements = e.Elements.Map(element => element with
            {
                Key = element.Key is PgKeyPart.IndexExpression key ? key with
                {
                    Expression = inheritedExpressionNormalizer.NormalizeExpressionNoFlatten(key.Expression),
                    NormalizedExpression = inheritedExpressionNormalizer.NormalizeExpression(key.Expression)
                } : element.Key
            }),
            Predicate = e.Predicate == null ? null : inheritedExpressionNormalizer.NormalizeExpressionNoFlatten(e.Predicate),
            NormalizedPredicate = e.Predicate == null ? null : inheritedExpressionNormalizer.NormalizeExpression(e.Predicate)
        });
        (SqlValueList<PgInheritedIndex> inheritedIndexes, SqlValueList<PgInheritedConstraint> inheritedConstraints) =
            InheritIndexesAndConstraints(result, parent, inheritedExpressionNormalizer);

        HashSet<string> constraintNames =
        [
            .. result.UniqueConstraints.Values.Select(unique => unique.Name.Name),
            .. result.Exclusions.Values.Select(exclusion => exclusion.Name.Name),
            .. result.PrimaryKey == null ? [] : new[] { result.PrimaryKey.Name.Name },
            .. result.ForeignKeys.Values.Select(foreignKey => foreignKey.Name.Name),
        ];

        foreach (PgTableConstraint.ForeignKey foreignKey in parent.ForeignKeys.Values)
        {
            if (checks.ContainsKey(foreignKey.Name) || !constraintNames.Add(foreignKey.Name.Name))
            {
                throw new SqlSyntaxException.SpecifiedMoreThanOnce(foreignKey.Name.Name, "table", name, partitionOf.SourceRef);
            }
            result.ForeignKeys.Add(foreignKey.Name, foreignKey with
            {
                Columns = [.. foreignKey.Columns],
                ReferencedColumns = [.. foreignKey.ReferencedColumns]
            });
        }

        foreach (PgTableConstraint.Check check in parent.Checks.Values.Where(check => !check.Options.NoInherit))
        {
            PgTableConstraint.Check inherited = check with
            {
                Expression = inheritedExpressionNormalizer.NormalizeExpressionNoFlatten(check.Expression),
                NormalizedExpression = inheritedExpressionNormalizer.NormalizeExpression(check.Expression)
            };
            if (constraintNames.Contains(check.Name.Name))
            {
                throw new SqlSyntaxException.SpecifiedMoreThanOnce(check.Name.Name, "table", name, partitionOf.SourceRef);
            }
            if (checks.TryGetValue(check.Name, out PgTableConstraint.Check? local))
            {
                if (local != inherited)
                {
                    throw new SqlSyntaxException.InvalidPartitionDefinition(name, "conflicting inherited CHECK " + check.Name.Name, partitionOf.SourceRef);
                }
            }
            else
            {
                checks.Add(check.Name, inherited);
            }
        }

        return result with
        {
            AccessMethod = partitionOf.Statement.PgOptions?.AccessMethod == null ? parent.AccessMethod ?? result.AccessMethod : result.AccessMethod,
            Tablespace = partitionOf.Statement.PgOptions?.Tablespace == null ? parent.Tablespace ?? result.Tablespace : result.Tablespace,
            Checks = checks,
            Exclusions = exclusions,
            InheritedIndexes = inheritedIndexes,
            InheritedConstraints = inheritedConstraints,
            PartitionOf = new PgTablePartition(parent.Name, partitionOf.Bound)
            {
                InheritedForeignKeys = [.. parent.ForeignKeys.Values.Select(foreignKey => foreignKey.Name)],
                NullDefaultOverrides = [.. overrides.Values
                    .Where(local => local.Options.Any(option => option is StatementColumnOption.Default)
                        && result.Columns.Single(column => column.Name.Name == _componentNormalizer.NormalizeSingleIdentifier(local.Name).Name).Default == null)
                    .Select(local => _componentNormalizer.NormalizeSingleIdentifier(local.Name))]
            }
        };
    }

    private static (SqlValueList<PgInheritedIndex> Indexes, SqlValueList<PgInheritedConstraint> Constraints) InheritIndexesAndConstraints(PgTable child, PgTable parent, INormalizeSql expressionNormalizer)
    {
        SqlValueList<PgInheritedIndex> indexes = [];
        SqlValueList<PgInheritedConstraint> constraints = [];
        List<(PgIndexDefinition Definition, Identifier? Name, PgInheritedConstraint? Constraint)> parentIndexes =
        [
            .. GetLocalIndexes(parent).Where(item => !item.Index.Only)
                .Select(item => (item.Index.Definition, (Identifier?)item.Index.Name, item.Constraint)),
            .. parent.InheritedIndexes.OfType<PgInheritedIndex.Generated>()
                .Select(inherited => (inherited.Definition, (Identifier?)null, inherited.Constraint))
        ];
        List<(PgIndex Index, PgInheritedConstraint? Constraint)> localIndexes = [.. GetLocalIndexes(child)];
        var usedLocalIndexes = new HashSet<Identifier>();

        foreach ((PgIndexDefinition parentDefinition, Identifier? parentName, PgInheritedConstraint? constraint) in parentIndexes)
        {
            PgIndexDefinition inheritedDefinition = RemapIndex(parentDefinition, expressionNormalizer);
            PgIndex? local = localIndexes.FirstOrDefault(item =>
                (constraint == null || item.Constraint != null)
                && !usedLocalIndexes.Contains(item.Index.Name)
                && item.Index.Definition.IsPartitionCompatibleWith(inheritedDefinition)).Index;
            PgInheritedConstraint? inheritedConstraint = constraint == null
                ? null
                : constraint with { ParentTable = parent.Name };
            if (local == null)
            {
                indexes.Add(new PgInheritedIndex.Generated(inheritedDefinition, parent.Name, parentName) { Constraint = inheritedConstraint });
            }
            else
            {
                usedLocalIndexes.Add(local.Name);
                indexes.Add(new PgInheritedIndex.Existing(local.Definition, parent.Name, parentName, local.Name) { Constraint = inheritedConstraint });
            }
            AddInheritedConstraint(constraints, inheritedConstraint);
        }

        return (indexes, constraints);
    }

    private static void AddInheritedConstraint(SqlValueList<PgInheritedConstraint> constraints, PgInheritedConstraint? constraint)
    {
        if (constraint != null && !constraints.Any(existing => existing.ParentName == constraint.ParentName
            && existing.IsPrimary == constraint.IsPrimary && existing.Columns.Equals(constraint.Columns)))
        {
            constraints.Add(constraint);
        }
    }

    private static IEnumerable<(PgIndex Index, PgInheritedConstraint? Constraint)> GetLocalIndexes(PgTable table)
    {
        List<PgInheritedConstraint> constraints = GetLocalConstraints(table);
        foreach (PgIndex index in table.Indexes.Values)
        {
            PgInheritedConstraint? constraint = constraints.FirstOrDefault(candidate => candidate.ParentName == index.Name);
            yield return (index, constraint == null ? null : constraint with { NullsNotDistinct = index.Definition.NullsNotDistinct });
        }
        foreach (PgInheritedConstraint constraint in constraints)
        {
            Identifier name = constraint.ParentName
                ?? throw new InvalidOperationException("A table constraint must have an index name.");
            if (!table.Indexes.ContainsKey(name))
            {
                yield return (CreateConstraintIndex(table, name, constraint), constraint);
            }
        }
    }

    private static List<PgInheritedConstraint> GetLocalConstraints(PgTable table)
    {
        List<PgInheritedConstraint> constraints = [];
        if (table.PrimaryKey is { } primary)
        {
            constraints.Add(new PgInheritedConstraint(table.Name,
                primary.BackingIndex.Name ?? primary.Name, true, primary.Columns, primary.IncludedColumns, primary.Options));
        }
        constraints.AddRange(table.UniqueConstraints.Values.Select(unique =>
            new PgInheritedConstraint(table.Name, unique.BackingIndex.Name ?? unique.Name, false,
                unique.Columns, unique.IncludedColumns, unique.Options)
            {
                NullsNotDistinct = unique.NullsDistinct == false
            }));
        return constraints;
    }

    private static PgIndex CreateConstraintIndex(PgTable table, Identifier name, PgInheritedConstraint constraint)
    {
        SqlValueList<PgKeyPart> columns = [.. constraint.Columns.Select(column => (PgKeyPart)new PgKeyPart.Column(column))];
        PgBackingIndex backing = constraint.IsPrimary
            ? table.PrimaryKey!.BackingIndex
            : table.UniqueConstraints.Values.Single(unique => (unique.BackingIndex.Name ?? unique.Name) == name).BackingIndex;
        var definition = new PgIndexDefinition(columns)
        {
            Unique = true,
            Method = IndexMethod.Default,
            NullsNotDistinct = constraint.NullsNotDistinct,
            Tablespace = backing.Tablespace,
            FillFactor = backing.FillFactor,
            Buffering = backing.Buffering,
            DeduplicateItems = backing.DeduplicateItems,
            IncludedColumns = constraint.IncludedColumns
        };
        return new PgIndex(definition) { Name = name };
    }

    private static PgIndexDefinition RemapIndex(PgIndexDefinition index, INormalizeSql expressionNormalizer)
    {
        return index with
        {
            Columns = index.Columns.Map(part => part is PgKeyPart.IndexExpression expression
                ? expression with
                {
                    Expression = expressionNormalizer.NormalizeExpressionNoFlatten(expression.Expression),
                    NormalizedExpression = expressionNormalizer.NormalizeExpression(expression.Expression)
                }
                : part),
            Predicate = index.Predicate == null ? null : expressionNormalizer.NormalizeExpressionNoFlatten(index.Predicate),
            NormalizedPredicate = index.Predicate == null ? null : expressionNormalizer.NormalizeExpression(index.Predicate)
        };
    }

    private void AttachIndex(PendingDeclaration<AlterIndexAttachPartition> pending)
    {
        (PgTable parent, PgIndex parentIndex, PgInheritedConstraint? parentConstraint) =
            ResolveIndex(pending.Statement.Index, pending.Schema, pending.SourceRef);
        (PgTable child, PgIndex childIndex, PgInheritedConstraint? childConstraint) =
            ResolveIndex(pending.Statement.Partition, pending.Schema, pending.SourceRef);
        if (parent.PartitionBy == null || child.PartitionOf?.Parent != parent.Name)
        {
            throw Invalid("the target index is not on a direct partition of the parent table");
        }

        PgInheritedIndex? prior = child.InheritedIndexes.FirstOrDefault(index =>
            index.ParentTable == parent.Name && index.ParentIndexName == parentIndex.Name);
        if (prior is PgInheritedIndex.Existing existing && existing.ChildIndexName == childIndex.Name)
        {
            int priorIndex = child.InheritedIndexes.IndexOf(prior);
            child.InheritedIndexes[priorIndex] = existing with { ExplicitlyAttached = true };
            return;
        }
        if (prior != null)
        {
            throw Invalid("another index is already attached for this partition");
        }
        if (child.InheritedIndexes.OfType<PgInheritedIndex.Existing>().Any(index => index.ChildIndexName == childIndex.Name))
        {
            throw Invalid("the child index is already attached to another parent index");
        }

        var expressionNormalizer = new InheritedExpressionNormalizer(_config, _componentNormalizer, parent.Name, child.Name);
        PgIndexDefinition expected = RemapIndex(parentIndex.Definition, expressionNormalizer);
        if (!expected.IsPartitionCompatibleWith(childIndex.Definition))
        {
            throw Invalid("the index definitions do not match");
        }
        if (parentConstraint != null && childConstraint == null)
        {
            throw Invalid("the parent index backs a constraint, but the child index does not");
        }

        PgInheritedConstraint? inheritedConstraint = parentConstraint != null
            ? parentConstraint with { ParentTable = parent.Name }
            : null;
        child.InheritedIndexes.Add(new PgInheritedIndex.Existing(childIndex.Definition, parent.Name, parentIndex.Name, childIndex.Name)
        {
            Constraint = inheritedConstraint,
            ExplicitlyAttached = true
        });
        AddInheritedConstraint(child.InheritedConstraints, inheritedConstraint);

        DefinitionException.InvalidIndexAttachment Invalid(string reason)
        {
            return new DefinitionException.InvalidIndexAttachment(pending.Statement.Partition, pending.Statement.Index, reason, pending.SourceRef);
        }
    }

    private (PgTable Table, PgIndex Index, PgInheritedConstraint? Constraint) ResolveIndex(ObjectName name, SchemaIdentifier schema, SourceRef source)
    {
        foreach (ObjectHandle candidate in _config.GetCandidateHandles(name, schema))
        {
            foreach (PgTable table in _tables.Values)
            {
                foreach ((PgIndex index, PgInheritedConstraint? constraint) in GetLocalIndexes(table))
                {
                    if (ObjectHandle.Create(new ObjectIdentifier(index.Name.Name, table.Name.Schema, index.Name.QuoteStyle),
                        _config.NameHandling) == candidate)
                    {
                        return (table, index, constraint);
                    }
                }
            }
        }
        throw new DefinitionException.InvalidIndexAttachment(name, name, "the index was not declared", source);
    }

    private void ValidatePartitionLocalExpression(Expression expression, ObjectIdentifier name, SourceRef? source)
    {
        foreach (SqlValueList<Identifier> identifiers in TableBuildingHelper.GetExpressionColumnReferences(expression))
        {
            if (identifiers.Count > 1
                && !IsOwnReference(identifiers.Map(_componentNormalizer.NormalizeSingleIdentifier), name, _config.NameHandling))
            {
                throw new SqlSyntaxException.InvalidPartitionDefinition(name, "local expressions must reference the partition's own row", source);
            }
        }
    }

    private bool HasInheritedPrimaryKey(PgTable table)
    {
        while (table.PrimaryKey == null && table.PartitionOf != null)
        {
            table = _tables[ObjectHandle.Create(table.PartitionOf.Parent, _config.NameHandling)];
        }
        return table.PrimaryKey != null;
    }

    private void ValidateKeys(PgTable table, SourceRef? source)
    {
        if (table.PartitionBy is not { } partitioning)
        {
            return;
        }
        if (partitioning.Keys.Count == 0 || partitioning.Strategy == PgPartitionStrategy.List && partitioning.Keys.Count != 1)
        {
            throw new SqlSyntaxException.InvalidPartitionDefinition(table.Name, "invalid partition key count", source);
        }
        foreach (PgPartitionKey key in partitioning.Keys)
        {
            foreach (SqlValueList<Identifier> identifiers in TableBuildingHelper.GetExpressionColumnReferences(key.Expression))
            {
                if (identifiers.Count > 1 && !IsOwnReference(identifiers, table.Name, _config.NameHandling))
                {
                    throw new SqlSyntaxException.InvalidPartitionDefinition(table.Name, "partition keys must reference the partitioned row", source);
                }
            }
            PgTableBuildingHelper.ValidateExpressionColumns(key.Expression, table, _config.NameHandling, source);
        }
    }

    private static bool IsOwnReference(SqlValueList<Identifier> parts, ObjectIdentifier table, NameHandling nameHandling)
    {
        return parts.Count is >= 2 and <= 4
            && Handle.GetNamePart(parts[^2], nameHandling) == table.Name
            && (parts.Count < 3 || Handle.GetNamePart(parts[^3], nameHandling) == table.Schema.Name)
            && (parts.Count < 4 || Handle.GetNamePart(parts[0], nameHandling) == table.Schema.Catalog.Name);
    }

    private static void ValidateBound(ObjectIdentifier name, PgPartitionBounds bound, PgPartitioning parent, SourceRef? source)
    {
        bool matches = bound switch
        {
            PgPartitionBounds.DefaultPartition => parent.Strategy != PgPartitionStrategy.Hash,
            PgPartitionBounds.List list => parent.Strategy == PgPartitionStrategy.List && list.Values.Count > 0,
            PgPartitionBounds.Range range => parent.Strategy == PgPartitionStrategy.Range
                && range.From.Count == parent.Keys.Count && range.To.Count == parent.Keys.Count
                && HasConsistentInfiniteSuffix(range.From) && HasConsistentInfiniteSuffix(range.To),
            PgPartitionBounds.Hash hash => parent.Strategy == PgPartitionStrategy.Hash
                && hash.Modulus > 0 && hash.Remainder >= 0 && hash.Remainder < hash.Modulus,
            _ => false
        };
        if (!matches)
        {
            throw new SqlSyntaxException.InvalidPartitionDefinition(name, "bound strategy, arity, or hash parameters do not match the parent", source);
        }
    }

    private static bool HasConsistentInfiniteSuffix(SqlValueList<PgPartitionBounds.RangeValue> values)
    {
        PgPartitionBounds.RangeValue? infinity = null;
        foreach (PgPartitionBounds.RangeValue value in values)
        {
            if (infinity is PgPartitionBounds.RangeValue.MinValue && value is not PgPartitionBounds.RangeValue.MinValue
                || infinity is PgPartitionBounds.RangeValue.MaxValue && value is not PgPartitionBounds.RangeValue.MaxValue)
            {
                return false;
            }
            if (value is PgPartitionBounds.RangeValue.MinValue or PgPartitionBounds.RangeValue.MaxValue)
            {
                infinity = value;
            }
        }
        return true;
    }

    private sealed class InheritedExpressionNormalizer(PgConfig config, ComponentNormalizer normalizer,
        ObjectIdentifier parent, ObjectIdentifier child) : PgExpressionNormalizer(config, normalizer)
    {
        protected override Expression NormalizeIdentifier(CompoundIdentifier identifier, bool inSelect = false)
        {
            if (!inSelect && (IsOwnReference(identifier.Identifiers, parent, config.NameHandling)
                || IsOwnReference(identifier.Identifiers, child, config.NameHandling)))
            {
                return new SingleIdentifier(ComponentNormalizer.NormalizeSingleIdentifier(identifier.Identifiers[^1]));
            }
            return base.NormalizeIdentifier(identifier, inSelect);
        }
    }
}
