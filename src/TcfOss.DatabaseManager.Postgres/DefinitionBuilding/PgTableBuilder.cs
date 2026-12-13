using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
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
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgTableBuilder(
    ObjectIdentifier name,
    NameHandling nameHandling,
    INormalizeComponents componentNormalizer,
    AttributeDefaults attributeDefaults,
    PgServerDefaults serverDefaults,
    INormalizeSql sqlNormalizer,
    Func<Identifier, SchemaIdentifier, SourceRef, ObjectNameAndHandle> registerRelationName,
    SourceRef sourceRef)
    : TableBuilder<PgTable>(name, nameHandling, componentNormalizer, sourceRef)
{
    private readonly SqlValueList<PreColumn> _columns = [];
    private readonly PgPartitionNormalizer _partitionNormalizer = new(componentNormalizer, sqlNormalizer);
    private readonly PgExclusionNormalizer _exclusionNormalizer = new(componentNormalizer, sqlNormalizer);
    private readonly PgIndexNormalizer _indexNormalizer = new(componentNormalizer, sqlNormalizer);
    private readonly PgTableBuildingHelper _helper = new(componentNormalizer, sqlNormalizer);
    private readonly Func<Identifier, SchemaIdentifier, SourceRef, ObjectNameAndHandle> _registerRelationName = registerRelationName;

    private bool _unlogged;
    private Identifier? _accessMethod;
    private Identifier? _tablespace;
    private PgPrimaryKey? _primaryKey;
    private readonly DatabaseComponentDict<PgTableConstraint.Unique> _uniqueConstraints = [with(nameHandling)];
    private readonly DatabaseComponentDict<PreForeignKey> _foreignKeys = [with(nameHandling)];
    private readonly DatabaseComponentDict<PgTableConstraint.Check> _checks = [with(nameHandling)];
    private readonly DatabaseComponentDict<ExclusionDeclaration> _exclusions = [with(nameHandling)];
    private readonly DatabaseComponentDict<IndexDeclaration> _indexes = [with(nameHandling)];
    private readonly HashSet<string> _constraintNames = [];

    public IReadOnlyList<PreColumn> Columns => _columns;
    public PgPartitioning? PartitionBy { get; private set; }
    public PrePartition? PartitionOf { get; private set; }

    public override void ApplyCreateTable(CreateTable createTable)
    {
        if (createTable.Temporary != null)
        {
            throw new DefinitionException.TempTable(createTable.Name.ToString(), SourceRef);
        }
        if (createTable.AsSelect != null)
        {
            throw new DefinitionException.CreateTableAsSelect(createTable.Name.ToString(), SourceRef);
        }
        if (createTable.PgOptions is { OnCommit: not null })
        {
            throw new SqlSyntaxException.OnCommitNonTemporary(createTable.Name.ToString(), SourceRef);
        }
        _unlogged = createTable.PgOptions?.Unlogged == true;
        PartitionBy = createTable.PgOptions?.PartitionBy is { } partitionBy
            ? _partitionNormalizer.Normalize(partitionBy)
            : null;
        _accessMethod = ComponentNormalizer.NormalizeSingleIdentifierNullable(createTable.PgOptions?.AccessMethod
            ?? (PartitionBy == null ? serverDefaults.TableAccessMethod : null));
        _tablespace = ComponentNormalizer.NormalizeSingleIdentifierNullable(createTable.PgOptions?.Tablespace
            ?? serverDefaults.Tablespace ?? (PartitionBy == null ? serverDefaults.CatalogTablespace : null));
        if (createTable.PgOptions?.PartitionOf is { } partitionOf)
        {
            foreach (StatementTableOption option in createTable.TableOptions)
            {
                AddOption(option);
            }
            PartitionOf = new PrePartition(ComponentNormalizer.NormalizeObjectName(partitionOf.Parent),
                _partitionNormalizer.Normalize(partitionOf.Bound, SourceRef), createTable, SourceRef);
            foreach (StatementColumn column in createTable.Columns)
            {
                foreach (StatementColumnOption option in column.Options)
                {
                    switch (option)
                    {
                        case StatementColumnOption.PrimaryKey primaryKey:
                            AddColumnPrimaryKey(column.Name, primaryKey, SourceRef);
                            break;
                        case StatementColumnOption.Unique unique:
                            AddColumnUnique(column.Name, unique, SourceRef);
                            break;
                        case StatementColumnOption.CheckConstraint check:
                            AddColumnCheck(check, SourceRef);
                            break;
                    }
                }
            }
            foreach (StatementTableConstraint constraint in createTable.Constraints)
            {
                AddIndexOrConstraint(constraint, SourceRef);
            }
            return;
        }
        base.ApplyCreateTable(createTable);
    }

    public override void AddColumn(StatementColumn column, SourceRef? sourceRef)
    {
        SourceRef actualSource = sourceRef ?? SourceRef;
        if (column is not StatementColumn.Typed typedColumn)
        {
            throw new NotImplementedException("PostgreSQL column construction currently supports typed declarations only.");
        }
        if (!ColumnNames.Add(Handle.GetNamePart(typedColumn.Name, NameHandling)))
        {
            throw new SqlSyntaxException.DuplicateColumn(typedColumn.Name.Name, Name, actualSource);
        }
        Identifier normalizedName = ComponentNormalizer.NormalizeSingleIdentifier(typedColumn.Name);
        var columnName = new ColumnIdentifier(normalizedName.Name, Name, normalizedName.QuoteStyle)
        {
            Source = normalizedName.Source,
            OriginalIdentifiers = normalizedName.OriginalIdentifiers
        };

        ColumnOption.Nullability? nullability = null;
        PgConstraintOptions nullabilityOptions = new();
        ColumnOption.ColumnDefault? defaultValue = null;
        ColumnOption.Generated.AsExpression? generated = null;
        StatementColumnOption.Generated.PgIdentity? identity = null;
        ObjectName? collation = null;
        PgColumnStorageMode? storage = null;
        PgCompressionMethod compression = PgCompressionMethod.Default;

        var seenOptions = new BuilderDuplicateGuard("column", typedColumn.Name);

        foreach (StatementColumnOption option in typedColumn.Options)
        {
            if (option is StatementColumnOption.Default { PgOptions: not null }
                or StatementColumnOption.PgReference)
            {
                throw new DefinitionException($"{nameof(CreateTable)} PostgreSQL column constraint options", actualSource);
            }

            seenOptions.AddGuarded(option, actualSource);

            switch (option)
            {
                case StatementColumnOption.PrimaryKey primaryKey:
                    AddColumnPrimaryKey(typedColumn.Name, primaryKey, actualSource);
                    break;
                case StatementColumnOption.Unique unique:
                    AddColumnUnique(typedColumn.Name, unique, actualSource);
                    break;
                case StatementColumnOption.CheckConstraint check:
                    AddColumnCheck(check, actualSource);
                    break;
                case StatementColumnOption.Nullability nullabilityOption:
                    (nullabilityOptions, nullability) = _helper.ConstructNullability(nullabilityOption, columnName, actualSource);
                    break;
                case StatementColumnOption.Default defaultOption:
                    defaultValue = _helper.ConstructColumnDefault(defaultOption);
                    break;
                case StatementColumnOption.Generated.AsExpression expression:
                    (Expression normalized, Expression flattened) = _helper.GetNormalizedExpressions(expression.Expression);
                    ValidateExpressionScope(normalized, actualSource);
                    generated = new ColumnOption.Generated.AsExpression(normalized,
                        expression.ModeGiven ? expression.Mode : attributeDefaults.GeneratedColumnMode)
                    {
                        NormalizedExpression = flattened
                    };
                    break;
                case StatementColumnOption.Generated.PgIdentity identityOption:
                    identity = identityOption;
                    break;
                case StatementColumnOption.PgCollation collationOption:
                    collation = ComponentNormalizer.NormalizeObjectName(collationOption.Name);
                    break;
                case StatementColumnOption.PgStorage storageOption:
                    storage = storageOption.Mode;
                    break;
                case StatementColumnOption.PgCompression compressionOption:
                    compression = compressionOption.Method;
                    break;
                default:
                    throw new NotImplementedException($"PostgreSQL column option {option.GetType().Name} is not implemented.");
            }
        }
        if (generated != null && defaultValue != null)
        {
            throw new SqlSyntaxException.MutuallyExclusive("GENERATED", "DEFAULT", "column", typedColumn.Name.Name, actualSource);
        }
        if (identity != null && defaultValue != null)
        {
            throw new SqlSyntaxException.MutuallyExclusive("IDENTITY", "DEFAULT", "column", typedColumn.Name.Name, actualSource);
        }
        DataTypeReference dataType = NormalizeDataTypeReference(typedColumn.DataType);
        DataTypeReference elementType = dataType.GetBaseDataType();
        DataType? serialBaseType = elementType switch
        {
            DataTypeReference.BuiltIn builtIn => PgDataType.GetSerialBaseType(builtIn.DataType.GetBaseDataType()),
            DataTypeReference.Named named when named.Name.Values.Count == 1 => named.Name.Values[0].Name switch
            {
                "smallserial" or "serial2" => new PgDataType.PgSmallInt(),
                "serial" or "serial4" => new DataType.Int(),
                "bigserial" or "serial8" => new DataType.BigInt(),
                _ => null
            },
            _ => null
        };
        if (serialBaseType != null)
        {
            if (dataType is DataTypeReference.Array or DataTypeReference.BuiltIn { DataType: PgDataType.Array })
            {
                throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "arrays of SERIAL", actualSource);
            }
            string? conflict = defaultValue != null ? "DEFAULT"
                : generated != null ? "GENERATED"
                : identity != null ? "IDENTITY"
                : nullability is ColumnOption.Nullability.Null ? "NULL"
                : nullabilityOptions.NoInherit ? "NOT NULL NO INHERIT"
                : null;
            if (conflict != null)
            {
                throw new SqlSyntaxException.MutuallyExclusive("SERIAL", conflict, "column", typedColumn.Name.Name, actualSource);
            }
            dataType = new DataTypeReference.BuiltIn(serialBaseType);
            nullability ??= new ColumnOption.Nullability.NotNull();
            defaultValue = new ColumnOption.ColumnDefault.PgSequenceDefault(new PgBackingSequence());
        }
        if (identity != null)
        {
            if (nullability is ColumnOption.Nullability.Null)
            {
                throw new SqlSyntaxException.MutuallyExclusive("IDENTITY", "NULL", "column", typedColumn.Name.Name, actualSource);
            }
            nullability ??= new ColumnOption.Nullability.NotNull();
        }
        _columns.Add(ApplyPrimaryKeyNullability(new PreColumn(columnName, dataType, nullability,
            defaultValue, nullability is ColumnOption.Nullability.NotNull)
        {
            Generated = generated,
            Identity = identity,
            Collation = collation,
            Storage = storage,
            Compression = compression,
            NullabilityOptions = nullabilityOptions,
            SourceRef = actualSource
        }));
    }

    private static DataTypeReference NormalizeDataTypeReference(DataTypeReference reference)
    {
        if (reference is DataTypeReference.Array array)
        {
            DataTypeReference element = NormalizeDataTypeReference(array.ElementType);
            return element is DataTypeReference.BuiltIn builtIn
                ? new DataTypeReference.BuiltIn(new PgDataType.Array(builtIn.DataType))
                : array with { ElementType = element };
        }
        return reference;
    }

    public override void AddIndexOrConstraint(StatementTableConstraint constraint, SourceRef? sourceRef)
    {
        SourceRef actualSource = sourceRef ?? SourceRef;
        if (constraint is StatementTableConstraint.PgUsingIndex)
        {
            throw new DefinitionException($"{nameof(CreateTable)} PostgreSQL constraint options", actualSource);
        }
        switch (constraint)
        {
            case StatementTableConstraint.PrimaryKey primaryKey:
                AddTablePrimaryKey(primaryKey, actualSource);
                break;
            case StatementTableConstraint.UniqueConstraint unique:
                AddTableUnique(unique, actualSource);
                break;
            case StatementTableConstraint.ForeignKey foreignKey:
                AddTableForeignKey(foreignKey, actualSource);
                break;
            case StatementTableConstraint.Check check:
                AddTableCheck(check, actualSource);
                break;
            case StatementTableConstraint.PgExclusion exclusion:
                AddTableExclusion(exclusion, actualSource);
                break;
            default:
                throw new NotImplementedException($"PostgreSQL constraint {constraint.GetType().Name} is not implemented.");
        }
    }

    private void AddColumnPrimaryKey(Identifier column, StatementColumnOption.PrimaryKey primaryKey, SourceRef sourceRef)
    {
        AddTablePrimaryKey(new StatementTableConstraint.PrimaryKey([new StatementKeyPart.Column(column)], primaryKey.Name)
        {
            PgOptions = primaryKey.PgOptions,
            IndexParameters = primaryKey.IndexParameters
        }, sourceRef);
    }

    private void AddColumnUnique(Identifier column, StatementColumnOption.Unique unique, SourceRef sourceRef)
    {
        AddTableUnique(new StatementTableConstraint.UniqueConstraint([new StatementKeyPart.Column(column)], unique.Name)
        {
            NullsDistinct = unique.NullsDistinct,
            IndexParameters = unique.IndexParameters,
            PgOptions = unique.PgOptions
        }, sourceRef);
    }

    private void AddColumnCheck(StatementColumnOption.CheckConstraint check, SourceRef sourceRef)
    {
        AddTableCheck(new StatementTableConstraint.Check(check.Expression, check.Name)
        {
            PgOptions = check.PgOptions
        }, sourceRef);
    }

    private void AddTablePrimaryKey(StatementTableConstraint.PrimaryKey primaryKey, SourceRef sourceRef)
    {
        ValidateTablePrimaryKey(primaryKey, sourceRef);
        if (_primaryKey != null)
        {
            throw new SqlSyntaxException.SpecifiedMoreThanOnce("PRIMARY KEY", "table", Name, sourceRef);
        }
        Identifier keyName = AddConstraintName(primaryKey.Name, "PRIMARY KEY", sourceRef, hasBackingIndex: true);
        SqlValueList<Identifier> columns = NormalizeConstraintColumns(primaryKey.Columns, keyName, sourceRef);
        _primaryKey = new PgPrimaryKey(columns, keyName)
        {
            IncludedColumns = NormalizeIncludedColumns(primaryKey.IncludedColumns, columns, keyName, sourceRef),
            Options = PgConstraintNormalizer.Normalize(primaryKey.PgOptions, "PRIMARY KEY", keyName, sourceRef, allowDeferrable: true),
            BackingIndex = new PgBackingIndex
            {
                Tablespace = ComponentNormalizer.NormalizeSingleIdentifierNullable(primaryKey.IndexParameters?.Tablespace)
            }
        };
        for (int index = 0; index < _columns.Count; index++)
        {
            _columns[index] = ApplyPrimaryKeyNullability(_columns[index]);
        }
    }

    private PreColumn ApplyPrimaryKeyNullability(PreColumn column)
    {
        if (_primaryKey == null || !_primaryKey.Columns.Any(keyColumn => keyColumn.Name == column.Name.Name))
        {
            return column;
        }
        return column with
        {
            NotNull = true,
            Nullability = new ColumnOption.Nullability.NotNull(
                column.Nullability is ColumnOption.Nullability.NotNull notNull ? notNull.Name : null)
        };
    }

    private void AddTableUnique(StatementTableConstraint.UniqueConstraint unique, SourceRef sourceRef)
    {
        ValidateTableUnique(unique, sourceRef);
        Identifier normalizedName = AddConstraintName(unique.Name, "UNIQUE constraint", sourceRef, hasBackingIndex: true);
        SqlValueList<Identifier> columns = NormalizeConstraintColumns(unique.Columns, normalizedName, sourceRef);
        _uniqueConstraints.Add(normalizedName, new PgTableConstraint.Unique(columns, normalizedName)
        {
            IncludedColumns = NormalizeIncludedColumns(unique.IncludedColumns, columns, normalizedName, sourceRef),
            NullsDistinct = unique.NullsDistinct ?? true,
            Options = PgConstraintNormalizer.Normalize(unique.PgOptions, "UNIQUE", normalizedName, sourceRef, allowDeferrable: true),
            BackingIndex = new PgBackingIndex
            {
                Tablespace = ComponentNormalizer.NormalizeSingleIdentifierNullable(unique.IndexParameters?.Tablespace)
            }
        });
    }

    private void AddTableForeignKey(StatementTableConstraint.ForeignKey foreignKey, SourceRef sourceRef)
    {
        ValidateConstraintIndexOptions(foreignKey.Comment, sourceRef);
        Identifier constraintName = AddConstraintName(foreignKey.Name, "FOREIGN KEY", sourceRef);
        _foreignKeys.Add(constraintName, new PreForeignKey(constraintName,
            NormalizeConstraintColumns([.. foreignKey.Columns.Select(column => new StatementKeyPart.Column(column))], constraintName, sourceRef),
            foreignKey.ForeignTable, [.. foreignKey.ForeignColumns.Select(ComponentNormalizer.NormalizeSingleIdentifier)],
            foreignKey.OnDelete ?? attributeDefaults.ForeignKeyOnDelete,
            foreignKey.OnUpdate ?? attributeDefaults.ForeignKeyOnUpdate,
            PgConstraintNormalizer.Normalize(foreignKey.PgOptions, "FOREIGN KEY", constraintName, sourceRef, allowDeferrable: true),
            sourceRef));
    }

    private void AddTableCheck(StatementTableConstraint.Check check, SourceRef sourceRef)
    {
        ValidateConstraintIndexOptions(check.Comment, sourceRef);
        Identifier constraintName = AddConstraintName(check.Name, "CHECK", sourceRef);
        (Expression expression, Expression flattened) = _helper.GetNormalizedExpressions(check.Expression);
        ValidateExpressionScope(expression, sourceRef);
        _checks.Add(constraintName, new PgTableConstraint.Check(expression, constraintName)
        {
            NormalizedExpression = flattened,
            Options = PgConstraintNormalizer.Normalize(check.PgOptions, "CHECK", constraintName, sourceRef, allowNoInherit: true)
        });
    }

    private void AddTableExclusion(StatementTableConstraint.PgExclusion exclusion, SourceRef sourceRef)
    {
        ValidateConstraintIndexOptions(exclusion.Comment, sourceRef);
        Identifier name = AddConstraintName(exclusion.Name, "EXCLUDE", sourceRef, hasBackingIndex: true);
        IndexMethod method = exclusion.Method ?? new IndexMethod.BuiltIn(attributeDefaults.IndexMethod);
        if (method is IndexMethod.Custom custom)
        {
            method = custom with { Method = ComponentNormalizer.NormalizeSingleIdentifier(custom.Method) };
        }

        ValidateIncludedColumnMethod(method, exclusion.IncludedColumns, sourceRef);

        PgTableConstraint.Exclusion normalized = _exclusionNormalizer.Normalize(exclusion, name, method,
            ComponentNormalizer.NormalizeSingleIdentifierNullable(exclusion.IndexParameters?.Tablespace), sourceRef);

        normalized = normalized with
        {
            IncludedColumns = NormalizeIncludedColumns(exclusion.IncludedColumns,
                normalized.Elements.Select(element => element.Key).OfType<PgKeyPart.Column>().Select(column => column.Name), name, sourceRef)
        };

        foreach (PgKeyPart.IndexExpression key in normalized.Elements.Select(element => element.Key).OfType<PgKeyPart.IndexExpression>())
        {
            ValidateExpressionScope(key.Expression, sourceRef);
        }
        if (normalized.Predicate != null)
        {
            ValidateExpressionScope(normalized.Predicate, sourceRef);
        }
        _exclusions.Add(name, new ExclusionDeclaration(normalized, sourceRef));
    }

    private static void ValidateTablePrimaryKey(StatementTableConstraint.PrimaryKey primaryKey, SourceRef? sourceRef)
    {
        if (primaryKey.IndexParameters?.StorageParameters != null)
        {
            throw new DefinitionException($"{nameof(CreateTable)} PostgreSQL primary key index parameters", sourceRef);
        }
        ValidateConstraintIndexOptions(primaryKey.Comment, sourceRef, primaryKey.IndexMethod != null ? new IndexMethod.BuiltIn(primaryKey.IndexMethod) : null,
            primaryKey.IndexOrganization, primaryKey.Options, primaryKey.StorageLocation);
    }

    private static void ValidateTableUnique(StatementTableConstraint.UniqueConstraint unique, SourceRef? sourceRef)
    {
        if (unique.IndexParameters?.StorageParameters != null)
        {
            throw new DefinitionException($"{nameof(CreateTable)} PostgreSQL unique constraint options", sourceRef);
        }
        ValidateConstraintIndexOptions(unique.Comment, sourceRef, unique.IndexMethod,
            unique.IndexOrganization, unique.Options, unique.StorageLocation);
        if (unique.IndexName != null)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "separate UNIQUE index name", sourceRef);
        }
    }

    // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local
    private static void ValidateConstraintIndexOptions(Comment? comment, SourceRef? sourceRef,
        IndexMethod? method = null, IndexOrganization? organization = null,
        SqlValueList<StatementIndexOption>? options = null, IndexStorageLocation? storageLocation = null)
    {
        if (comment != null)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "inline COMMENT", sourceRef);
        }
        if (method != null && method is IndexMethod.BuiltIn builtIn && builtIn.Method != BuiltInIndexMethod.Btree)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"USING {builtIn.Method} on PRIMARY KEY or UNIQUE", sourceRef);
        }
        if (organization != null)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", organization.ToString(), sourceRef);
        }
        ValidateIndexStorageParameters(options, sourceRef);
        if (storageLocation != null)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", storageLocation.ToSql(), sourceRef);
        }
    }

    private static void ValidateIndexStorageParameters(SqlValueList<StatementIndexOption>? options, SourceRef? sourceRef)
    {
        if (options == null)
        {
            return;
        }
        foreach (StatementIndexOption option in options)
        {
            if (option is StatementIndexOption.FillFactor)
            {
                throw new NotImplementedException("PostgreSQL FILLFACTOR support is not implemented.");
            }
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", option.ToSql(), sourceRef);
        }
    }

    public void AddIndex(CreateIndex statement, SourceRef? sourceRef)
    {
        SourceRef actualSource = sourceRef ?? SourceRef;
        if (statement.Name == null)
        {
            throw new DefinitionException.TableConstraintNameRequired("INDEX", Name, actualSource);
        }
        Identifier name = statement.Name;
        switch (statement)
        {
            case CreateIndex.Standard standard:
                ValidateConstraintIndexOptions(standard.Comment, actualSource, organization: standard.IndexOrganization,
                    storageLocation: standard.StorageLocation);
                AddIndexDeclaration(name, standard.Columns, unique: false, standard.IndexMethod, standard.Filter,
                    standard.IncludedColumns, standard.PgOptions, standard.Options, actualSource);
                break;
            case CreateIndex.Unique unique:
                ValidateConstraintIndexOptions(unique.Comment, actualSource, organization: unique.IndexOrganization,
                    storageLocation: unique.StorageLocation);
                AddIndexDeclaration(name, unique.Columns, unique: true, unique.IndexMethod, unique.Filter,
                    unique.IncludedColumns, unique.PgOptions, unique.Options, actualSource);
                break;
            default:
                throw new NotSupportedException("Only basic PostgreSQL standard and unique indexes are supported.");
        }
    }

    private Identifier AddConstraintName(Identifier? name, string constraintType, SourceRef sourceRef, bool hasBackingIndex = false)
    {
        if (name == null)
        {
            throw new DefinitionException.TableConstraintNameRequired(constraintType, Name, sourceRef);
        }
        if (!_constraintNames.Add(Handle.GetNamePart(name, NameHandling)))
        {
            throw new SqlSyntaxException.SpecifiedMoreThanOnce(name.Name, "table", Name, sourceRef);
        }
        return hasBackingIndex
            ? _registerRelationName(name, Name.Schema, sourceRef).Id.ToSimpleIdentifier()
            : ComponentNormalizer.NormalizeSingleIdentifier(name);
    }

    private void AddIndexDeclaration(Identifier name, SqlValueList<StatementKeyPart> columns, bool unique, IndexMethod? method,
        Expression? predicate, IncludedColumns? includedColumns, PgCreateIndexOptions? pgOptions,
        SqlValueList<StatementIndexOption>? storageParameters, SourceRef sourceRef)
    {
        method ??= new IndexMethod.BuiltIn(attributeDefaults.IndexMethod);
        if (pgOptions is { Concurrently: true } or { Only: true })
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "CONCURRENTLY or ON ONLY in a definition", sourceRef);
        }
        if (!IndexMethod.IsBtree(method) && columns.Any(part => part switch
            {
                StatementKeyPart.Column column => column.Direction != null || column.NullsOrder != null,
                StatementKeyPart.IndexExpression expression => expression.Direction != null || expression.NullsOrder != null,
            }))
        {
            throw new SqlSyntaxException.IndexDirectionNotSupported(name.Name, method.ToSql(), Name.ToString(), sourceRef);
        }
        if (!IndexMethod.IsBtree(method) && unique)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"UNIQUE USING {method.ToSql()}", sourceRef);
        }
        if (!unique && pgOptions?.NullsDistinct != null)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "NULLS DISTINCT on a nonunique index", sourceRef);
        }
        ValidateIncludedColumnMethod(method, includedColumns, sourceRef);
        if (columns.Count == 0)
        {
            throw new SqlSyntaxException.EmptyIndexColumnList("An index", sourceRef);
        }
        SqlValueList<PgKeyPart> parts = columns.Map(part => _indexNormalizer.NormalizeKeyPart(part, method, sourceRef));
        PgBackingIndex storage = PgIndexNormalizer.ApplyStorageParameters(new PgBackingIndex(), storageParameters, name, sourceRef, "index");
        uint? fillFactor = PgIndexNormalizer.GetFillFactor(method, storage.FillFactor, sourceRef);

        if (method is IndexMethod.BuiltIn known
            && (storage.Buffering != null && known.Method != BuiltInIndexMethod.Gist
                || storage.DeduplicateItems != null && known.Method != BuiltInIndexMethod.Btree))
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"storage parameters for {method.ToSql()} indexes", sourceRef);
        }

        foreach (PgKeyPart.IndexExpression part in parts.OfType<PgKeyPart.IndexExpression>())
        {
            ValidateExpressionScope(part.Expression, sourceRef);
        }

        Expression? normalizedPredicate = predicate != null ? _helper.GetNormalizedExpression(predicate) : null;
        if (normalizedPredicate != null)
        {
            ValidateExpressionScope(normalizedPredicate, sourceRef);
        }

        name = _registerRelationName(name, Name.Schema, sourceRef).Id.ToSimpleIdentifier();
        _indexes.Add(name, new IndexDeclaration(new PgIndex(parts)
        {
            Name = name,
            Unique = unique,
            Method = method,
            Tablespace = GetIndexTablespace(pgOptions?.Tablespace),
            NullsNotDistinct = pgOptions?.NullsDistinct == false,
            FillFactor = fillFactor,
            Buffering = storage.Buffering == PgIndexBufferingMode.Auto && method is IndexMethod.BuiltIn { Method: var builtInMethod }
                && builtInMethod == BuiltInIndexMethod.Gist
                ? null : storage.Buffering,
            DeduplicateItems = storage.DeduplicateItems == true && IndexMethod.IsBtree(method) ? null : storage.DeduplicateItems,
            Predicate = normalizedPredicate,
            NormalizedPredicate = predicate == null ? null : sqlNormalizer.NormalizeExpression(predicate),
            IncludedColumns = NormalizeIncludedColumns(includedColumns,
                parts.OfType<PgKeyPart.Column>().Select(column => column.Name), name, sourceRef)
        }, sourceRef));
    }

    private static void ValidateIncludedColumnMethod(IndexMethod method, IncludedColumns? includedColumns, SourceRef? sourceRef)
    {
        if (includedColumns != null && !IndexMethod.IsBtree(method) && method is IndexMethod.BuiltIn builtIn && builtIn.Method != BuiltInIndexMethod.Gist && builtIn.Method != BuiltInIndexMethod.SpGist)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"INCLUDE with {method.ToSql()} indexes", sourceRef);
        }
    }

    public override void AddOption(StatementTableOption tableOption)
    {
        throw new NotImplementedException();
    }

    public override PseudoTable ToPseudoTable()
    {
        return new PseudoTable(Name.Name, Name, [.. _columns.Select(column => column.Name.Name)], PseudoTableType.Table);
    }

    public override PgTable ToTable()
    {
        throw new NotImplementedException("PostgreSQL table construction requires a path and type resolution manager.");
    }


    private PgIdentityOptions? ResolveIdentityOptions(StatementColumnOption.Generated.PgIdentity identity,
        DataType dataType, ColumnIdentifier column, SourceRef? sourceRef)
    {
        (long typeMinimum, long typeMaximum) = dataType switch
        {
            PgDataType.PgSmallInt => (short.MinValue, short.MaxValue),
            DataType.Int => (int.MinValue, int.MaxValue),
            DataType.BigInt => (long.MinValue, long.MaxValue),
            _ => throw new SqlSyntaxException.AutoIncrementIntegerOnly(column.ToSimpleIdentifier(), Name, sourceRef)
        };

        long? start = null;
        long increment = 1;
        long? minimum = null;
        long? maximum = null;
        long cache = 1;
        bool cycle = false;

        var seenOptions = new BuilderDuplicateGuard("column", column.ToSimpleIdentifier());

        foreach (PgStatementSequenceOption option in identity.Options ?? [])
        {
            seenOptions.AddGuarded(option, sourceRef);
            switch (option)
            {
                case PgStatementSequenceOption.Start startOption:
                    start = startOption.Value;
                    break;
                case PgStatementSequenceOption.Increment incrementOption:
                    increment = incrementOption.Value;
                    break;
                case PgStatementSequenceOption.MinValue minimumOption:
                    minimum = minimumOption.Value;
                    break;
                case PgStatementSequenceOption.MaxValue maximumOption:
                    maximum = maximumOption.Value;
                    break;
                case PgStatementSequenceOption.Cache cacheOption:
                    cache = cacheOption.Value;
                    break;
                case PgStatementSequenceOption.Cycle cycleOption:
                    cycle = cycleOption.Enabled;
                    break;
                case PgStatementSequenceOption.SequenceName:
                    break;
                default:
                    throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"identity sequence option {option.DuplicateCheckKey}", sourceRef);
            }
        }

        if (increment == 0)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "zero identity sequence increment", sourceRef);
        }
        if (cache <= 0)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "nonpositive identity sequence cache", sourceRef);
        }

        long effectiveMinimum = minimum ?? (increment > 0 ? 1 : typeMinimum);
        long effectiveMaximum = maximum ?? (increment > 0 ? typeMaximum : -1);

        if (effectiveMinimum < typeMinimum || effectiveMinimum > typeMaximum
            || effectiveMaximum < typeMinimum || effectiveMaximum > typeMaximum)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "identity sequence bounds outside the integer type range", sourceRef);
        }
        if (effectiveMinimum >= effectiveMaximum)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "identity sequence MINVALUE not less than MAXVALUE", sourceRef);
        }
        long effectiveStart = start ?? (increment > 0 ? effectiveMinimum : effectiveMaximum);
        if (effectiveStart < effectiveMinimum || effectiveStart > effectiveMaximum)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "identity sequence start outside its bounds", sourceRef);
        }
        if (seenOptions.Count == 0 || (seenOptions.Count == 1 && seenOptions.Contains("SEQUENCE NAME")))
        {
            return null;
        }

        return new PgIdentityOptions(
            seenOptions.Contains("START") ? effectiveStart : null,
            seenOptions.Contains("INCREMENT") ? increment : null,
            seenOptions.Contains("MINVALUE") ? new PgIdentityOptions.Bound(effectiveMinimum) : null,
            seenOptions.Contains("MAXVALUE") ? new PgIdentityOptions.Bound(effectiveMaximum) : null,
            seenOptions.Contains("CACHE") ? cache : null,
            seenOptions.Contains("CYCLE") ? cycle : null);
    }

    public PgTable ToTable(PgTypeResolutionManager manager, PgTypeDefaultsResolver typeDefaultResolver)
    {
        if (PartitionOf != null)
        {
            throw new DefinitionException($"{nameof(CreateTable)} PostgreSQL partition parent resolution", PartitionOf.SourceRef);
        }
        SqlValueList<PgColumn> columns = _columns.Map(column =>
        {
            DataType dataType = manager.ResolveStoredType(column.DataType, Name, column.SourceRef);
            if (column.Generated?.Mode == GenerationMode.Virtual && dataType.GetBaseDataType() is PgDataType.Custom)
            {
                throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "virtual generated columns with user-defined types", column.SourceRef);
            }
            PgColumnStorageMode typeStorage = typeDefaultResolver.GetStorage(dataType);
            PgIdentityOptions? identityOptions = column.Identity is { } identity
                ? ResolveIdentityOptions(identity, dataType, column.Name, column.SourceRef)
                : null;
            ObjectName? sequenceName = column.Identity?.Options?.OfType<PgStatementSequenceOption.SequenceName>().SingleOrDefault()?.Name;
            ObjectName? typeCollation = typeDefaultResolver.GetCollation(dataType, column.Collation);
            return new PgColumn(column.Name, dataType)
            {
                Collation = ComponentNormalizer.NormalizeObjectNameNullable(typeCollation),
                Nullability = column.Nullability ?? new ColumnOption.Nullability.Null(),
                NullabilityOptions = column.NullabilityOptions,
                Default = PgTableBuildingHelper.FinalizeColumnDefault(column.Default, dataType, typeDefaultResolver),
                Storage = column.Storage == null || column.Storage == PgColumnStorageMode.Default ? typeStorage : column.Storage,
                Compression = column.Compression,
                Generated = column.Generated,
                Identity = column.Identity == null ? null : new PgIdentity(column.Identity.Always,
                    new PgBackingSequence(sequenceName == null
                        ? null
                        : ComponentNormalizer.NormalizeObjectIdentifier(ObjectIdentifier.FromObjectName(sequenceName, Name.Schema, null)),
                        identityOptions))
            };
        });

        return ToTable(columns, manager);
    }

    public PgTable ToTable(SqlValueList<PgColumn> columns, PgTypeResolutionManager manager)
    {
        HashSet<string> columnNames = [.. columns.Select(column => column.Name.Name)];
        if (_primaryKey != null)
        {
            ValidateColumnReferences(_primaryKey.Columns, _primaryKey.Name.Name, SourceRef, columnNames);
            ValidateColumnReferences(_primaryKey.IncludedColumns?.Columns ?? [], _primaryKey.Name.Name, SourceRef, columnNames);
            columns = columns.Map(column => _primaryKey.Columns.Any(key => key.Name == column.Name.Name)
                ? column with
                {
                    Nullability = new ColumnOption.Nullability.NotNull(
                        column.Nullability is ColumnOption.Nullability.NotNull notNull ? notNull.Name : null)
                }
                : column);
        }

        foreach (PgTableConstraint.Unique unique in _uniqueConstraints.Values)
        {
            ValidateColumnReferences(unique.Columns, unique.Name!.Name, SourceRef, columnNames);
            ValidateColumnReferences(unique.IncludedColumns?.Columns ?? [], unique.Name.Name, SourceRef, columnNames);
        }

        var foreignKeys = new DatabaseComponentDict<PgTableConstraint.ForeignKey>(NameHandling);
        foreach (PreForeignKey foreignKey in _foreignKeys.Values)
        {
            ValidateColumnReferences(foreignKey.Columns, foreignKey.Name.Name, foreignKey.SourceRef, columnNames);
            foreignKeys.Add(foreignKey.Name, new PgTableConstraint.ForeignKey(foreignKey.Columns,
                ResolveForeignTable(foreignKey, manager), foreignKey.ReferencedColumns, foreignKey.Name)
            {
                OnDelete = foreignKey.OnDelete,
                OnUpdate = foreignKey.OnUpdate,
                Options = foreignKey.Options
            });
        }

        var indexes = new DatabaseComponentDict<PgIndex>(NameHandling);
        foreach (IndexDeclaration declaration in _indexes.Values)
        {
            ValidateIndexColumnReferences(declaration.Index.Columns, declaration.Index.IncludedColumns, declaration.Index.Name, declaration.SourceRef, columnNames);
            indexes.Add(declaration.Index.Name, declaration.Index);
        }

        var exclusions = new DatabaseComponentDict<PgTableConstraint.Exclusion>(NameHandling);
        foreach (ExclusionDeclaration declaration in _exclusions.Values)
        {
            ValidateIndexColumnReferences(declaration.Constraint.Elements.Select(element => element.Key),
                declaration.Constraint.IncludedColumns, declaration.Constraint.Name!, declaration.SourceRef, columnNames);
            exclusions.Add(declaration.Constraint.Name!, declaration.Constraint);
        }

        var result = new PgTable(Name, columns)
        {
            Unlogged = _unlogged,
            AccessMethod = _accessMethod,
            Tablespace = _tablespace,
            PartitionBy = PartitionBy,
            PrimaryKey = _primaryKey,
            Checks = [with(_checks)],
            ForeignKeys = foreignKeys,
            UniqueConstraints = [with(_uniqueConstraints)],
            Exclusions = exclusions,
            Indexes = indexes
        };

        foreach (PgTableConstraint.Check check in _checks.Values)
        {
            PgTableBuildingHelper.ValidateExpressionColumns(check.Expression, result, NameHandling, SourceRef);
        }
        for (int index = 0; index < result.Columns.Count; index++)
        {
            if (result.Columns[index].Generated is ColumnOption.Generated.AsExpression expression)
            {
                PgTableBuildingHelper.ValidateExpressionColumns(expression.Expression, result, NameHandling,
                    PartitionOf == null ? _columns[index].SourceRef : PartitionOf.SourceRef);
            }
        }
        foreach (IndexDeclaration declaration in _indexes.Values)
        {
            ValidateIndexExpressions(declaration.Index.Columns, declaration.Index.Predicate, result, declaration.SourceRef);
        }
        foreach (ExclusionDeclaration declaration in _exclusions.Values)
        {
            ValidateIndexExpressions(declaration.Constraint.Elements.Select(element => element.Key), declaration.Constraint.Predicate, result, declaration.SourceRef);
        }
        return result;
    }

    private void ValidateIndexColumnReferences(IEnumerable<PgKeyPart> keyParts, IncludedColumns? includedColumns, Identifier name,
        SourceRef? sourceRef, HashSet<string> columnNames)
    {
        ValidateColumnReferences(keyParts.OfType<PgKeyPart.Column>().Select(column => column.Name), name.Name, sourceRef, columnNames);
        ValidateColumnReferences(includedColumns?.Columns ?? [], name.Name, sourceRef, columnNames);
    }

    private void ValidateIndexExpressions(IEnumerable<PgKeyPart> keyParts, Expression? predicate, PgTable table, SourceRef? sourceRef)
    {
        foreach (PgKeyPart.IndexExpression part in keyParts.OfType<PgKeyPart.IndexExpression>())
        {
            PgTableBuildingHelper.ValidateExpressionColumns(part.Expression, table, NameHandling, sourceRef);
        }
        if (predicate != null)
        {
            PgTableBuildingHelper.ValidateExpressionColumns(predicate, table, NameHandling, sourceRef);
        }
    }

    private void ValidateColumnReferences(IEnumerable<Identifier> columns, string keyName, SourceRef? sourceRef, HashSet<string> columnNames)
    {
        foreach (Identifier column in columns)
        {
            if (!columnNames.Contains(column.Name))
            {
                throw new SqlSyntaxException.IndexColumnNotFound(keyName, Name, column, sourceRef);
            }
        }
    }

    private Identifier GetIndexTablespace(Identifier? explicitTablespace)
    {
        return ComponentNormalizer.NormalizeSingleIdentifier(explicitTablespace
            ?? serverDefaults.Tablespace ?? serverDefaults.CatalogTablespace);
    }

    private IncludedColumns? NormalizeIncludedColumns(IncludedColumns? includedColumns, IEnumerable<Identifier> keyColumns,
        Identifier indexName, SourceRef? indexSource)
    {
        if (includedColumns == null)
        {
            return null;
        }
        if (includedColumns.Columns.Count == 0)
        {
            throw new SqlSyntaxException.EmptyIndexColumnList("An index INCLUDE clause", indexSource);
        }
        var seen = keyColumns.Select(column => column.Name).ToHashSet();
        SqlValueList<Identifier> normalized = [];
        foreach (Identifier column in includedColumns.Columns)
        {
            Identifier actual = ComponentNormalizer.NormalizeSingleIdentifier(column);
            if (!seen.Add(actual.Name))
            {
                throw new SqlSyntaxException.SpecifiedMoreThanOnce(actual.Name, "index", indexName, indexSource);
            }
            normalized.Add(actual);
        }
        return new IncludedColumns(normalized);
    }

    private ObjectIdentifier ResolveForeignTable(PreForeignKey foreignKey, PgTypeResolutionManager manager)
    {
        try
        {
            return ((PgDataType.Custom)manager.Resolve(new DataTypeReference.Named(foreignKey.ReferencedTable), Name.Schema, foreignKey.SourceRef)).Name;
        }
        catch (SqlSyntaxException.TypeNotFound)
        {
            throw new SqlSyntaxException.ForeignKeyReferencedTableNotFound(foreignKey.Name.Name, Name,
                ObjectIdentifier.FromObjectName(foreignKey.ReferencedTable, Name.Schema, null), foreignKey.SourceRef);
        }
    }

    private SqlValueList<Identifier> NormalizeConstraintColumns(SqlValueList<StatementKeyPart> keyParts, Identifier constraintName, SourceRef? sourceRef)
    {
        if (keyParts.Count == 0)
        {
            throw new SqlSyntaxException.EmptyIndexColumnList("A primary key", sourceRef);
        }
        SqlValueList<Identifier> result = [];
        var seen = new HashSet<string>();
        foreach (StatementKeyPart keyPart in keyParts)
        {
            if (keyPart is not StatementKeyPart.Column { Length: null, Direction: null } column)
            {
                throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "index expressions, prefix lengths, or sort directions in PRIMARY KEY/UNIQUE constraints", sourceRef);
            }
            Identifier actual = ComponentNormalizer.NormalizeSingleIdentifier(column.Name);
            if (!seen.Add(actual.Name))
            {
                throw new SqlSyntaxException.SpecifiedMoreThanOnce(actual.Name, "constraint", constraintName, sourceRef);
            }
            result.Add(actual);
        }
        return result;
    }

