using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>Maps relation, column, sequence, and constraint rows to canonical objects.</summary>
public sealed class PgTableMapper(PgConfig config, PgDbSnapshot snapshot, PgObjectScope scope)
{
    private const char IdentityAlways = 'a';
    private const char IdentityByDefault = 'd';
    private const char GeneratedStored = 's';
    private const char GeneratedVirtual = 'v';
    private const char AutoDependency = 'a';
    private const char InternalDependency = 'i';

    private readonly PgConfig _config = config;
    private readonly PgDbSnapshot _snapshot = snapshot;
    private readonly PgObjectScope _scope = scope;
    private readonly PgSnapshotTypeResolver _typeResolver = new(config, snapshot);
    private readonly PgComponentNormalizer _componentNormalizer = new(config);
    private readonly PgExpressionNormalizer _expressionNormalizer = new(config, new PgComponentNormalizer(config));
    private readonly PgTableBuildingHelper _tableBuildingHelper = new(
        new PgComponentNormalizer(config),
        new PgExpressionNormalizer(config, new PgComponentNormalizer(config)));
    private readonly PgPartitionNormalizer _partitionNormalizer = new(
        new PgComponentNormalizer(config),
        new PgExpressionNormalizer(config, new PgComponentNormalizer(config)));
    private readonly ConstructionHelper _helper = new(config, snapshot.SchemasById);

    public PgTableMappingResult Map()
    {
        DatabaseObjectDict<PgSequence> sequences = MapSequences();
        var tables = new DatabaseObjectDict<PgTable>(_config.NameHandling);
        var indexMapper = new PgIndexMapper(_config, _snapshot, _scope);
        IEnumerable<RelationEntity> tableRows = _snapshot.RelationsById.Values
            .Where(relation => relation.RelationKind is RelationKind.Table or RelationKind.PartitionedTable);
        foreach (RelationEntity relation in _scope.SelectManaged(
            tableRows,
            PgSystemTableIds.Relation,
            row => row.RelationId,
            row => row.SchemaId,
            row => row.Name))
        {
            PgTable table = indexMapper.MapTable(relation.RelationId, MapTable(relation));
            tables.Add(ObjectHandle.Create(table.Name, _config.NameHandling), table);
        }

        indexMapper.MapInheritedIndexes(tables);
        return new PgTableMappingResult(tables, sequences);
    }

    private DatabaseObjectDict<PgSequence> MapSequences()
    {
        var sequences = new DatabaseObjectDict<PgSequence>(_config.NameHandling);
        IEnumerable<RelationEntity> sequenceRelations = _snapshot.RelationsById.Values
            .Where(relation => relation.RelationKind == RelationKind.Sequence);
        foreach (RelationEntity relation in _scope.SelectManaged(
            sequenceRelations,
            PgSystemTableIds.Relation,
            row => row.RelationId,
            row => row.SchemaId,
            row => row.Name))
        {
            if (!_snapshot.SequencesById.TryGetValue(relation.RelationId, out SequenceEntity? sequence))
            {
                throw new InvalidOperationException($"Sequence {relation.Name} has no pg_sequence row.");
            }

            DataType dataType = _typeResolver.Resolve(sequence.DataTypeId);
            PgSequenceDataType sequenceType = dataType switch
            {
                PgDataType.PgSmallInt => PgSequenceDataType.SmallInt,
                DataType.Int => PgSequenceDataType.Integer,
                DataType.BigInt => PgSequenceDataType.BigInt,
                _ => throw new InvalidOperationException(
                    $"Sequence {relation.Name} has unsupported data type {dataType}.")
            };

            PgSequence sequenceObject = new(
                _helper.CreateObjectIdentifier(relation.Name, relation.SchemaId),
                sequenceType,
                sequence.StartValue,
                sequence.Increment,
                sequence.MinimumValue,
                sequence.MaximumValue,
                sequence.CacheSize,
                sequence.IsCyclic)
            {
                Owner = _helper.ResolveRole(relation.OwnerId, _snapshot.RolesById),
                Unlogged = relation.Persistence == 'u',
                OwnedBy = GetSequenceOwner(relation.RelationId)
            };
            sequences.Add(ObjectHandle.Create(sequenceObject.Name, _config.NameHandling), sequenceObject);
        }
        return sequences;
    }

    private PgTable MapTable(RelationEntity relation)
    {
        if (!_snapshot.ColumnsByRelationId.TryGetValue(relation.RelationId, out IReadOnlyList<ColumnEntity>? columnRows))
        {
            throw new InvalidOperationException($"Table {relation.Name} has no attribute rows.");
        }

        SqlValueList<PgColumn> columns = [.. columnRows.Select(column => MapColumn(relation, column))];
        var table = new PgTable(_helper.CreateObjectIdentifier(relation.Name, relation.SchemaId), columns)
        {
            Owner = _helper.ResolveRole(relation.OwnerId, _snapshot.RolesById),
            RowSecurityEnabled = relation.RowSecurityEnabled ? true : null,
            RowSecurityForced = relation.RowSecurityForced ? true : null,
            Policies = MapPolicies(relation),
            Unlogged = relation.Persistence == 'u',
            AccessMethod = relation.AccessMethodId == 0
                ? null
                : _helper.CreateIdentifier(ConstructionHelper.GetRequired(_snapshot.AccessMethodsById, relation.AccessMethodId, "access method").Name),
            Tablespace = _helper.ResolveTablespace(relation.TablespaceId, _snapshot.TablespacesById),
            PartitionBy = MapPartitioning(relation.RelationId),
            PartitionOf = MapPartitionOf(relation),
            ReplicaIdentity = MapReplicaIdentity(relation),
        };

        return MapConstraints(relation, table);
    }

