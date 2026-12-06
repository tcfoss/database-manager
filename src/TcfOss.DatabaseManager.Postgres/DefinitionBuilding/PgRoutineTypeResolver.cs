using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgRoutineTypeResolver(
    PgConfig config,
    PgTypeResolutionManager types,
    DatabaseObjectDict<PgTable> tables,
    DatabaseObjectDict<PgCustomType> customTypes)
{
    private readonly PgConfig _config = config;
    private readonly PgTypeResolutionManager _types = types;
    private readonly DatabaseObjectDict<PgTable> _tables = tables;
    private readonly DatabaseObjectDict<PgCustomType> _customTypes = customTypes;

    public DataType Resolve(DataTypeReference reference, SchemaIdentifier activeSchema, SourceRef? sourceRef = null)
    {
        if (reference is DataTypeReference.PgTypeOf typeOf)
        {
            return ResolveTypeOf(typeOf, activeSchema, sourceRef);
        }

        DataTypeReference element = reference.GetBaseDataType();
        if (element is DataTypeReference.PgTypeOf)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", reference.ToSql(), sourceRef);
        }
        return _types.Resolve(reference, activeSchema, sourceRef);
    }

    private DataType ResolveTypeOf(DataTypeReference.PgTypeOf reference, SchemaIdentifier activeSchema, SourceRef? sourceRef)
    {
        SourceRef? location = reference.Name.Source;
        if (location != null && sourceRef != null)
        {
            location = location.Value with { SourceId = sourceRef.Value.SourceId };
        }
        sourceRef = location ?? sourceRef;
        if (reference.Name.Values.Count is < 2 or > 4)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", reference.ToSql(), sourceRef);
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
            return NormalizeIdentityType(dataType);
        }
        throw new SqlSyntaxException.TypeOfRelationNotFound(reference.Name, sourceRef);
    }

    public static DataType NormalizeIdentityType(DataType dataType)
    {
        return dataType switch
        {
            PgDataType.PgSmallSerial => new PgDataType.PgSmallInt(),
            PgDataType.PgSerial => new DataType.Int(),
            PgDataType.PgBigSerial => new DataType.BigInt(),
            PgDataType.PgNumeric => new PgDataType.PgNumeric(),
            PgDataType.PgChar or PgDataType.PgBpchar => new PgDataType.PgBpchar(),
            PgDataType.PgVarchar => new PgDataType.PgVarchar(),
            PgDataType.PgBit => new PgDataType.PgBit(),
            PgDataType.PgVarbit => new PgDataType.PgVarbit(),
            PgDataType.PgTime time => new PgDataType.PgTime(null, time.WithTimeZone ?? false),
            PgDataType.PgTimestamp timestamp => new PgDataType.PgTimestamp(null, timestamp.WithTimeZone ?? false),
            PgDataType.PgInterval => new PgDataType.PgInterval(),
            PgDataType.Array array => new PgDataType.Array(NormalizeIdentityType(array.GetBaseDataType())),
            _ => dataType
        };
    }
}