#pragma warning disable IDE0060 // Remove unused parameter
    private void ValidateExpressionScope(Expression expression, SourceRef? sourceRef)
#pragma warning restore IDE0060 // Remove unused parameter
    {
        foreach (SqlValueList<Identifier> identifiers in TableBuildingHelper.GetExpressionColumnReferences(expression))
        {
            if (identifiers.Count > 1)
            {
                bool ownTable = identifiers.Count <= 4
                    && Handle.GetNamePart(identifiers[^2], NameHandling) == Name.Name
                    && (identifiers.Count < 3 || Handle.GetNamePart(identifiers[^3], NameHandling) == Name.Schema.Name)
                    && (identifiers.Count < 4 || Handle.GetNamePart(identifiers[0], NameHandling) == Name.Schema.Catalog.Name);
                if (!ownTable)
                {
                    throw new NotImplementedException("Composite-field or external-table references in constraint/index expressions are not implemented.");
                }
            }
        }
    }

    protected override DataType GetNormalizedDataType(DataType dataType)
    {
        throw new NotImplementedException();
    }

    public sealed record PreColumn(ColumnIdentifier Name, DataTypeReference DataType,
        ColumnOption.Nullability? Nullability, ColumnOption.ColumnDefault? Default, bool NotNull)
    {
        public ObjectName? Collation { get; init; }
        public PgColumnStorageMode? Storage { get; init; }
        public PgCompressionMethod Compression { get; init; } = PgCompressionMethod.Default;
        public PgConstraintOptions NullabilityOptions { get; init; } = new();
        public ColumnOption.Generated.AsExpression? Generated { get; init; }
        public StatementColumnOption.Generated.PgIdentity? Identity { get; init; }
        public SourceRef? SourceRef { get; init; }
    }

    public sealed record PrePartition(ObjectName Parent, PgPartitionBounds Bound, CreateTable Statement, SourceRef? SourceRef);

    private sealed record ExclusionDeclaration(PgTableConstraint.Exclusion Constraint, SourceRef? SourceRef);

    private sealed record PreForeignKey(
        Identifier Name,
        SqlValueList<Identifier> Columns,
        ObjectName ReferencedTable,
        SqlValueList<Identifier> ReferencedColumns,
        ReferentialAction? OnDelete,
        ReferentialAction? OnUpdate,
        PgConstraintOptions Options,
        SourceRef? SourceRef);

    private sealed record IndexDeclaration(PgIndex Index, SourceRef? SourceRef);
}