    private PgColumn MapColumn(RelationEntity relation, ColumnEntity column)
    {
        DataType dataType = _typeResolver.Resolve(column.DataTypeId, column.TypeModifier, column.ArrayDimensions);
        ObjectName? explicitCollation = HasExplicitCollation(
            PgSystemTableIds.Relation,
            relation.RelationId,
            column.ColumnNumber,
            column.CollationId)
            ? GetCollationName(column.CollationId)
            : null;
        PgColumnStorageMode storage = column.StorageMode switch
        {
            'p' => PgColumnStorageMode.Plain,
            'e' => PgColumnStorageMode.External,
            'x' => PgColumnStorageMode.Extended,
            'm' => PgColumnStorageMode.Main,
            _ => throw new InvalidOperationException(
                $"Unsupported PostgreSQL column storage mode '{column.StorageMode}' for {relation.Name}.{column.Name}.")
        };
        PgCompressionMethod compression = column.CompressionMethod switch
        {
            '\0' => PgCompressionMethod.Default,
            'p' => PgCompressionMethod.Pglz,
            'l' => PgCompressionMethod.Lz4,
            _ => throw new InvalidOperationException(
                $"Unsupported PostgreSQL compression method '{column.CompressionMethod}' for {relation.Name}.{column.Name}.")
        };

        var columnName = new ColumnIdentifier(column.Name, _helper.CreateObjectIdentifier(relation.Name, relation.SchemaId), _config.QuoteStyle);
        var result = new PgColumn(columnName, dataType)
        {
            Collation = PgColumnDefaults.GetCollation(dataType, explicitCollation),
            Nullability = column.IsNotNull
                ? new ColumnOption.Nullability.NotNull(GetNotNullName(relation.RelationId, column.ColumnNumber))
                : new ColumnOption.Nullability.Null(),
            NullabilityOptions = GetNotNullOptions(relation.RelationId, column.ColumnNumber),
            Storage = storage,
            Compression = compression,
            Identity = MapIdentity(relation, column, dataType)
        };

        if (result.Identity != null)
        {
            return result;
        }

        if (!_snapshot.DeparsedColumnsByRelationIdAndColumnNumber.TryGetValue(
            (relation.RelationId, column.ColumnNumber),
            out DeparsedColumnEntity? deparsedColumn))
        {
            throw new InvalidOperationException(
                $"Column {relation.Name}.{column.Name} has no deparsed column row.");
        }

        if (column.GenerationKind is GeneratedStored or GeneratedVirtual)
        {
            if (deparsedColumn.DefaultDefinition is not { } generatedDefinition)
            {
                throw new InvalidOperationException(
                    $"Generated column {relation.Name}.{column.Name} has no deparsed expression.");
            }
            Expression generated = ParseGeneratedExpression(generatedDefinition);
            result = result with
            {
                Generated = new ColumnOption.Generated.AsExpression(
                    _expressionNormalizer.NormalizeExpressionNoFlatten(generated),
                    column.GenerationKind == GeneratedStored ? GenerationMode.Stored : GenerationMode.Virtual)
                {
                    NormalizedExpression = _expressionNormalizer.NormalizeExpression(generated)
                }
            };
        }
        else if (deparsedColumn.DefaultDefinition is { } defaultDefinition)
        {
            StatementColumnOption.Default defaultOption = ParseColumnDefault(defaultDefinition);
            ColumnOption.ColumnDefault columnDefault = _tableBuildingHelper.ConstructColumnDefault(defaultOption);
            result = result with { Default = columnDefault };
        }

        return BindDefaultSequence(result, relation, column);
    }

