using System.Diagnostics.CodeAnalysis;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public static class ResolutionExtensions
{
    public static IEnumerable<ObjectHandle> GetCandidateHandles(this PgConfig config, ObjectName name, SchemaIdentifier activeSchema, string? nameScope = null)
    {
        foreach (SchemaIdentifier schema in config.GetCandidateSchemas(name, activeSchema))
        {
            yield return ObjectHandle.Create(name, schema, config.NameHandling, nameScope);
        }
    }

    public static IEnumerable<SchemaIdentifier> GetCandidateSchemas(this PgConfig config, ObjectName name, SchemaIdentifier activeSchema)
    {
        if (name.Values.Count > 1)
        {
            yield return SchemaIdentifier.FromObjectName(new ObjectName([.. name.Values[..^1]]), activeSchema.Catalog, null);
            yield break;
        }

        foreach (Identifier schema in config.SearchPath)
        {
            yield return new SchemaIdentifier(schema.Name, activeSchema.Catalog, schema.QuoteStyle);
        }
    }

    public static bool TryGetBuiltInType(this PgConfig config, ObjectHandle handle, [NotNullWhen(true)] out DataType? dataType)
    {
        dataType = null;
        return handle.Catalog == config.CatalogName
            && handle.Schema == "pg_catalog"
            && PgBuiltInTypes.ByCatalogName.TryGetValue(handle.Name, out dataType);
    }

    public static DataType GetBaseDataType(this DataType dataType)
    {
        while (dataType is PgDataType.Array array)
        {
            dataType = array.ElementType;
        }
        return dataType;
    }
}
