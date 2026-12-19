using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>Maps routine catalog metadata and parsed bodies to canonical functions and procedures.</summary>
public sealed class PgRoutineMapper(PgConfig config, PgDbSnapshot snapshot, PgObjectScope scope)
{
    private const char InMode = 'i';
    private const char OutMode = 'o';
    private const char InOutMode = 'b';
    private const char VariadicMode = 'v';
    private const char TableMode = 't';

    private readonly PgConfig _config = config;
    private readonly PgDbSnapshot _snapshot = snapshot;
    private readonly PgObjectScope _scope = scope;
    private readonly PgSnapshotTypeResolver _typeResolver = new(config, snapshot);
    private readonly ConstructionHelper _helper = new(config, snapshot.SchemasById);
    private readonly PgExpressionNormalizer _expressionNormalizer = new(config, new PgComponentNormalizer(config));

    public PgRoutineMappingResult Map()
    {
        var functions = new DatabaseObjectDict<PgStoredFunction>(_config.NameHandling);
        var procedures = new DatabaseObjectDict<PgStoredProcedure>(_config.NameHandling);
        List<PgRoutineMappingDiagnostic> diagnostics = [];

        foreach (RoutineEntity row in _scope.SelectManaged(
            _snapshot.RoutinesById.Values,
            PgSystemTableIds.Routine,
            routine => routine.RoutineId,
            routine => routine.SchemaId,
            routine => routine.Name))
        {
            ObjectIdentifier name = _helper.CreateObjectIdentifier(row.Name, row.SchemaId);
            if (row.RoutineKind is RoutineKind.Aggregate or RoutineKind.WindowFunction)
            {
                diagnostics.Add(new PgRoutineMappingDiagnostic(name,
                    row.RoutineKind == RoutineKind.Aggregate ? "aggregate" : "window function"));
                continue;
            }

            if (row.RoutineKind is not (RoutineKind.Function or RoutineKind.Procedure))
            {
                throw new InvalidOperationException(
                    $"Routine {name} has unsupported catalog kind '{row.RoutineKind}'.");
            }

            RoutineLanguageEntity languageRow = ConstructionHelper.GetRequired(
                _snapshot.RoutineLanguagesById, row.LanguageId, "routine language");
            Identifier language = _helper.CreateIdentifier(languageRow.Name);
            CreateFunction? functionDefinition = null;
            CreateProcedure? procedureDefinition = null;
            if (row.ParameterDefaultCount != 0 || string.IsNullOrWhiteSpace(row.BodySource))
            {
                (functionDefinition, procedureDefinition) = ParseDefinition(row);
            }

            SqlValueList<RoutineParameter.Postgres> parameters = MapParameters(
                row, functionDefinition?.Parameters ?? procedureDefinition?.Parameters, name);
            Statement body = MapBody(row, language, functionDefinition?.Body ?? procedureDefinition?.Body);
            if (row.RoutineKind == RoutineKind.Function)
            {
                FunctionReturn returnType = MapReturnType(row);
                var function = new PgStoredFunction(name, parameters, returnType, body)
                {
                    Owner = _helper.ResolveRole(row.OwnerId, _snapshot.RolesById),
                    Options = MapFunctionOptions(row, language),
                };
                functions.Add(function.Identity, function);
            }
            else
            {
                var procedure = new PgStoredProcedure(name, parameters, body)
                {
                    Owner = _helper.ResolveRole(row.OwnerId, _snapshot.RolesById),
                    Options = MapProcedureOptions(row, language),
                };
                procedures.Add(procedure.Identity, procedure);
            }
        }

        return new PgRoutineMappingResult(functions, procedures, diagnostics);
    }

    private (CreateFunction? Function, CreateProcedure? Procedure) ParseDefinition(RoutineEntity row)
    {
        if (!_snapshot.DeparsedObjectsByObject.TryGetValue((PgSystemTableIds.Routine, row.RoutineId), out DeparsedObjectEntity? deparsed))
        {
            throw new InvalidOperationException($"Routine {row.Name} has no deparsed definition.");
        }
        return _helper.ParseStatement(deparsed.Definition) switch
        {
            CreateFunction function when row.RoutineKind == RoutineKind.Function => (function, null),
            CreateProcedure procedure when row.RoutineKind == RoutineKind.Procedure => (null, procedure),
            Statement statement => throw new InvalidOperationException(
                $"Deparsed definition for routine {row.Name} parsed as {statement.GetType().Name}.")
        };
    }