    private PgIdentity? MapIdentity(RelationEntity relation, ColumnEntity column, DataType dataType)
    {
        if (column.IdentityKind == '\0')
        {
            return null;
        }
        if (column.IdentityKind is not (IdentityAlways or IdentityByDefault))
        {
            throw new InvalidOperationException(
                $"Unsupported PostgreSQL identity kind '{column.IdentityKind}' for {relation.Name}.{column.Name}.");
        }

        DependencyEntity? dependency = _snapshot.DependenciesByReferencedObject
            .GetValueOrDefault((PgSystemTableIds.Relation, relation.RelationId, column.ColumnNumber))?
            .FirstOrDefault(item =>
                item.ObjectClassId == PgSystemTableIds.Relation
                && item.DependencyKind == InternalDependency
                && _snapshot.SequencesById.ContainsKey(item.ObjectId));
        if (dependency == null
            || !_snapshot.SequencesById.TryGetValue(dependency.ObjectId, out SequenceEntity? sequence)
            || !_snapshot.RelationsById.TryGetValue(dependency.ObjectId, out RelationEntity? sequenceRelation))
        {
            throw new InvalidOperationException(
                $"Identity column {relation.Name}.{column.Name} has no internally linked sequence.");
        }

        ObjectIdentifier? sequenceName = IsDefaultIdentitySequenceName(relation, column, sequenceRelation)
            ? null
            : _helper.CreateObjectIdentifier(sequenceRelation.Name, sequenceRelation.SchemaId);
        return new PgIdentity(
            column.IdentityKind == IdentityAlways,
            new PgBackingSequence(sequenceName, GetIdentityOptions(dataType, sequence)));
    }

    private static PgIdentityOptions? GetIdentityOptions(DataType type, SequenceEntity sequence)
    {
        (long minimum, long maximum) = type switch
        {
            PgDataType.PgSmallInt => (short.MinValue, short.MaxValue),
            DataType.Int => (int.MinValue, int.MaxValue),
            DataType.BigInt => (long.MinValue, long.MaxValue),
            _ => throw new InvalidOperationException($"Unsupported identity column type {type}.")
        };
        long defaultMinimum = sequence.Increment > 0 ? 1 : minimum;
        long defaultMaximum = sequence.Increment > 0 ? maximum : -1;
        long defaultStart = sequence.Increment > 0 ? sequence.MinimumValue : sequence.MaximumValue;
        PgIdentityOptions options = new(
            sequence.StartValue == defaultStart ? null : sequence.StartValue,
            sequence.Increment == 1 ? null : sequence.Increment,
            sequence.MinimumValue == defaultMinimum ? null : new PgIdentityOptions.Bound(sequence.MinimumValue),
            sequence.MaximumValue == defaultMaximum ? null : new PgIdentityOptions.Bound(sequence.MaximumValue),
            sequence.CacheSize == 1 ? null : sequence.CacheSize,
            sequence.IsCyclic ? true : null);
        return options == new PgIdentityOptions() ? null : options;
    }

    private PgColumn BindDefaultSequence(PgColumn column, RelationEntity relation, ColumnEntity columnRow)
    {
        if (column.Default is not ColumnOption.ColumnDefault.DefaultExpression expression
            || expression.Expression is not FunctionCall call
            || !IsCatalogFunction(call.Name, "nextval"))
        {
            return column;
        }

        ColumnExpressionEntity? expressionRow = _snapshot.ColumnExpressionsByRelationId
            .GetValueOrDefault(relation.RelationId)?
            .FirstOrDefault(item => item.ColumnNumber == columnRow.ColumnNumber);
        if (expressionRow == null
            || !_snapshot.DependenciesByObject.TryGetValue(
                (PgSystemTableIds.AttributeDefault, expressionRow.ExpressionId, 0),
                out IReadOnlyList<DependencyEntity>? dependencies))
        {
            return column;
        }

        DependencyEntity? sequenceDependency = dependencies.FirstOrDefault(dependency =>
            dependency.ReferencedObjectClassId == PgSystemTableIds.Relation
            && _snapshot.SequencesById.ContainsKey(dependency.ReferencedObjectId));
        if (sequenceDependency == null
            || !_snapshot.RelationsById.TryGetValue(sequenceDependency.ReferencedObjectId, out RelationEntity? sequenceRelation))
        {
            return column;
        }

        ObjectIdentifier sequenceName = _helper.CreateObjectIdentifier(sequenceRelation.Name, sequenceRelation.SchemaId);
        return column with
        {
            DefaultSequence = sequenceName,
            Default = expression with
            {
                NormalizedExpression = new FunctionCall(new ObjectName([new Identifier("pg_catalog"), new Identifier("nextval")]))
                {
                    Arguments = new FunctionArguments.List(
                    [
                        new FunctionArgument.Unnamed(new FunctionArgumentExpression.FunctionExpression(
                            new LiteralValue(Value.SingleQuotedString.FromDecoded(sequenceName.ToObjectName(2).ToSql()))))
                    ])
                }
            }
        };
    }

    private bool IsCatalogFunction(ObjectName name, string expected)
    {
        ObjectName normalized = _componentNormalizer.NormalizeObjectName(name);
        return normalized.Values switch
        {
            [{ Name: "pg_catalog" }, Identifier item] => item.Name == expected,
            [Identifier item] => item.Name == expected
                && _config.SearchPath.Count > 0
                && _componentNormalizer.NormalizeSingleIdentifier(_config.SearchPath[0]).Name == "pg_catalog",
            _ => false
        };
    }

