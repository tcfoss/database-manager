using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>Maps index rows and deparsed definitions onto their owning tables.</summary>
public sealed class PgIndexMapper(PgConfig config, PgDbSnapshot snapshot, PgObjectScope scope)
{
    private const char TableKind = 'r';
    private const char PartitionedTableKind = 'p';
    private const char IndexKind = 'i';
    private const char PartitionedIndexKind = 'I';

    private readonly PgConfig _config = config;
    private readonly PgDbSnapshot _snapshot = snapshot;
    private readonly PgObjectScope _scope = scope;
    private readonly PgComponentNormalizer _componentNormalizer = new(config);
    private readonly PgIndexNormalizer _indexNormalizer = new(new PgComponentNormalizer(config), new PgExpressionNormalizer(config, new PgComponentNormalizer(config)));

    public void Map(DatabaseObjectDict<PgTable> tables)
    {
        var indexesByTable = tables.Keys.ToDictionary(
            handle => handle,
            _ => new DatabaseComponentDict<PgIndex>(_config.NameHandling));

        foreach (IndexEntity indexRow in _snapshot.IndexesById.Values)
        {
            RelationEntity indexRelation = GetRequired(_snapshot.RelationsById, indexRow.IndexId, "index relation");
            if (indexRelation.RelationKind is not (IndexKind or PartitionedIndexKind)
                || !_scope.IsManaged(PgSystemTableIds.Relation, indexRelation.RelationId, indexRelation.SchemaId, indexRelation.Name))
            {
                continue;
            }

            RelationEntity tableRelation = GetRequired(_snapshot.RelationsById, indexRow.RelationId, "indexed relation");
            if (tableRelation.RelationKind is not (TableKind or PartitionedTableKind))
            {
                continue;
            }

            ObjectHandle tableHandle = ObjectHandle.Create(
                CreateName(tableRelation.SchemaId, tableRelation.Name),
                _config.NameHandling);
            if (!tables.TryGetValue(tableHandle, out PgTable? table))
            {
                continue;
            }

            CreateIndex statement = ParseIndex(indexRelation);
            PgIndex index = NormalizeIndex(statement, table.Name);
            if (indexRelation.RelationKind == PartitionedIndexKind && HasChildIndexes(indexRelation.RelationId))
            {
                index = index with { Only = false };
            }

            ConstraintEntity? constraint = _snapshot.ConstraintsByRelationId
                .GetValueOrDefault(indexRow.RelationId)?
                .FirstOrDefault(candidate => candidate.IndexId == indexRow.IndexId);
            if (constraint == null)
            {
                indexesByTable[tableHandle].Add(index.Name, index);
                continue;
            }

            tables[tableHandle] = AttachBackingIndex(table, constraint, indexRow, statement, index);
        }

        foreach ((ObjectHandle handle, PgTable table) in tables.ToArray())
        {
            tables[handle] = table with { Indexes = indexesByTable[handle] };
        }

        MapInheritedIndexes(tables);
    }

    private bool HasChildIndexes(uint parentIndexId)
    {
        return _snapshot.RelationInheritancesByRelationId.Values
            .SelectMany(inheritances => inheritances)
            .Any(inheritance => inheritance.ParentRelationId == parentIndexId);
    }

    private PgTable AttachBackingIndex(
        PgTable table,
        ConstraintEntity constraint,
        IndexEntity indexRow,
        CreateIndex statement,
        PgIndex index)
    {
        PgBackingIndex backingIndex = GetBackingIndexOptions(GetConstraintBackingIndex(table, constraint), statement, index);
        Identifier constraintName = CreateIdentifier(constraint.Name);
        return constraint.ConstraintKind switch
        {
            'p' when table.PrimaryKey is { } primary => table with
            {
                PrimaryKey = primary with
                {
                    IncludedColumns = GetIncludedColumns(indexRow),
                    BackingIndex = backingIndex
                }
            },
            'u' when table.UniqueConstraints.TryGetValue(constraintName, out PgTableConstraint.Unique? unique)
                && unique != null => table with
                {
                    UniqueConstraints = table.UniqueConstraints.Map(existing => existing.Name == unique.Name
                        ? unique with { IncludedColumns = GetIncludedColumns(indexRow), BackingIndex = backingIndex }
                        : existing)
                },
            'x' when table.Exclusions.TryGetValue(constraintName, out PgTableConstraint.Exclusion? exclusion)
                && exclusion != null => table with
                {
                    Exclusions = table.Exclusions.Map(existing => existing.Name == exclusion.Name
                        ? exclusion with { BackingIndex = backingIndex }
                        : existing)
                },
            _ => table
        };
    }

    private PgBackingIndex GetConstraintBackingIndex(PgTable table, ConstraintEntity constraint)
    {
        return constraint.ConstraintKind switch
        {
            'p' when table.PrimaryKey is { } primary => primary.BackingIndex,
            'u' when table.UniqueConstraints.TryGetValue(CreateIdentifier(constraint.Name), out PgTableConstraint.Unique? unique)
                && unique != null => unique.BackingIndex,
            'x' when table.Exclusions.TryGetValue(CreateIdentifier(constraint.Name), out PgTableConstraint.Exclusion? exclusion)
                && exclusion != null => exclusion.BackingIndex,
            _ => new PgBackingIndex()
        };
    }

