using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

/// <summary>
/// Builds identities from stored routine names and resolved parameter types.
/// </summary>
public static class PgRoutineIdentityBuilder
{
    public static ObjectHandle Create(ObjectIdentifier name, SqlValueList<RoutineParameter.Postgres> parameters)
    {
        return ObjectHandle.Create(name, NameHandling.None, parameters: GetSignature(parameters
            .Where(parameter => parameter.Direction != RoutineParameterDirection.Out)
            .Select(parameter => parameter.DataType)));
    }

    /// <summary>Creates a reference whose argument list selects the routine by its input types.</summary>
    public static PgRoutineReference CreateReference(ObjectIdentifier name, SqlValueList<RoutineParameter.Postgres> parameters,
        bool includeSchema, RoutineParameterDirection? mode)
    {
        return new PgRoutineReference(name.ToObjectName(includeSchema ? 2 : 1),
            GetInputTypes(parameters).Map<StatementRoutineParameter>(type => new StatementRoutineParameter.General(null, type, mode, null)));
    }

    public static ValueArray<string> GetSignature(IEnumerable<DataType> inputTypes)
    {
        return new ValueArray<string>(inputTypes.Select(type => GetTypeName(NormalizeIdentityType(type))));
    }

    public static SqlValueList<DataType> GetInputTypes(SqlValueList<RoutineParameter.Postgres> parameters)
    {
        return parameters.MapFiltered(
            parameter => parameter.Direction != RoutineParameterDirection.Out,
            parameter => NormalizeIdentityType(parameter.DataType));
    }

    public static DataType NormalizeIdentityType(DataType dataType)
    {
        return dataType switch
        {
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

    private static string GetTypeName(DataType type)
    {
        return type switch
        {
            PgDataType.Custom custom => ObjectIdentifier.FromStrings(custom.Name.Schema.Catalog.Name,
                custom.Name.Schema.Name, custom.Name.Name, QuoteStyle.Ansi).ToObjectName(3).ToSql(),
            PgDataType.Array array => GetTypeName(array.ElementType) + "[]",
            _ => type.ToSql()
        };
    }
}