    private SqlValueList<RoutineParameter.Postgres> MapParameters(RoutineEntity row,
        SqlValueList<StatementRoutineParameter>? declaredParameters, ObjectIdentifier routineName)
    {
        uint[] typeIds = row.AllParameterTypeIds ?? row.InputParameterTypeIds;
        char[] modes = row.ParameterModes ?? [.. Enumerable.Repeat(InMode, typeIds.Length)];
        if (modes.Length != typeIds.Length)
        {
            throw new InvalidOperationException($"Routine {routineName} has mismatched argument types and modes.");
        }

        int signatureParameterCount = modes.Count(mode => mode != TableMode);
        if (row.ParameterDefaultCount < 0 || (row.ParameterDefaultCount > 0 && declaredParameters == null))
        {
            throw new InvalidOperationException($"Routine {routineName} has defaults but no parsed declaration.");
        }
        if (declaredParameters != null && declaredParameters.Count != signatureParameterCount)
        {
            throw new InvalidOperationException($"Routine {routineName} has mismatched catalog and parsed parameter counts.");
        }

        SqlValueList<RoutineParameter.Postgres> parameters = [];
        int signatureIndex = 0;
        int parsedDefaultCount = 0;
        for (int index = 0; index < modes.Length; index++)
        {
            if (modes[index] == TableMode)
            {
                continue;
            }

            DataType dataType = _typeResolver.Resolve(typeIds[index]);
            Identifier? name = GetParameterName(row, index);
            RoutineParameterDirection direction = modes[index] switch
            {
                InMode => RoutineParameterDirection.In,
                OutMode => RoutineParameterDirection.Out,
                InOutMode => RoutineParameterDirection.InOut,
                VariadicMode => RoutineParameterDirection.Variadic,
                char mode => throw new InvalidOperationException(
                    $"Routine {routineName} has unsupported argument mode '{mode}'.")
            };
            Expression? defaultExpression = declaredParameters == null
                ? null
                : GetDefaultExpression(declaredParameters[signatureIndex].ParameterDefault);
            if (defaultExpression != null)
            {
                parsedDefaultCount++;
            }
            parameters.Add(new RoutineParameter.Postgres(name, dataType, direction, defaultExpression)
            {
                VariadicElementType = direction == RoutineParameterDirection.Variadic
                    ? GetVariadicElementType(dataType, routineName)
                    : null,
                NormalizedDefaultExpression = defaultExpression == null
                    ? null
                    : _expressionNormalizer.NormalizeRoutineDefault(defaultExpression, dataType)
            });
            signatureIndex++;
        }

        if (parsedDefaultCount != row.ParameterDefaultCount)
        {
            throw new InvalidOperationException(
                $"Routine {routineName} has {row.ParameterDefaultCount} catalog defaults but {parsedDefaultCount} parsed defaults.");
        }
        return parameters;
    }

    private Identifier? GetParameterName(RoutineEntity row, int index)
    {
        if (row.ParameterNames == null)
        {
            return null;
        }
        if (index >= row.ParameterNames.Length)
        {
            throw new InvalidOperationException($"Routine {row.Name} has fewer parameter names than parameter types.");
        }
        return string.IsNullOrEmpty(row.ParameterNames[index])
            ? null
            : _helper.CreateIdentifier(row.ParameterNames[index]);
    }

    private static Expression? GetDefaultExpression(ParameterDefault? parameterDefault)
    {
        return parameterDefault switch
        {
            ParameterDefault.ExpressionDefault expression => expression.Expression,
            ParameterDefault.ValueDefault value => new LiteralValue(value.Value),
            null => null
        };
    }

    private static DataType GetVariadicElementType(DataType dataType, ObjectIdentifier routineName)
    {
        return dataType switch
        {
            PgDataType.Array array => array.ElementType,
            PgDataType.PseudoType { Type.Kind: PgPseudoType.ValueKind.Any } => dataType,
            PgDataType.PseudoType { Type.Kind: PgPseudoType.ValueKind.AnyArray } => new PgDataType.PseudoType(PgPseudoType.AnyElement),
            PgDataType.PseudoType { Type.Kind: PgPseudoType.ValueKind.AnyCompatibleArray } => new PgDataType.PseudoType(PgPseudoType.AnyCompatible),
            _ => throw new InvalidOperationException($"Routine {routineName} has a non-array VARIADIC parameter.")
        };
    }