    private PgTable MapConstraints(RelationEntity relation, PgTable table)
    {
        var primaryKeys = new List<PgPrimaryKey>();
        var uniqueConstraints = new DatabaseComponentDict<PgTableConstraint.Unique>(_config.NameHandling);
        var foreignKeys = new DatabaseComponentDict<PgTableConstraint.ForeignKey>(_config.NameHandling);
        var checks = new DatabaseComponentDict<PgTableConstraint.Check>(_config.NameHandling);
        var exclusions = new DatabaseComponentDict<PgTableConstraint.Exclusion>(_config.NameHandling);

        if (_snapshot.ConstraintsByRelationId.TryGetValue(relation.RelationId, out IReadOnlyList<ConstraintEntity>? constraints))
        {
            foreach (ConstraintEntity constraint in constraints)
            {
                if (constraint.ConstraintKind == ConstraintKind.NotNull || !constraint.IsLocal)
                {
                    continue;
                }
                if (!constraint.IsValidated)
                {
                    throw new NotSupportedException(
                        $"Unvalidated constraint {relation.Name}.{constraint.Name} cannot be represented in a canonical definition.");
                }

                switch (constraint.ConstraintKind)
                {
                    case ConstraintKind.PrimaryKey:
                        primaryKeys.Add(MapPrimaryKey(relation, constraint));
                        break;
                    case ConstraintKind.Unique:
                        PgTableConstraint.Unique unique = MapUniqueConstraint(relation, constraint);
                        uniqueConstraints.Add(unique.Name, unique);
                        break;
                    case ConstraintKind.ForeignKey:
                        PgTableConstraint.ForeignKey foreignKey = MapForeignKey(relation, constraint);
                        foreignKeys.Add(foreignKey.Name, foreignKey);
                        break;
                    case ConstraintKind.Check:
                        PgTableConstraint.Check check = MapCheckConstraint(relation, constraint);
                        checks.Add(check.Name, check);
                        break;
                    case ConstraintKind.Exclusion:
                        PgTableConstraint.Exclusion exclusion = MapExclusionConstraint(relation, constraint);
                        exclusions.Add(exclusion.Name, exclusion);
                        break;
                    default:
                        throw new NotSupportedException(
                            $"Unsupported PostgreSQL constraint kind '{constraint.ConstraintKind}' on {relation.Name}.{constraint.Name}.");
                }
            }
        }

        if (primaryKeys.Count > 1)
        {
            throw new InvalidOperationException($"Table {relation.Name} has more than one primary key.");
        }

        return table with
        {
            PrimaryKey = primaryKeys.SingleOrDefault(),
            UniqueConstraints = uniqueConstraints,
            ForeignKeys = foreignKeys,
            Checks = checks,
            Exclusions = exclusions
        };
    }

    private PgPrimaryKey MapPrimaryKey(RelationEntity relation, ConstraintEntity constraint)
    {
        return new PgPrimaryKey(
            GetConstraintColumns(relation.RelationId, constraint.ColumnNumbers, constraint.Name),
            _helper.CreateIdentifier(constraint.Name))
        {
            IncludedColumns = constraint.IndexId == 0 ? null : GetIncludedColumns(GetBackingIndexRow(constraint)),
            Options = GetConstraintOptions(constraint),
            BackingIndex = GetBackingIndex(constraint),
        };
    }

    private PgTableConstraint.Unique MapUniqueConstraint(RelationEntity relation, ConstraintEntity constraint)
    {
        IndexEntity index = GetBackingIndexRow(constraint);
        return new PgTableConstraint.Unique(
            GetConstraintColumns(relation.RelationId, constraint.ColumnNumbers, constraint.Name),
            _helper.CreateIdentifier(constraint.Name))
        {
            NullsDistinct = !index.NullsNotDistinct,
            IncludedColumns = GetIncludedColumns(index),
            Options = GetConstraintOptions(constraint),
            BackingIndex = GetBackingIndex(constraint)
        };
    }

    private PgTableConstraint.ForeignKey MapForeignKey(RelationEntity relation, ConstraintEntity constraint)
    {
        if (constraint.MatchKind is not (' ' or 's'))
        {
            throw new NotSupportedException(
                $"Foreign key {relation.Name}.{constraint.Name} uses unsupported MATCH mode '{constraint.MatchKind}'.");
        }
        if (!_snapshot.RelationsById.TryGetValue(constraint.ReferencedRelationId, out RelationEntity? referencedRelation))
        {
            throw new InvalidOperationException(
                $"Foreign key {relation.Name}.{constraint.Name} refers to missing relation OID {constraint.ReferencedRelationId}.");
        }
        return new PgTableConstraint.ForeignKey(
            GetConstraintColumns(relation.RelationId, constraint.ColumnNumbers, constraint.Name),
            _helper.CreateObjectIdentifier(referencedRelation.Name, referencedRelation.SchemaId),
            GetConstraintColumns(referencedRelation.RelationId, constraint.ReferencedColumnNumbers, constraint.Name),
            _helper.CreateIdentifier(constraint.Name))
        {
            OnDelete = MapReferentialAction(constraint.DeleteAction),
            OnUpdate = MapReferentialAction(constraint.UpdateAction),
            Options = GetConstraintOptions(constraint)
        };
    }

