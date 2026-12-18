using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.Configuration.Attributes;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>Maps collatable user-defined type rows and their type identities.</summary>
public sealed class PgTypeMapper(PgConfig config, PgDbSnapshot snapshot, PgObjectScope scope)
{
    private readonly PgConfig _config = config;
    private readonly PgDbSnapshot _snapshot = snapshot;
    private readonly PgObjectScope _scope = scope;

    public PgTypeMappingResult Map()
    {
        var resolver = new SnapshotTypeResolver(_config, _snapshot);

        var types = new DatabaseObjectDict<PgCustomType>(_config.NameHandling);
        var identities = new DatabaseObjectDict<PgTypeIdentity>(_config.NameHandling);
        foreach (DataTypeEntity row in _scope.SelectManaged(
            _snapshot.DataTypesById.Values,
            PgSystemTableIds.DataType,
            type => type.DataTypeId,
            type => type.SchemaId,
            type => type.Name))
        {
            ObjectIdentifier name = CreateName(row.SchemaId, row.Name);
            PgCustomType type = row.TypeKind switch
            {
                TypeKind.Enum => new PgCustomType.Enumerated(name, [.. GetEnumLabels(row.DataTypeId)]),
                TypeKind.Composite => BuildComposite(row),
                TypeKind.Range => BuildRange(row),
                TypeKind.Domain => BuildDomain(row),
                TypeKind.Base when row.TypeCategory != TypeCategory.Array => BuildBase(row),
                _ => throw new InvalidOperationException(
                    $"Unsupported PostgreSQL type kind '{row.TypeKind}' for {name}.")
            };

            ObjectHandle handle = type.GetHandle(_config.NameHandling);
            types.Add(handle, type);
            identities.Add(handle, new PgTypeIdentity(name, new PgDataType.Custom(name)));

            if (type is PgCustomType.Range rangeType
                && _snapshot.RangeTypesByDataTypeId.TryGetValue(row.DataTypeId, out RangeTypeEntity? rangeRow)
                && rangeRow.MultirangeTypeId != 0)
            {
                ObjectIdentifier multirangeName = resolver.GetName(rangeRow.MultirangeTypeId);
                ObjectHandle multirangeHandle = ObjectHandle.Create(
                    multirangeName,
                    _config.NameHandling,
                    PgNameScopes.Type);
                identities.Add(
                    multirangeHandle,
                    new PgTypeIdentity(multirangeName, new PgDataType.Custom(multirangeName), rangeType.Name));
            }
        }

        return new PgTypeMappingResult(types, identities);

        IEnumerable<string> GetEnumLabels(uint typeId)
        {
            if (!_snapshot.EnumLabelsByDataTypeId.TryGetValue(typeId, out IReadOnlyList<EnumLabelEntity>? labels))
            {
                throw new InvalidOperationException($"Enum type OID {typeId} has no recorded labels.");
            }
            return labels.Select(label => label.Label);
        }

        PgCustomType.Composite BuildComposite(DataTypeEntity type)
        {
            if (!_snapshot.RelationsById.TryGetValue(type.CompositeRelationId, out RelationEntity? relation)
                || !_snapshot.ColumnsByRelationId.TryGetValue(type.CompositeRelationId, out IReadOnlyList<ColumnEntity>? columns))
            {
                throw new InvalidOperationException(
                    $"Composite type {type.Name} has no relation or attribute rows.");
            }

            return new PgCustomType.Composite(
                CreateName(type.SchemaId, type.Name),
                [.. columns.Select(column => new PgCompositeTypeField(
                    new Identifier(column.Name, _config.QuoteStyle),
                    resolver.Resolve(column.DataTypeId, column.TypeModifier, column.ArrayDimensions),
                    GetExplicitCollationName(
                        PgSystemTableIds.Relation,
                        relation.RelationId,
                        column.ColumnNumber,
                        column.CollationId)))]);
        }

        PgCustomType.Range BuildRange(DataTypeEntity type)
        {
            if (!_snapshot.RangeTypesByDataTypeId.TryGetValue(type.DataTypeId, out RangeTypeEntity? range))
            {
                throw new InvalidOperationException($"Range type {type.Name} has no pg_range row.");
            }

            ObjectName? opClassName = null;
            if (range.OperatorClassId != 0)
            {
                if (!_snapshot.OperatorClassesById.TryGetValue(range.OperatorClassId, out OperatorClassEntity? opClass))
                {
                    throw new InvalidOperationException(
                        $"Range type {type.Name} refers to missing operator class OID {range.OperatorClassId}.");
                }
                if (!opClass.IsDefault)
                {
                    opClassName = CreateName(opClass.SchemaId, opClass.Name).ToObjectName(2);
                }
            }

            ObjectIdentifier? multirangeName = range.MultirangeTypeId == 0
                ? null
                : resolver.GetName(range.MultirangeTypeId);
            return new PgCustomType.Range(
                CreateName(type.SchemaId, type.Name),
                resolver.Resolve(range.SubtypeId))
            {
                SubtypeOpClass = opClassName,
                Collation = HasExplicitCollation(
                    PgSystemTableIds.DataType,
                    range.DataTypeId,
                    0,
                    range.CollationId)
                    ? GetCollationName(range.CollationId)
                    : null,
                Canonical = GetSupportFunction(range.CanonicalFunctionId),
                SubtypeDiff = GetSupportFunction(range.SubtypeDifferenceFunctionId),
                MultirangeTypeName = multirangeName?.ToObjectName(2),
            };
        }

        PgCustomType.Domain BuildDomain(DataTypeEntity type)
        {
            if (!_snapshot.DeparsedDomainsByTypeId.TryGetValue(type.DataTypeId, out DeparsedDomainEntity? deparsed))
            {
                throw new InvalidOperationException($"Domain {type.Name} has no deparsed type row.");
            }

            Expression? defaultExpression = deparsed.DefaultDefinition is { } defaultSql
                ? NormalizeDomainExpression(defaultSql, "DEFAULT")
                : null;
            List<PgDomainConstraint> domainConstraints = [];
            if (_snapshot.ConstraintsByDataTypeId.TryGetValue(type.DataTypeId, out IReadOnlyList<ConstraintEntity>? constraints))
            {
                foreach (ConstraintEntity constraint in constraints)
                {
                    if (constraint.ConstraintKind is not ('c' or 'n'))
                    {
                        continue;
                    }
                    if (!_snapshot.DeparsedObjectsByObject.TryGetValue(
                        (PgSystemTableIds.Constraint, constraint.ConstraintId),
                        out DeparsedObjectEntity? deparsedConstraint))
                    {
                        throw new InvalidOperationException(
                            $"Domain constraint {constraint.Name} has no deparsed definition.");
                    }
                    domainConstraints.Add(MapDomainConstraint(constraint, deparsedConstraint.Definition));
                }
            }

            if (type.IsNotNull && !domainConstraints.OfType<PgDomainConstraint.Nullability>().Any(item => item.NotNull))
            {
                domainConstraints.Add(new PgDomainConstraint.Nullability(true));
            }

            return new PgCustomType.Domain(
                CreateName(type.SchemaId, type.Name),
                resolver.Resolve(type.BaseTypeId, type.TypeModifier))
            {
                Collation = HasExplicitCollation(
                    PgSystemTableIds.DataType,
                    type.DataTypeId,
                    0,
                    type.CollationId)
                    ? GetCollationName(type.CollationId)
                    : null,
                Default = defaultExpression,
                NormalizedDefault = defaultExpression is null
                    ? null
                    : _expressionNormalizer.NormalizeExpression(defaultExpression),
                Constraints = [.. domainConstraints]
            };
        }

        PgCustomType.Base BuildBase(DataTypeEntity type)
        {
            PgTypeSupportFunction RequiredFunction(uint routineId, string option)
            {
                return GetSupportFunction(routineId)
                    ?? throw new InvalidOperationException(
                        $"Base type {type.Name} has no {option} support function.");
            }

            return new PgCustomType.Base(
                CreateName(type.SchemaId, type.Name),
                new PgBaseTypeOptions(
                    RequiredFunction(type.InputFunctionId, "input"),
                    RequiredFunction(type.OutputFunctionId, "output"))
                {
                    Receive = GetSupportFunction(type.ReceiveFunctionId),
                    Send = GetSupportFunction(type.SendFunctionId),
                    TypmodIn = GetSupportFunction(type.TypeModifierInputFunctionId),
                    TypmodOut = GetSupportFunction(type.TypeModifierOutputFunctionId),
                    Analyze = GetSupportFunction(type.AnalyzeFunctionId),
                    Subscript = GetSupportFunction(type.SubscriptFunctionId),
                    InternalLength = type.InternalLength < 0
                        ? new PgInternalTypeLength.Variable()
                        : new PgInternalTypeLength.Fixed((uint)type.InternalLength),
                    PassedByValue = type.PassedByValue,
                    Alignment = ParseAlignment(type.Alignment, type.Name),
                    Storage = ParseStorage(type.StorageMode, type.Name),
                    Category = type.TypeCategory.ToString(),
                    Preferred = type.IsPreferred,
                    Default = type.DefaultExpression,
                    Element = type.ElementTypeId == 0 ? null : resolver.Resolve(type.ElementTypeId),
                    Delimiter = type.ArrayDelimiter.ToString(),
                    Collatable = type.CollationId != 0
                });
        }

        PgDomainConstraint MapDomainConstraint(ConstraintEntity constraint, string definition)
        {
            string sql = $"CREATE DOMAIN pg_catalog.__dbman_domain AS text {definition}";
            CreateDomain parsed = ParseDomain(sql);
            StatementDomainConstraint statementConstraint = parsed.Constraints.Single();
            if (statementConstraint is StatementDomainConstraint.Check check)
            {
                Expression expression = _expressionNormalizer.NormalizeExpressionNoFlatten(check.Expression);
                return new PgDomainConstraint.Check(
                    expression,
                    new Identifier(constraint.Name, _config.QuoteStyle))
                {
                    NormalizedExpression = _expressionNormalizer.NormalizeExpression(check.Expression)
                };
            }
            if (statementConstraint is StatementDomainConstraint.Nullability nullability)
            {
                return new PgDomainConstraint.Nullability(
                    nullability.NotNull,
                    new Identifier(constraint.Name, _config.QuoteStyle));
            }
            throw new InvalidOperationException(
                $"Unsupported domain constraint kind '{constraint.ConstraintKind}' for {constraint.Name}.");
        }

        Expression NormalizeDomainExpression(string sql, string clause)
        {
            CreateDomain parsed = ParseDomain($"CREATE DOMAIN pg_catalog.__dbman_domain AS text {clause} {sql}");
            return parsed.Default
                ?? throw new InvalidOperationException($"PostgreSQL did not parse domain {clause} expression.");
        }

        PgTypeSupportFunction? GetSupportFunction(uint routineId)
        {
            if (routineId == 0)
            {
                return null;
            }
            if (!_snapshot.RoutinesById.TryGetValue(routineId, out RoutineEntity? routine))
            {
                throw new InvalidOperationException(
                    $"PostgreSQL type support routine OID {routineId} is absent from the snapshot.");
            }

            DataType[] parameters = [.. routine.InputParameterTypeIds.Select(typeId => resolver.Resolve(typeId))];
            ObjectName routineName = CreateName(routine.SchemaId, routine.Name).ToObjectName(2);
            return new PgTypeSupportFunction(routineName, PgRoutineIdentityBuilder.GetSignature(parameters));
        }

        ObjectName? GetExplicitCollationName(
            uint classId,
            uint objectId,
            int objectSubId,
            uint collationId)
        {
            return HasExplicitCollation(classId, objectId, objectSubId, collationId)
                ? GetCollationName(collationId)
                : null;
        }

        bool HasExplicitCollation(uint classId, uint objectId, int objectSubId, uint collationId)
        {
            return collationId != 0
                && _snapshot.DependenciesByObject.TryGetValue((classId, objectId, objectSubId), out IReadOnlyList<DependencyEntity>? dependencies)
                && dependencies.Any(dependency =>
                    dependency.ReferencedObjectClassId == PgSystemTableIds.Collation
                    && dependency.ReferencedObjectId == collationId);
        }

        ObjectName GetCollationName(uint collationId)
        {
            if (!_snapshot.CollationsById.TryGetValue(collationId, out CollationEntity? collation))
            {
                throw new InvalidOperationException($"Collation OID {collationId} is absent from the snapshot.");
            }
            return CreateName(collation.SchemaId, collation.Name).ToObjectName(2);
        }

        ObjectIdentifier CreateName(uint schemaId, string name)
        {
            return ObjectIdentifier.FromStrings(
                _config.CatalogName,
                _snapshot.SchemasById[schemaId].Name,
                name,
                _config.QuoteStyle);
        }

        PgTypeAlignment ParseAlignment(char value, string typeName)
        {
            return value switch
            {
                'c' => PgTypeAlignment.Char,
                's' => PgTypeAlignment.Int2,
                'i' => PgTypeAlignment.Int4,
                'd' => PgTypeAlignment.Double,
                _ => throw new InvalidOperationException(
                    $"Unsupported PostgreSQL alignment '{value}' for base type {typeName}.")
            };
        }

        PgColumnStorageMode ParseStorage(char value, string typeName)
        {
            return value switch
            {
                'p' => PgColumnStorageMode.Plain,
                'e' => PgColumnStorageMode.External,
                'x' => PgColumnStorageMode.Extended,
                'm' => PgColumnStorageMode.Main,
                _ => throw new InvalidOperationException(
                    $"Unsupported PostgreSQL storage mode '{value}' for base type {typeName}.")
            };
        }
    }