    private static PgBackingIndex GetBackingIndexOptions(PgBackingIndex backingIndex, CreateIndex statement, PgIndex index)
    {
        return backingIndex with
        {
            Tablespace = statement.PgOptions?.Tablespace == null ? null : index.Definition.Tablespace,
            FillFactor = index.Definition.FillFactor,
            Buffering = index.Definition.Buffering,
            DeduplicateItems = index.Definition.DeduplicateItems
        };
    }

    private void MapInheritedIndexes(DatabaseObjectDict<PgTable> tables)
    {
        var resolving = new HashSet<ObjectHandle>();
        var resolved = new HashSet<ObjectHandle>();
        foreach (ObjectHandle handle in tables.Keys)
        {
            Resolve(handle);
        }

        void Resolve(ObjectHandle handle)
        {
            if (resolved.Contains(handle))
            {
                return;
            }

            if (!resolving.Add(handle))
            {
                throw new InvalidOperationException($"Cyclic partition relationship encountered while mapping indexes at {handle}.");
            }

            PgTable child = tables[handle];
            if (child.PartitionOf is { } partition)
            {
                ObjectHandle parentHandle = ObjectHandle.Create(partition.Parent, _config.NameHandling);
                if (!tables.TryGetValue(parentHandle, out _))
                {
                    throw new InvalidOperationException(
                        $"Partition parent {partition.Parent} is absent while mapping inherited indexes.");
                }

                Resolve(parentHandle);
                PgTable parent = tables[parentHandle];

                var inheritedExpressionNormalizer = new PgPartitionResolver.InheritedExpressionNormalizer(
                    _config,
                    _componentNormalizer,
                    parent.Name,
                    child.Name);
                (SqlValueList<PgInheritedIndex> inheritedIndexes, SqlValueList<PgInheritedConstraint> inheritedConstraints) =
                    PgPartitionResolver.InheritIndexesAndConstraints(child, parent, inheritedExpressionNormalizer);
                tables[handle] = child with
                {
                    InheritedIndexes = inheritedIndexes,
                    InheritedConstraints = inheritedConstraints
                };
            }
            resolving.Remove(handle);
            resolved.Add(handle);
        }
    }

    private PgIndex NormalizeIndex(CreateIndex statement, ObjectIdentifier table)
    {
        SourceRef source = new(0, 0, 0);
        return _indexNormalizer.NormalizeIndex(
            statement,
            table,
            BuiltInIndexMethod.Btree,
            _config.ServerDefaults,
            _config.NameHandling,
            source,
            (name, schema, _) =>
            {
                ObjectIdentifier id = ObjectIdentifier.FromIdentifier(name, schema, _config.QuoteStyle);
                return new ObjectNameAndHandle(id, ObjectHandle.Create(id, _config.NameHandling));
            });
    }

    private CreateIndex ParseIndex(RelationEntity indexRelation)
    {
        if (!_snapshot.DeparsedRelationsByRelationId.TryGetValue(indexRelation.RelationId, out DeparsedRelationEntity? deparsed)
            || deparsed.IndexDefinition is not { } definition)
        {
            throw new InvalidOperationException($"Index {indexRelation.Name} has no deparsed definition.");
        }
        Statement parsed = ParseStatement(definition);
        return parsed as CreateIndex
            ?? throw new InvalidOperationException($"Deparsed definition for index {indexRelation.Name} did not parse as CREATE INDEX.");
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

    private Identifier GetColumnIdentifier(uint relationId, short columnNumber)
    {
        ColumnEntity column = _snapshot.ColumnsByRelationId.GetValueOrDefault(relationId)?
            .FirstOrDefault(row => row.ColumnNumber == columnNumber)
            ?? throw new InvalidOperationException(
                $"Relation OID {relationId} has no column at attribute number {columnNumber}.");
        return CreateIdentifier(column.Name);
    }

    private ObjectIdentifier CreateName(uint schemaId, string name)
    {
        return ObjectIdentifier.FromStrings(
            _config.CatalogName,
            _snapshot.SchemasById[schemaId].Name,
            name,
            _config.QuoteStyle);
    }

    private Identifier CreateIdentifier(string name)
    {
        return new Identifier(name, _config.QuoteStyle);
    }

    private static Statement ParseStatement(string sql)
    {
        var parser = new PgParser();
        var state = new ParserState(parser.Grammar, [.. new PgLexer().Tokenize(sql)]);
        return parser.ParseStatement(state);
    }

    private static TValue GetRequired<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue> dictionary,
        TKey key,
        string itemName)
        where TKey : notnull
    {
        return dictionary.TryGetValue(key, out TValue? value)
            ? value
            : throw new InvalidOperationException($"Referenced {itemName} OID {key} is absent from the snapshot.");
    }
}