    private PgTableConstraint.Check MapCheckConstraint(RelationEntity relation, ConstraintEntity constraint)
    {
        string definition = GetConstraintDefinition(constraint);
        StatementTableConstraint.Check statement = ParseConstraint(relation, constraint, definition) as StatementTableConstraint.Check
            ?? throw new InvalidOperationException(
                $"Deparsed check constraint {relation.Name}.{constraint.Name} did not parse as CHECK.");
        Expression printable = _expressionNormalizer.NormalizeExpressionNoFlatten(statement.Expression);
        return new PgTableConstraint.Check(printable, _helper.CreateIdentifier(constraint.Name))
        {
            NormalizedExpression = _expressionNormalizer.NormalizeExpression(statement.Expression),
            Options = GetConstraintOptions(constraint)
        };
    }

    private PgTableConstraint.Exclusion MapExclusionConstraint(RelationEntity relation, ConstraintEntity constraint)
    {
        StatementTableConstraint.PgExclusion statement =
            ParseConstraint(relation, constraint, GetConstraintDefinition(constraint)) as StatementTableConstraint.PgExclusion
            ?? throw new InvalidOperationException(
                $"Deparsed exclusion constraint {relation.Name}.{constraint.Name} did not parse as EXCLUDE.");
        var normalizer = new PgExclusionNormalizer(_componentNormalizer, _expressionNormalizer);
        return normalizer.Normalize(statement, _helper.CreateIdentifier(constraint.Name),
            statement.Method ?? IndexMethod.Default,
            GetBackingIndex(constraint).Tablespace,
            null) with
        {
            Options = GetConstraintOptions(constraint)
        };
    }

    private DatabaseComponentDict<PgPolicy> MapPolicies(RelationEntity relation)
    {
        DatabaseComponentDict<PgPolicy> policies = [];
        if (!_snapshot.PoliciesByRelationId.TryGetValue(relation.RelationId, out IReadOnlyList<PolicyEntity>? rows))
        {
            return policies;
        }

        foreach (PolicyEntity row in rows)
        {
            PgPolicyCommand command = row.Command switch
            {
                'r' => PgPolicyCommand.Select,
                'a' => PgPolicyCommand.Insert,
                'w' => PgPolicyCommand.Update,
                'd' => PgPolicyCommand.Delete,
                '*' => PgPolicyCommand.All,
                _ => throw new InvalidOperationException(
                    $"Unsupported PostgreSQL policy command '{row.Command}' for {relation.Name}.{row.Name}.")
            };
            DeparsedPolicyEntity deparsed = ConstructionHelper.GetRequired(
                _snapshot.DeparsedPoliciesByPolicyId, row.PolicyId, "deparsed policy");
            CreatePolicy statement = ParsePolicy(relation, row, deparsed);
            Expression? normalizedUsing = statement.Using == null
                ? null
                : _expressionNormalizer.NormalizeExpression(statement.Using);
            Expression? normalizedCheck = statement.WithCheck != null
                ? _expressionNormalizer.NormalizeExpression(statement.WithCheck)
                : command == PgPolicyCommand.All || command == PgPolicyCommand.Update ? normalizedUsing : null;
            Identifier name = _helper.CreateIdentifier(row.Name);
            policies.Add(name, new PgPolicy(name, !row.IsPermissive, command, MapPolicyRoles(row))
            {
                Using = statement.Using == null ? null : _expressionNormalizer.NormalizeExpressionNoFlatten(statement.Using),
                WithCheck = statement.WithCheck == null ? null : _expressionNormalizer.NormalizeExpressionNoFlatten(statement.WithCheck),
                NormalizedUsing = normalizedUsing,
                NormalizedWithCheck = normalizedCheck
            });
        }
        return policies;
    }

    private SqlValueList<Account> MapPolicyRoles(PolicyEntity row)
    {
        if (row.RoleIds.Contains(0u))
        {
            return [];
        }
        var names = new SortedDictionary<string, Identifier>(StringComparer.Ordinal);
        foreach (uint roleId in row.RoleIds)
        {
            Identifier name = _helper.ResolveRole(roleId, _snapshot.RolesById);
            names.TryAdd(name.Name, name);
        }
        return [.. names.Values.Select(name => (Account)new Account.Identity(name))];
    }

    private CreatePolicy ParsePolicy(RelationEntity relation, PolicyEntity row, DeparsedPolicyEntity deparsed)
    {
        string usingClause = deparsed.UsingDefinition == null ? "" : $" USING ({deparsed.UsingDefinition})";
        string checkClause = deparsed.CheckDefinition == null ? "" : $" WITH CHECK ({deparsed.CheckDefinition})";
        string sql = $"CREATE POLICY {_helper.CreateIdentifier(row.Name).ToSql()} ON pg_catalog.__dbman_policy{usingClause}{checkClause}";
        return _helper.ParseStatement(sql) as CreatePolicy
            ?? throw new InvalidOperationException($"Failed to parse policy definition for {relation.Name}.{row.Name}.");
    }

