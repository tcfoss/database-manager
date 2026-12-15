using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Core.Statements.PgDeclarations;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

internal sealed class PgRoutineDeclarationTypeBinder(
    PgConfig config,
    PgRoutineTypeResolver resolver,
    ObjectIdentifier routine,
    SqlValueList<RoutineParameter.Postgres> parameters,
    FunctionReturn? returnType,
    SourceRef sourceRef)
{
    private readonly PgConfig _config = config;
    private readonly PgRoutineTypeResolver _resolver = resolver;
    private readonly ObjectIdentifier _routine = routine;
    private readonly SourceRef _sourceRef = sourceRef;
    private readonly List<LocalScope> _scopes = [new(routine.ToSimpleIdentifier())];
    private readonly Dictionary<int, DataType> _parameterTypes = CreateParameterTypes(parameters, returnType);

    public static Statement Bind(Statement body, PgConfig config, PgRoutineTypeResolver resolver,
        ObjectIdentifier routine, SqlValueList<RoutineParameter.Postgres> parameters, FunctionReturn? returnType, SourceRef sourceRef)
    {
        var binder = new PgRoutineDeclarationTypeBinder(config, resolver, routine, parameters, returnType, sourceRef);
        binder.AddRoutineParameters(parameters);
        return binder.BindBody(body);
    }

    private Statement BindBody(Statement body)
    {
        return body switch
        {
            PgRoutineBody.StatementBody statementBody => statementBody with { Body = BindStatement(statementBody.Body) },
            RoutineBodyLiteral or PgRoutineBody.Literal => body,
            _ => BindStatement(body)
        };
    }

    private Statement BindStatement(Statement statement, Identifier? label = null)
    {
        return statement switch
        {
            LabeledStatement.Pg labeled => labeled with { SubStatement = BindStatement(labeled.SubStatement, labeled.Label) },
            BeginEnd block => BindBlock(block, label),
            Loop loop => BindLoop(loop, label),
            PgFor loop => BindFor(loop, label),
            PgForeach loop => BindForeach(loop, label),
            While.Pg loop => BindWhile(loop, label),
            If.My conditional => BindIf(conditional),
            If.ElseIf conditional => conditional with { Statements = BindStatements(conditional.Statements) },
            SimpleCase simpleCase => BindSimpleCase(simpleCase),
            SearchedCase searchedCase => BindSearchedCase(searchedCase),
            _ => statement
        };
    }

    private BeginEnd BindBlock(BeginEnd block, Identifier? label)
    {
        _scopes.Add(new LocalScope(label));
        try
        {
            PgBlockOptions? options = block.PgOptions;
            if (options?.Declarations != null)
            {
                options = options with { Declarations = BindDeclarations(options.Declarations) };
            }
            if (options?.Handlers != null)
            {
                options = options with
                {
                    Handlers = [.. options.Handlers.Select(handler => handler with { Statements = BindStatements(handler.Statements) })]
                };
            }
            return block with
            {
                Statements = BindStatements(block.Statements),
                PgOptions = options
            };
        }
        finally
        {
            _scopes.RemoveAt(_scopes.Count - 1);
        }
    }

    private SqlValueList<Statement> BindDeclarations(SqlValueList<Statement> declarations)
    {
        return
        [
            .. declarations.Select(declaration => declaration switch
            {
                SubVariableDeclaration variable => BindVariable(variable),
                SubCursorDeclaration cursor => BindCursor(cursor),
                _ => declaration
            })
        ];
    }

    private SubVariableDeclaration BindVariable(SubVariableDeclaration variable)
    {
        DataType dataType = ResolveType(variable.DataType);
        AddLocal(name: variable.Name, dataType);
        return variable with { PgResolvedDataType = dataType };
    }

    private SubCursorDeclaration BindCursor(SubCursorDeclaration cursor)
    {
        SqlValueList<PgCursorParameter>? parameters = cursor.Parameters?.Map(parameter =>
        {
            DataType dataType = ResolveType(parameter.DataType);
            return parameter with { PgResolvedDataType = dataType };
        });
        return cursor with { Parameters = parameters };
    }

    private DataType ResolveType(DataTypeReference reference)
    {
        return _resolver.ResolveDeclarationType(reference, _routine.Schema, ResolveLocalType, _parameterTypes, _sourceRef);
    }

    private DataType? ResolveLocalType(ObjectName name)
    {
        if (name.Values.Count == 1)
        {
            Handle identifier = Handle.Create(name.Values[0], _config.NameHandling);
            for (int i = _scopes.Count - 1; i >= 0; i--)
            {
                if (_scopes[i].Locals.TryGetValue(identifier, out DataType? type))
                {
                    return type;
                }
            }
        }
        else if (name.Values.Count == 2)
        {
            Handle label = Handle.Create(name.Values[0], _config.NameHandling);
            Handle identifier = Handle.Create(name.Values[1], _config.NameHandling);
            for (int i = _scopes.Count - 1; i >= 0; i--)
            {
                LocalScope scope = _scopes[i];
                if (scope.Label != null && Handle.Create(scope.Label, _config.NameHandling) == label
                    && scope.Locals.TryGetValue(identifier, out DataType? type))
                {
                    return type;
                }
            }
        }
        return null;
    }

    private void AddRoutineParameters(SqlValueList<RoutineParameter.Postgres> parameters)
    {
        for (int i = 0; i < parameters.Count; i++)
        {
            RoutineParameter.Postgres parameter = parameters[i];
            Identifier name = parameter.Name ?? new Identifier(FormattableString.Invariant($"${i + 1}"));
            AddLocal(name, parameter.DataType, _scopes[0]);
            if (parameter.Name != null)
            {
                AddLocal(new Identifier(FormattableString.Invariant($"${i + 1}")), parameter.DataType, _scopes[0]);
            }
        }
    }

    private void AddLocal(Identifier name, DataType dataType)
    {
        AddLocal(name, dataType, _scopes[^1]);
    }

    private void AddLocal(Identifier name, DataType dataType, LocalScope scope)
    {
        Handle handle = Handle.Create(name, _config.NameHandling);
        if (!scope.Locals.TryAdd(handle, dataType))
        {
            throw new SqlSyntaxException.DuplicateProceduralName(name, name.Source ?? _sourceRef);
        }
    }

    private SqlValueList<Statement> BindStatements(SqlValueList<Statement> statements)
    {
        return [.. statements.Select(statement => BindStatement(statement))];
    }

    private Loop BindLoop(Loop loop, Identifier? label)
    {
        return loop with { Statements = BindLoopStatements(loop.Statements, label) };
    }

    private PgFor BindFor(PgFor loop, Identifier? label)
    {
        var scope = new LocalScope(label);
        if (loop.Source is PgForSource.Range)
        {
            foreach (ObjectName target in loop.Targets)
            {
                if (target.Values.Count == 1)
                {
                    AddLocal(target.Values[0], new DataType.Int(), scope);
                }
            }
        }
        _scopes.Add(scope);
        try
        {
            return loop with { Statements = BindStatements(loop.Statements) };
        }
        finally
        {
            _scopes.RemoveAt(_scopes.Count - 1);
        }
    }

    private PgForeach BindForeach(PgForeach loop, Identifier? label)
    {
        return loop with { Statements = BindLoopStatements(loop.Statements, label) };
    }

    private While.Pg BindWhile(While.Pg loop, Identifier? label)
    {
        return loop with { Statements = BindLoopStatements(loop.Statements, label) };
    }

    private SqlValueList<Statement> BindLoopStatements(SqlValueList<Statement> statements, Identifier? label)
    {
        _scopes.Add(new LocalScope(label));
        try
        {
            return BindStatements(statements);
        }
        finally
        {
            _scopes.RemoveAt(_scopes.Count - 1);
        }
    }

    private If.My BindIf(If.My conditional)
    {
        return conditional with
        {
            Statements = BindStatements(conditional.Statements),
            ElseIfs = conditional.ElseIfs == null
                ? null
                : [.. conditional.ElseIfs.Select(item => item with { Statements = BindStatements(item.Statements) })],
            ElseStatements = conditional.ElseStatements == null ? null : BindStatements(conditional.ElseStatements)
        };
    }

    private SimpleCase BindSimpleCase(SimpleCase statement)
    {
        return statement with
        {
            Cases = BindCases(statement.Cases),
            ElseStatements = statement.ElseStatements == null ? null : BindStatements(statement.ElseStatements)
        };
    }

    private SearchedCase BindSearchedCase(SearchedCase statement)
    {
        return statement with
        {
            Cases = BindCases(statement.Cases),
            ElseStatements = statement.ElseStatements == null ? null : BindStatements(statement.ElseStatements)
        };
    }

    private SqlValueList<CaseItem> BindCases(SqlValueList<CaseItem> cases)
    {
        return cases.Map(item => item with { Statements = BindStatements(item.Statements) });
    }

    private static Dictionary<int, DataType> CreateParameterTypes(
        SqlValueList<RoutineParameter.Postgres> parameters, FunctionReturn? returnType)
    {
        Dictionary<int, DataType> types = [];
        for (int i = 0; i < parameters.Count; i++)
        {
            types.Add(i + 1, parameters[i].DataType);
        }
        DataType? polymorphicReturn = GetPolymorphicReturnType(returnType);
        if (polymorphicReturn != null
            && parameters.All(parameter => parameter.Direction != RoutineParameterDirection.Out
                && parameter.Direction != RoutineParameterDirection.InOut))
        {
            types.Add(0, polymorphicReturn);
        }
        return types;
    }

    private static DataType? GetPolymorphicReturnType(FunctionReturn? returnType)
    {
        FunctionReturn.Element? element = returnType switch
        {
            FunctionReturn.Element direct => direct,
            FunctionReturn.SetOf set => set.ReturnType,
            _ => null
        };
        DataType? returnDataType = element switch
        {
            FunctionReturn.DataTypeReturn dataType => dataType.DataType,
            FunctionReturn.PseudoType resultPseudo => new PgDataType.PseudoType(resultPseudo.Type),
            _ => null
        };
        DataType? baseType = returnDataType?.GetBaseDataType();
        return baseType is PgDataType.PseudoType basePseudo && IsPolymorphic(basePseudo.Type) ? returnDataType : null;
    }

    private static bool IsPolymorphic(PgPseudoType type)
    {
        return type.Kind is PgPseudoType.ValueKind.AnyElement or PgPseudoType.ValueKind.AnyArray
            or PgPseudoType.ValueKind.AnyNonArray or PgPseudoType.ValueKind.AnyEnum
            or PgPseudoType.ValueKind.AnyRange or PgPseudoType.ValueKind.AnyMultiRange
            or PgPseudoType.ValueKind.AnyCompatible or PgPseudoType.ValueKind.AnyCompatibleArray
            or PgPseudoType.ValueKind.AnyCompatibleNonArray or PgPseudoType.ValueKind.AnyCompatibleRange
            or PgPseudoType.ValueKind.AnyCompatibleMultiRange;
    }

    private sealed class LocalScope(Identifier? label)
    {
        public Identifier? Label { get; } = label;
        public Dictionary<Handle, DataType> Locals { get; } = [];
    }
}