    private readonly PgExpressionNormalizer _expressionNormalizer = new(config, new PgComponentNormalizer(config));

    private static CreateDomain ParseDomain(string sql)
    {
        var parser = new PgParser();
        var state = new ParserState(Grammar.Pg | Grammar.PgPl, [.. new PgLexer().Tokenize(sql)]);
        return parser.ParseStatement(state) as CreateDomain
            ?? throw new InvalidOperationException("Expected a PostgreSQL CREATE DOMAIN statement.");
    }

    private sealed class SnapshotTypeResolver(
        PgConfig config,
        PgDbSnapshot snapshot)
    {
        private readonly PgConfig _config = config;
        private readonly PgDbSnapshot _snapshot = snapshot;
        private readonly IReadOnlyDictionary<uint, DataTypeEntity> _types = snapshot.DataTypesById;
        private readonly HashSet<uint> _resolving = [];

        public ObjectIdentifier GetName(uint typeId)
        {
            if (!_types.TryGetValue(typeId, out DataTypeEntity? type))
            {
                throw new InvalidOperationException($"Data type OID {typeId} is absent from the snapshot.");
            }
            return ObjectIdentifier.FromStrings(
                _config.CatalogName,
                _snapshot.SchemasById[type.SchemaId].Name,
                type.Name,
                _config.QuoteStyle);
        }

        public DataType Resolve(uint typeId, int typeModifier = -1, short arrayDimensions = 0)
        {
            if (!_types.TryGetValue(typeId, out DataTypeEntity? row))
            {
                throw new InvalidOperationException($"Data type OID {typeId} is absent from the snapshot.");
            }
            if (!_resolving.Add(typeId))
            {
                throw new InvalidOperationException($"Cyclic PostgreSQL data type reference at {row.Name}.");
            }

            try
            {
                string schemaName = _snapshot.SchemasById[row.SchemaId].Name;
                DataType result;
                if (row.ElementTypeId != 0)
                {
                    result = new PgDataType.Array(Resolve(row.ElementTypeId, typeModifier));
                    typeModifier = -1;
                }
                else if (schemaName == "pg_catalog" && PgBuiltInTypes.ByCatalogName.TryGetValue(row.Name, out DataType? builtIn))
                {
                    result = builtIn;
                }
                else if (schemaName == "pg_catalog" && PgBuiltInTypes.IsCatalogTypeName(row.Name))
                {
                    result = new PgDataType.Custom(GetName(row.DataTypeId));
                }
                else
                {
                    result = new PgDataType.Custom(GetName(row.DataTypeId));
                }

                result = ApplyTypeModifier(result, row.Name, typeModifier);
                for (int dimension = 1; dimension < arrayDimensions; dimension++)
                {
                    result = new PgDataType.Array(result);
                }
                return result;
            }
            finally
            {
                _resolving.Remove(typeId);
            }
        }

        private static DataType ApplyTypeModifier(DataType type, string catalogName, int typeModifier)
        {
            if (typeModifier < 0)
            {
                return type;
            }
            if (type is PgDataType.Array array)
            {
                return new PgDataType.Array(ApplyTypeModifier(array.ElementType, catalogName, typeModifier));
            }

            return catalogName switch
            {
                "bpchar" => new PgDataType.PgBpchar(checked((uint)(typeModifier - 4))),
                "varchar" => new PgDataType.PgVarchar(checked((uint)(typeModifier - 4))),
                "bit" => new PgDataType.PgBit(checked((uint)(typeModifier - 4))),
                "varbit" => new PgDataType.PgVarbit(checked((uint)(typeModifier - 4))),
                "numeric" => DecodeNumeric(typeModifier),
                "time" => new PgDataType.PgTime((uint)typeModifier),
                "timetz" => new PgDataType.PgTime((uint)typeModifier, true),
                "timestamp" => new PgDataType.PgTimestamp((uint)typeModifier),
                "timestamptz" => new PgDataType.PgTimestamp((uint)typeModifier, true),
                _ => type
            };
        }

        private static PgDataType.PgNumeric DecodeNumeric(int typeModifier)
        {
            int packed = typeModifier - 4;
            uint precision = (uint)((packed >> 16) & 0xFFFF);
            int scale = packed & 0x7FF;
            if ((scale & 0x400) != 0)
            {
                scale |= ~0x7FF;
            }
            return new PgDataType.PgNumeric(precision, scale);
        }
    }
}