    private StatementTableConstraint ParseConstraint(
        RelationEntity relation,
        ConstraintEntity constraint,
        string definition)
    {
        string sql = $"CREATE TABLE pg_catalog.__dbman_constraint (CONSTRAINT {_helper.CreateIdentifier(constraint.Name).ToSql()} {definition})";
        CreateTable table = _helper.ParseStatement(sql) as CreateTable
            ?? throw new InvalidOperationException($"Failed to parse constraint definition for {relation.Name}.{constraint.Name}.");
        return table.Constraints.Single();
    }

    private static PgConstraintOptions GetConstraintOptions(ConstraintEntity constraint)
    {
        return new PgConstraintOptions
        {
            Deferrable = constraint.IsDeferrable,
            InitiallyDeferred = constraint.IsInitiallyDeferred,
            NoInherit = constraint.ConstraintKind == ConstraintKind.Check && constraint.NoInherit
        };
    }

    private PgBackingIndex GetBackingIndex(ConstraintEntity constraint)
    {
        if (constraint.IndexId == 0)
        {
            return new PgBackingIndex();
        }
        IndexEntity index = GetBackingIndexRow(constraint);
        if (!_snapshot.RelationsById.TryGetValue(index.IndexId, out RelationEntity? indexRelation))
        {
            throw new InvalidOperationException(
                $"Constraint {constraint.Name} refers to missing backing index OID {index.IndexId}.");
        }
        return new PgBackingIndex(
            indexRelation.Name == constraint.Name ? null : _helper.CreateIdentifier(indexRelation.Name))
        {
            AdoptionHasExplicitConstraintName = indexRelation.Name == constraint.Name ? null : true
        };
    }

    private IndexEntity GetBackingIndexRow(ConstraintEntity constraint)
    {
        return _snapshot.IndexesById.TryGetValue(constraint.IndexId, out IndexEntity? index)
            ? index
            : throw new InvalidOperationException(
                $"Constraint {constraint.Name} refers to missing index OID {constraint.IndexId}.");
    }

    private IncludedColumns? GetIncludedColumns(IndexEntity index)
    {
        if (index.ColumnNumbers.Length <= index.KeyColumnCount)
        {
            return null;
        }
        SqlValueList<Identifier> columns = [];
        for (int position = index.KeyColumnCount; position < index.ColumnNumbers.Length; position++)
        {
            short columnNumber = index.ColumnNumbers[position];
            if (columnNumber > 0)
            {
                columns.Add(GetColumnIdentifier(index.RelationId, columnNumber));
            }
        }
        return columns.Count == 0 ? null : new IncludedColumns(columns);
    }

    private SqlValueList<Identifier> GetConstraintColumns(uint relationId, short[]? numbers, string constraintName)
    {
        if (numbers is not { Length: > 0 })
        {
            throw new InvalidOperationException($"Constraint {constraintName} has no recorded columns.");
        }
        return [.. numbers.Select(number => GetColumnIdentifier(relationId, number))];
    }

    private Identifier GetColumnIdentifier(uint relationId, short columnNumber)
    {
        if (!_snapshot.ColumnsByRelationId.TryGetValue(relationId, out IReadOnlyList<ColumnEntity>? columns))
        {
            throw new InvalidOperationException($"Relation OID {relationId} has no recorded columns.");
        }
        ColumnEntity column = columns.FirstOrDefault(row => row.ColumnNumber == columnNumber)
            ?? throw new InvalidOperationException(
                $"Relation OID {relationId} has no column at attribute number {columnNumber}.");
        return _helper.CreateIdentifier(column.Name);
    }

    private static ReferentialAction? MapReferentialAction(char action)
    {
        return action switch
        {
            ' ' or 'a' => ReferentialAction.NoAction,
            'r' => ReferentialAction.Restrict,
            'c' => ReferentialAction.Cascade,
            'n' => ReferentialAction.SetNull,
            'd' => ReferentialAction.SetDefault,
            _ => throw new InvalidOperationException($"Unsupported PostgreSQL referential action '{action}'.")
        };
    }

    private string GetConstraintDefinition(ConstraintEntity constraint)
    {
        return _snapshot.DeparsedObjectsByObject.TryGetValue(
            (PgSystemTableIds.Constraint, constraint.ConstraintId),
            out DeparsedObjectEntity? deparsed)
            ? deparsed.Definition
            : throw new InvalidOperationException(
                $"Constraint {constraint.Name} has no deparsed definition.");
    }

    private PgPartitioning? MapPartitioning(uint relationId)
    {
        if (!_snapshot.PartitionedTablesByRelationId.TryGetValue(relationId, out PartitionedTableEntity? _))
        {
            return null;
        }
        if (!_snapshot.DeparsedRelationsByRelationId.TryGetValue(relationId, out DeparsedRelationEntity? deparsed)
            || deparsed.PartitionKey is not { } partitionKey)
        {
            throw new InvalidOperationException($"Partitioned relation OID {relationId} has no deparsed partition key.");
        }
        CreateTable parsed = _helper.ParseStatement(
            $"CREATE TABLE pg_catalog.__dbman_partitioned (value integer) PARTITION BY {partitionKey}") as CreateTable
            ?? throw new InvalidOperationException($"Failed to parse partition key for relation OID {relationId}.");
        PgPartitionBy statement = parsed.PgOptions?.PartitionBy
            ?? throw new InvalidOperationException($"No partition key parsed for relation OID {relationId}.");
        return _partitionNormalizer.Normalize(statement);
    }

