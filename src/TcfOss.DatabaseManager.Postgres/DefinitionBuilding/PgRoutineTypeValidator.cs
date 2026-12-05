using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.BuiltIn;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public static class PgRoutineTypeValidator
{
    private static readonly PgPseudoType[] s_simpleFamily =
    [
        PgPseudoType.AnyElement, PgPseudoType.AnyArray, PgPseudoType.AnyNonArray,
        PgPseudoType.AnyEnum, PgPseudoType.AnyRange, PgPseudoType.AnyMultiRange
    ];
    private static readonly PgPseudoType[] s_commonFamily =
    [
        PgPseudoType.AnyCompatible, PgPseudoType.AnyCompatibleArray, PgPseudoType.AnyCompatibleNonArray,
        PgPseudoType.AnyCompatibleRange, PgPseudoType.AnyCompatibleMultiRange
    ];
    private static readonly PgPseudoType[] s_simpleRanges = [PgPseudoType.AnyRange, PgPseudoType.AnyMultiRange];
    private static readonly PgPseudoType[] s_commonRanges = [PgPseudoType.AnyCompatibleRange, PgPseudoType.AnyCompatibleMultiRange];
    private static readonly PgPseudoType[] s_internal = [PgPseudoType.Internal];

    public static void Validate(IReadOnlyList<RoutineParameter.Postgres> parameters, FunctionReturn? returnType,
        ObjectIdentifier routine, SourceRef source)
    {
        HashSet<PgPseudoType> inputs = [];
        foreach (RoutineParameter.Postgres parameter in parameters)
        {
            if (parameter.Direction != RoutineParameterDirection.Out && parameter.DataType is PgDataType.PseudoType pseudo)
            {
                inputs.Add(pseudo.Type);
            }
        }
        foreach (RoutineParameter.Postgres parameter in parameters)
        {
            if (parameter.Direction == RoutineParameterDirection.Out || parameter.Direction == RoutineParameterDirection.InOut)
            {
                ValidateResultType(parameter.DataType);
            }
        }
        if (returnType != null)
        {
            ValidateReturn(returnType);
        }

        void ValidatePseudoType(PgPseudoType type)
        {
            PgPseudoType[] requiredInputs = GetRequiredInputTypes(type);
            if (requiredInputs.Length != 0 && !requiredInputs.Any(inputs.Contains))
            {
                throw new SqlSyntaxException.RoutineResultTypeRequiresInput(routine, type, requiredInputs, source);
            }
        }

        void ValidateResultType(DataType type)
        {
            if (type is PgDataType.PseudoType pseudo)
            {
                ValidatePseudoType(pseudo.Type);
            }
        }

        void ValidateReturn(FunctionReturn result)
        {
            switch (result)
            {
                case FunctionReturn.PseudoType pseudo:
                    ValidatePseudoType(pseudo.Type);
                    break;
                case FunctionReturn.DataTypeReturn dataType:
                    ValidateResultType(dataType.DataType);
                    break;
                case FunctionReturn.SetOf set:
                    ValidateReturn(set.ReturnType);
                    break;
                case FunctionReturn.Table table:
                    foreach (FunctionReturn.TableColumn column in table.Columns)
                    {
                        ValidateResultType(column.DataType);
                    }
                    break;
                default:
                    throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"function return shape {result.GetType().Name}", source);
            }
        }
    }

    private static PgPseudoType[] GetRequiredInputTypes(PgPseudoType type)
    {
        return type.Kind switch
        {
            PgPseudoType.ValueKind.AnyRange or PgPseudoType.ValueKind.AnyMultiRange => s_simpleRanges,
            PgPseudoType.ValueKind.AnyCompatibleRange or PgPseudoType.ValueKind.AnyCompatibleMultiRange => s_commonRanges,
            PgPseudoType.ValueKind.AnyElement or PgPseudoType.ValueKind.AnyArray
                or PgPseudoType.ValueKind.AnyNonArray or PgPseudoType.ValueKind.AnyEnum => s_simpleFamily,
            PgPseudoType.ValueKind.AnyCompatible or PgPseudoType.ValueKind.AnyCompatibleArray
                or PgPseudoType.ValueKind.AnyCompatibleNonArray => s_commonFamily,
            PgPseudoType.ValueKind.Internal => s_internal,
            _ => []
        };
    }
}