    private FunctionReturn MapReturnType(RoutineEntity row)
    {
        if (row.AllParameterTypeIds != null && row.ParameterModes?.Contains(TableMode) == true)
        {
            if (row.ParameterModes.Length != row.AllParameterTypeIds.Length)
            {
                throw new InvalidOperationException($"Routine {row.Name} has mismatched table return columns.");
            }
            var columns = new SqlValueList<FunctionReturn.TableColumn>();
            for (int index = 0; index < row.ParameterModes.Length; index++)
            {
                if (row.ParameterModes[index] != TableMode)
                {
                    continue;
                }
                Identifier columnName = GetParameterName(row, index)
                    ?? throw new InvalidOperationException($"Routine {row.Name} has an unnamed TABLE return column.");
                columns.Add(new FunctionReturn.TableColumn(columnName, _typeResolver.Resolve(row.AllParameterTypeIds[index])));
            }
            return new FunctionReturn.Table(columns);
        }

        DataType returnType = _typeResolver.Resolve(row.ReturnTypeId);
        FunctionReturn.Element element = returnType is PgDataType.PseudoType pseudo
            ? new FunctionReturn.PseudoType(pseudo.Type)
            : new FunctionReturn.DataTypeReturn(returnType);
        return row.ReturnsSet ? new FunctionReturn.SetOf(element) : element;
    }

    private Statement MapBody(RoutineEntity row, Identifier language, Statement? deparsedBody)
    {
        if (deparsedBody is not null and not RoutineBodyLiteral)
        {
            return deparsedBody;
        }

        if (string.Equals(language.Name, "sql", StringComparison.OrdinalIgnoreCase)
            || string.Equals(language.Name, "plpgsql", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(row.BodySource))
            {
                throw new InvalidOperationException($"SQL routine {row.Name} has no source body.");
            }
            return new PgRoutineBody.StatementBody(_helper.ParseRoutineBody(row.BodySource), language)
            {
                UseAsBeforeBody = true
            };
        }

        string source = Value.SingleQuotedString.FromDecoded(row.BodySource).ToSql();
        string rawDefinition = row.LibraryName == null
            ? source
            : $"{Value.SingleQuotedString.FromDecoded(row.LibraryName)}, {source}";
        return new PgRoutineBody.Literal(rawDefinition, language) { UseAsBeforeBody = true };
    }

    private PgRoutineOptions.Function MapFunctionOptions(RoutineEntity row, Identifier language)
    {
        PgRoutineVolatility volatility = row.Volatility switch
        {
            'i' => PgRoutineVolatility.Immutable,
            's' => PgRoutineVolatility.Stable,
            'v' => PgRoutineVolatility.Volatile,
            char value => throw new InvalidOperationException($"Routine {row.Name} has unsupported volatility '{value}'.")
        };
        PgRoutineParallel parallel = row.ParallelSafety switch
        {
            's' => PgRoutineParallel.Safe,
            'r' => PgRoutineParallel.Restricted,
            'u' => PgRoutineParallel.Unsafe,
            char value => throw new InvalidOperationException($"Routine {row.Name} has unsupported parallel mode '{value}'.")
        };
        return new PgRoutineOptions.Function(language, row.EstimatedCost, row.EstimatedRows)
        {
            Volatility = volatility,
            Strict = row.IsStrict,
            Leakproof = row.IsLeakproof,
            Parallel = parallel,
            Security = row.SecurityDefiner ? SecurityContext.Definer : SecurityContext.Invoker,
            Settings = MapSettings(row.Settings)
        };
    }

    private PgRoutineOptions.Procedure MapProcedureOptions(RoutineEntity row, Identifier language)
    {
        return new PgRoutineOptions.Procedure(language)
        {
            Security = row.SecurityDefiner ? SecurityContext.Definer : SecurityContext.Invoker,
            Settings = MapSettings(row.Settings)
        };
    }

    private SqlValueList<PgRoutineSetting> MapSettings(string[]? settings)
    {
        SqlValueList<PgRoutineSetting> result = [];
        foreach (string setting in settings ?? [])
        {
            int equals = setting.IndexOf('=');
            if (equals <= 0)
            {
                throw new InvalidOperationException($"Routine setting '{setting}' has no name/value separator.");
            }
            var name = new ObjectName([.. setting[..equals].Split('.').Select(_helper.CreateIdentifier)]);
            result.Add(new PgRoutineSetting.ToValues(name,
                [Value.SingleQuotedString.FromDecoded(setting[(equals + 1)..])]));
        }
        return result;
    }
}