    private PgTablePartition? MapPartitionOf(RelationEntity relation)
    {
        if (!relation.IsPartition)
        {
            return null;
        }
        RelationInheritanceEntity inheritance = _snapshot.RelationInheritancesByRelationId
            .GetValueOrDefault(relation.RelationId)?
            .FirstOrDefault(row => _snapshot.RelationsById.TryGetValue(row.ParentRelationId, out RelationEntity? parent)
                && parent.RelationKind is RelationKind.Table or RelationKind.PartitionedTable)
            ?? throw new InvalidOperationException($"Partition {relation.Name} has no table parent dependency.");
        RelationEntity parentRelation = _snapshot.RelationsById[inheritance.ParentRelationId];
        if (!_snapshot.DeparsedRelationsByRelationId.TryGetValue(relation.RelationId, out DeparsedRelationEntity? deparsed)
            || deparsed.PartitionBound is not { } partitionBound)
        {
            throw new InvalidOperationException($"Partition {relation.Name} has no deparsed partition bound.");
        }
        CreateTable parsed = _helper.ParseStatement(
            $"CREATE TABLE pg_catalog.__dbman_partition PARTITION OF {_helper.CreateObjectIdentifier(parentRelation.Name, parentRelation.SchemaId).ToObjectName(2)} {partitionBound}") as CreateTable
            ?? throw new InvalidOperationException($"Failed to parse partition bound for {relation.Name}.");
        PgPartitionBound bound = parsed.PgOptions?.PartitionOf?.Bound
            ?? throw new InvalidOperationException($"No partition bound parsed for {relation.Name}.");
        return new PgTablePartition(_helper.CreateObjectIdentifier(parentRelation.Name, parentRelation.SchemaId), bound switch
        {
            PgPartitionBound.DefaultPartition => new PgPartitionBounds.DefaultPartition(),
            PgPartitionBound.ListValues list => new PgPartitionBounds.List(
                list.Values.Map(_expressionNormalizer.NormalizeExpressionNoFlatten))
            {
                NormalizedValues = list.Values.Map(value => (Expression?)_expressionNormalizer.NormalizeExpression(value))
            },
            PgPartitionBound.RangeValues range => new PgPartitionBounds.Range(
                range.From.Map(MapRangeValue),
                range.To.Map(MapRangeValue)),
            PgPartitionBound.HashValues hash => new PgPartitionBounds.Hash(hash.Modulus, hash.Remainder),
            _ => throw new InvalidOperationException(
                $"Unsupported partition bound kind {bound.GetType().Name} for {relation.Name}.")
        });
    }

    private PgPartitionBounds.RangeValue MapRangeValue(PgPartitionBound.RangeValue value)
    {
        return value switch
        {
            PgPartitionBound.RangeValue.MinValue => new PgPartitionBounds.RangeValue.MinValue(),
            PgPartitionBound.RangeValue.MaxValue => new PgPartitionBounds.RangeValue.MaxValue(),
            PgPartitionBound.RangeValue.ExpressionValue expression => new PgPartitionBounds.RangeValue.ExpressionValue(
                _expressionNormalizer.NormalizeExpressionNoFlatten(expression.Expression))
            {
                NormalizedExpression = _expressionNormalizer.NormalizeExpression(expression.Expression)
            },
            _ => throw new InvalidOperationException($"Unsupported range partition bound kind {value.GetType().Name}.")
        };
    }

    private PgReplicaIdentity? MapReplicaIdentity(RelationEntity relation)
    {
        return relation.ReplicaIdentity switch
        {
            'd' => null,
            'n' => new PgReplicaIdentity.Mode(PgReplicaIdentityMode.Nothing),
            'f' => new PgReplicaIdentity.Mode(PgReplicaIdentityMode.Full),
            'i' => MapReplicaIdentityIndex(relation),
            _ => throw new InvalidOperationException(
                $"Unsupported PostgreSQL replica identity '{relation.ReplicaIdentity}' for {relation.Name}.")
        };
    }

    private PgReplicaIdentity.UsingIndex MapReplicaIdentityIndex(RelationEntity relation)
    {
        IndexEntity index = _snapshot.IndexesByRelationId
            .GetValueOrDefault(relation.RelationId)?
            .FirstOrDefault(candidate => candidate.IsReplicaIdentity)
            ?? throw new InvalidOperationException($"Table {relation.Name} has no replica identity index.");
        RelationEntity indexRelation = ConstructionHelper.GetRequired(_snapshot.RelationsById, index.IndexId, "replica identity index");
        return new PgReplicaIdentity.UsingIndex(_helper.CreateIdentifier(indexRelation.Name));
    }

