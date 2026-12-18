using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

internal sealed class PgSnapshotTypeResolver(PgConfig config, PgDbSnapshot snapshot)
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
