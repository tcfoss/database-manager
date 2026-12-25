using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgRoutineTypeResolver(
    PgConfig config,
    PgTypeResolutionManager typeResolver,
    DatabaseObjectDict<PgTable> tables,
    DatabaseObjectDict<PgCustomType> customTypes)
{
    private readonly PgConfig _config = config;
    private readonly PgTypeResolutionManager _typeResolver = typeResolver;
    private readonly DatabaseObjectDict<PgTable> _tables = tables;
    private readonly DatabaseObjectDict<PgCustomType> _customTypes = customTypes;

    public DataType Resolve(DataTypeReference reference, SchemaIdentifier activeSchema, SourceRef? sourceRef = null)
    {
        if (reference is DataTypeReference.PgTypeOf typeOf)
        {
            return ResolveTypeOf(typeOf, activeSchema, sourceRef);
        }

        DataTypeReference element = reference.GetBaseDataType();
        if (element is DataTypeReference.PgTypeOf anchoredElement)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, reference.ToSql(), anchoredElement.Name.Source ?? sourceRef);
        }
        return PgRoutineIdentityBuilder.NormalizeIdentityType(_typeResolver.Resolve(reference, activeSchema, sourceRef));
    }

    public DataType ResolveDeclarationType(DataTypeReference reference, SchemaIdentifier activeSchema,
        Func<ObjectName, DataType?> resolveLocalType, IReadOnlyDictionary<int, DataType> parameterTypes, SourceRef? sourceRef = null)
    {
        if (reference is DataTypeReference.Array array)
        {
            DataType elementType = ResolveDeclarationType(array.GetBaseDataType(), activeSchema, resolveLocalType, parameterTypes, sourceRef);
            return new PgDataType.Array(elementType);
        }
        if (reference is DataTypeReference.PgTypeOf typeOf)
        {
            DataType? localType = resolveLocalType(typeOf.Name);
            if (localType != null)
            {
                return localType;
            }
            if (typeOf.Name.Values.Count == 1)
            {
                throw new SqlSyntaxException.TypeOfVariableNotFound(typeOf.Name, typeOf.Name.Source ?? sourceRef);
            }
            return ResolveTypeOf(typeOf, activeSchema, sourceRef);
        }
        if (reference is DataTypeReference.PgRowTypeOf rowTypeOf)
        {
            return ResolveRowTypeOf(rowTypeOf, activeSchema, sourceRef);
        }
        if (reference is DataTypeReference.PgParameterTypeOf parameterTypeOf)
        {
            if (!parameterTypes.TryGetValue(parameterTypeOf.Parameter.Number, out DataType? dataType))
            {
                throw new SqlSyntaxException.TypeOfParameterNotFound(parameterTypeOf.Parameter,
                    parameterTypeOf.Parameter.Source ?? sourceRef);
            }
            return dataType;
        }
        return Resolve(reference, activeSchema, sourceRef);
    }

    private DataType ResolveTypeOf(DataTypeReference.PgTypeOf reference, SchemaIdentifier activeSchema, SourceRef? sourceRef)
    {
        sourceRef = reference.Name.Source ?? sourceRef;
        if (reference.Name.Values.Count is < 2 or > 4)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, reference.ToSql(), sourceRef);
        }

        var relationName = new ObjectName([.. reference.Name.Values[..^1]]);
        Handle columnHandle = Handle.Create(reference.Name.Values[^1], _config.NameHandling);
        foreach (ObjectHandle candidate in _config.GetCandidateHandles(relationName, activeSchema))
        {
            ObjectIdentifier relation;
            DataType? dataType;
            if (_tables.TryGetValue(candidate, out PgTable? table))
            {
                relation = table.Name;
                dataType = table.Columns.FirstOrDefault(column => Handle.Create(column.Name, _config.NameHandling) == columnHandle)?.DataType;
            }
            else if (_customTypes.TryGetValue(candidate with { NameScope = PgNameScopes.Type }, out PgCustomType? customType)
                && customType is PgCustomType.Composite composite)
            {
                relation = composite.Name;
                dataType = composite.Attributes.FirstOrDefault(field => Handle.Create(field.Name, _config.NameHandling) == columnHandle)?.DataType;
            }
            else
            {
                continue;
            }

            if (dataType == null)
            {
                throw new SqlSyntaxException.TypeOfColumnNotFound(reference.Name, relation, sourceRef);
            }
            return PgRoutineIdentityBuilder.NormalizeIdentityType(dataType);
        }
        throw new SqlSyntaxException.TypeOfRelationNotFound(reference.Name, sourceRef: sourceRef);
    }

    private PgDataType.Custom ResolveRowTypeOf(DataTypeReference.PgRowTypeOf reference, SchemaIdentifier activeSchema, SourceRef? sourceRef)
    {
        sourceRef = reference.Name.Source ?? sourceRef;
        if (reference.Name.Values.Count is < 1 or > 3)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, reference.ToSql(), sourceRef);
        }
        foreach (ObjectHandle candidate in _config.GetCandidateHandles(reference.Name, activeSchema))
        {
            if (_tables.TryGetValue(candidate, out PgTable? table))
            {
                return new PgDataType.Custom(table.Name);
            }
        }
        throw new SqlSyntaxException.TypeOfRelationNotFound(reference.Name, "ROWTYPE", sourceRef);
    }
}