    private ColumnIdentifier? GetSequenceOwner(uint sequenceId)
    {
        DependencyEntity? dependency = GetSequenceDependencies(sequenceId)
            .FirstOrDefault(item =>
                item.DependencyKind == AutoDependency && item.ReferencedObjectSubId > 0);
        if (dependency == null)
        {
            return null;
        }
        if (!_snapshot.RelationsById.TryGetValue(dependency.ReferencedObjectId, out RelationEntity? relation))
        {
            throw new InvalidOperationException(
                $"Sequence OID {sequenceId} refers to missing owner relation OID {dependency.ReferencedObjectId}.");
        }
        ColumnEntity column = _snapshot.ColumnsByRelationId
            .GetValueOrDefault(relation.RelationId)?
            .FirstOrDefault(row => row.ColumnNumber == dependency.ReferencedObjectSubId)
            ?? throw new InvalidOperationException(
                $"Sequence OID {sequenceId} refers to missing owner column {relation.Name}.{dependency.ReferencedObjectSubId}.");
        return new ColumnIdentifier(
            column.Name,
            _helper.CreateObjectIdentifier(relation.Name, relation.SchemaId),
            _config.QuoteStyle);
    }

    private IEnumerable<DependencyEntity> GetSequenceDependencies(uint sequenceId)
    {
        return _snapshot.DependenciesByObject.GetValueOrDefault(
            (PgSystemTableIds.Relation, sequenceId, 0)) ?? [];
    }

    private static bool IsDefaultIdentitySequenceName(
        RelationEntity table,
        ColumnEntity column,
        RelationEntity sequence)
    {
        string expected = $"{table.Name}_{column.Name}_seq";
        if (expected.Length > 63)
        {
            expected = expected[..63];
        }
        return sequence.SchemaId == table.SchemaId && sequence.Name == expected;
    }

    private ObjectName? GetCollationName(uint collationId)
    {
        if (!_snapshot.CollationsById.TryGetValue(collationId, out CollationEntity? collation))
        {
            throw new InvalidOperationException($"Collation OID {collationId} is absent from the snapshot.");
        }
        return _helper.CreateObjectIdentifier(collation.Name, collation.SchemaId).ToObjectName(2);
    }

    private bool HasExplicitCollation(uint classId, uint objectId, int objectSubId, uint collationId)
    {
        return collationId != 0
            && _snapshot.DependenciesByObject.TryGetValue((classId, objectId, objectSubId), out IReadOnlyList<DependencyEntity>? dependencies)
            && dependencies.Any(dependency =>
                dependency.ReferencedObjectClassId == PgSystemTableIds.Collation
                && dependency.ReferencedObjectId == collationId);
    }

    private Identifier? GetNotNullName(uint relationId, short columnNumber)
    {
        ConstraintEntity? constraint = _snapshot.ConstraintsByRelationId.GetValueOrDefault(relationId)?
            .FirstOrDefault(row => row.ConstraintKind == ConstraintKind.NotNull
                && row.ColumnNumbers is [var number]
                && number == columnNumber);
        if (constraint == null || constraint.Name == $"{_snapshot.RelationsById[relationId].Name}_{GetColumnName(relationId, columnNumber)}_not_null")
        {
            return null;
        }
        return _helper.CreateIdentifier(constraint.Name);
    }

    private PgConstraintOptions GetNotNullOptions(uint relationId, short columnNumber)
    {
        ConstraintEntity? constraint = _snapshot.ConstraintsByRelationId.GetValueOrDefault(relationId)?
            .FirstOrDefault(row => row.ConstraintKind == ConstraintKind.NotNull
                && row.ColumnNumbers is [var number]
                && number == columnNumber);
        return constraint == null ? new PgConstraintOptions() : GetConstraintOptions(constraint);
    }

    private string GetColumnName(uint relationId, short columnNumber)
    {
        return _snapshot.ColumnsByRelationId.GetValueOrDefault(relationId)?
            .FirstOrDefault(column => column.ColumnNumber == columnNumber)?.Name
            ?? throw new InvalidOperationException($"Relation OID {relationId} has no attribute number {columnNumber}.");
    }

    private StatementColumnOption.Default ParseColumnDefault(string definition)
    {
        CreateTable table = _helper.ParseStatement(
            $"CREATE TABLE pg_catalog.__dbman_default (value text DEFAULT {definition})") as CreateTable
            ?? throw new InvalidOperationException("Failed to parse a deparsed column default.");
        return table.Columns.Single().Options.OfType<StatementColumnOption.Default>().Single();
    }

    private Expression ParseGeneratedExpression(string definition)
    {
        CreateTable table = _helper.ParseStatement(
            $"CREATE TABLE pg_catalog.__dbman_generated (value text GENERATED ALWAYS AS ({definition}) STORED)") as CreateTable
            ?? throw new InvalidOperationException("Failed to parse a deparsed generated-column expression.");
        return table.Columns.Single().Options.OfType<StatementColumnOption.Generated.AsExpression>().Single().Expression;
    }
}
