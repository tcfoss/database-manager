using System.Globalization;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgDefinitionBuilder(PgConfig config, SourceManager sourceManager, ILogger<PgDefinitionBuilder> logger)
    : DefinitionBuilder<PgDefinition, PgConfig>(config, sourceManager, logger, new PgComponentNormalizer(config))
{
    private readonly Dictionary<ObjectHandle, Declaration<CreateType>> _types = [];
    private readonly HashSet<ObjectHandle> _declaredShellTypes = [];
    private readonly Dictionary<ObjectHandle, Declaration<CreateDomain>> _domains = [];
    private readonly List<(Declaration<CreateFunction> Declaration, int Order)> _functions = [];
    private readonly List<(Declaration<CreateProcedure> Declaration, int Order)> _procedures = [];
    private int _nextRoutineOrder;
    private readonly Dictionary<ObjectHandle, PgTableBuilder> _tableBuilders = [];
    private readonly Dictionary<ObjectHandle, Declaration<CreateView>> _views = [];
    private readonly Dictionary<ObjectHandle, PreMaterializedView> _materializedViews = [];
    private readonly Dictionary<ObjectHandle, Declaration<CreateSequence>> _sequences = [];
    private readonly DatabaseObjectDict<Declaration<CreateCollation.Defined>> _collations = [];
    private readonly List<(CreateIndex Statement, SchemaIdentifier Schema, SourceRef Source)> _pendingIndexes = [];
    private readonly List<PendingTargetedDeclaration<StatementTableConstraint.PgUsingIndex>> _pendingIndexAdoptions = [];
    private readonly List<PendingDeclaration<AlterIndexAttachPartition>> _pendingIndexAttachments = [];
    private readonly PgDeclarativeAlterBuilder _declarativeAlters = new(config, new PgComponentNormalizer(config));
    private readonly List<PendingDeclaration<CreatePolicy>> _pendingPolicies = [];
    private readonly List<(CreateTrigger Statement, SchemaIdentifier Schema, SourceRef Source)> _pendingTriggers = [];
    private readonly List<(CommentOn Statement, SchemaIdentifier Schema, SourceRef Source)> _pendingComments = [];
    private readonly List<PendingDeclaration<AlterRoutine>> _pendingRoutineAlters = [];

    public override void ProcessStatements(IEnumerable<Statement> statements, SchemaIdentifier activeSchemaId, int sourceId)
    {
        foreach (Statement statement in statements)
        {
            if (statement is InertOnly)
            {
                continue;
            }
            if (statement.Meta.Start == null || statement.Meta.End == null)
            {
                throw new InvalidOperationException($"Statement is missing source position metadata: {statement.GetType().Name}");
            }
            var sourceRef = new SourceRef(sourceId, statement.Meta.Start.Value, statement.Meta.End.Value);
            switch (statement)
            {
                case CreateTable table:
                    ObjectNameAndHandle nameAndHandle = GetAndValidateName(table, activeSchemaId, sourceRef);
                    ObjectNameAndHandle rowType = GetAndValidateName(table, activeSchemaId, sourceRef, PgNameScopes.Type);
                    SourceManager.RegisterObject(rowType.Key, sourceRef);
                    var tableBuilder = new PgTableBuilder(nameAndHandle.Id, Config.NameHandling, ComponentNormalizer,
                        Config.AttributeDefaults, Config.ServerDefaults, new PgExpressionNormalizer(Config, ComponentNormalizer), RegisterRelationName, sourceRef);
                    tableBuilder.ApplyCreateTable(table);
                    _tableBuilders.Add(nameAndHandle.Key, tableBuilder);
                    SourceManager.RegisterObject(nameAndHandle.Key, sourceRef);
                    break;
                case CreateType type:
                    AddTypeDeclaration(type, activeSchemaId, sourceRef);
                    break;
                case CreateView view:
                    if (view.TemporaryLabel != null)
                    {
                        throw new DefinitionException.TempView(view.Name.ToString(), sourceRef);
                    }
                    AddDeclaration(view, activeSchemaId, sourceRef, _views);
                    RegisterViewRowType(view, activeSchemaId, sourceRef);
                    break;
                case CreateMaterializedView materializedView:
                    ObjectNameAndHandle materializedViewName = GetAndValidateName(materializedView, activeSchemaId, sourceRef);
                    _materializedViews.Add(materializedViewName.Key, new PreMaterializedView(materializedViewName.Id, materializedView, sourceRef));
                    SourceManager.RegisterObject(materializedViewName.Key, sourceRef);
                    RegisterViewRowType(materializedView, activeSchemaId, sourceRef);
                    break;
                case CreateDomain domain:
                    AddDeclaration(domain, activeSchemaId, sourceRef, _domains, PgNameScopes.Type);
                    break;
                case CreateSequence sequence:
                    if (sequence.TemporaryLabel != null)
                    {
                        throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, "temporary sequences in a definition", sourceRef);
                    }
                    AddDeclaration(sequence, activeSchemaId, sourceRef, _sequences);
                    break;
                case CreateCollation.Copy copy:
                    throw new DefinitionException.CollationCopy(GetName(copy, activeSchemaId, PgNameScopes.Collation).Id, copy.Source, sourceRef);
                case CreateCollation.Defined collation:
                    AddDeclaration(collation, activeSchemaId, sourceRef, _collations, PgNameScopes.Collation);
                    break;
                case CreateFunction function:
                    _functions.Add((new Declaration<CreateFunction>(GetName(function, activeSchemaId).Id, function, sourceRef), _nextRoutineOrder++));
                    break;
                case CreateProcedure procedure:
                    _procedures.Add((new Declaration<CreateProcedure>(GetName(procedure, activeSchemaId).Id, procedure, sourceRef), _nextRoutineOrder++));
                    break;
                case CreateIndex index:
                    if (index.PgOptions is { Concurrently: true })
                    {
                        throw new DefinitionException($"{index.GetType().Name} PostgreSQL index options", sourceRef);
                    }
                    if (index.Name == null)
                    {
                        throw new DefinitionException.TableConstraintNameRequired("INDEX", index.TableName.ToString(), sourceRef);
                    }
                    _pendingIndexes.Add((index, activeSchemaId, sourceRef));
                    break;
                case AlterIndexAttachPartition attach:
                    _pendingIndexAttachments.Add(new PendingDeclaration<AlterIndexAttachPartition>(activeSchemaId, attach, sourceRef));
                    break;
                case AlterTable alterTable:
                    _declarativeAlters.Add(alterTable, activeSchemaId, sourceRef, _pendingIndexAdoptions);
                    break;
                case AlterSequence or AlterMaterializedView or PgAlterObjectOwner:
                    _declarativeAlters.AddOwner(statement, activeSchemaId, sourceRef);
                    break;
                case CreatePolicy policy:
                    _pendingPolicies.Add(new(activeSchemaId, policy, sourceRef));
                    break;
                case CreateTrigger trigger:
                    _pendingTriggers.Add((trigger, activeSchemaId, sourceRef));
                    break;
                case CommentOn comment:
                    _pendingComments.Add((comment, activeSchemaId, sourceRef));
                    break;
                case AlterRoutine alter:
                    if (alter.Restrict || alter.Operations is not [PgAlterRoutineOperation.Relation { Value: PgAlterRelationOperation.OwnerTo }])
                    {
                        throw new DefinitionException.RoutineAlterRequiresOwnerTo(alter.Kind.ToString(), sourceRef);
                    }
                    _pendingRoutineAlters.Add(new PendingDeclaration<AlterRoutine>(activeSchemaId, alter, sourceRef));
                    break;
                default:
                    throw new DefinitionException($"{statement.GetType().Name} statement", sourceRef);
            }
        }
    }

    private void AddTypeDeclaration(CreateType statement, SchemaIdentifier activeSchemaId, SourceRef sourceRef)
    {
        ObjectHandle handle = ObjectHandle.Create(statement.Name, activeSchemaId, Config.NameHandling, PgNameScopes.Type);
        if (statement is CreateType.PgShell && !_declaredShellTypes.Add(handle))
        {
            throw new SqlSyntaxException.DuplicateObject(GetName(statement, activeSchemaId, PgNameScopes.Type).Id, sourceRef);
        }
        if (_types.TryGetValue(handle, out Declaration<CreateType>? existing))
        {
            if (statement is CreateType.PgShell && existing.Statement is CreateType.PgBase or CreateType.PgRange)
            {
                return;
            }
            if (statement is CreateType.PgBase or CreateType.PgRange && existing.Statement is CreateType.PgShell)
            {
                _types[handle] = new Declaration<CreateType>(existing.Name, statement, sourceRef);
                SourceManager.RegisterObject(handle, sourceRef);
                return;
            }
        }
        AddDeclaration(statement, activeSchemaId, sourceRef, _types, PgNameScopes.Type);
    }

    private void AddDeclaration<TStatement>(TStatement statement, SchemaIdentifier activeSchemaId, SourceRef sourceRef,
        Dictionary<ObjectHandle, Declaration<TStatement>> declarations, string? nameScope = null)
        where TStatement : Statement, ICreateStatement
    {
        ObjectNameAndHandle nameAndHandle = GetAndValidateName(statement, activeSchemaId, sourceRef, nameScope);
        declarations.Add(nameAndHandle.Key, new Declaration<TStatement>(nameAndHandle.Id, statement, sourceRef));
        SourceManager.RegisterObject(nameAndHandle.Key, sourceRef);
    }

    private void AddDeclaration<TStatement>(TStatement statement, SchemaIdentifier activeSchemaId, SourceRef sourceRef,
        DatabaseObjectDict<Declaration<TStatement>> declarations, string? nameScope = null)
        where TStatement : Statement, ICreateStatement
    {
        ObjectNameAndHandle nameAndHandle = GetAndValidateName(statement, activeSchemaId, sourceRef, nameScope);
        declarations.Add(nameAndHandle.Key, new Declaration<TStatement>(nameAndHandle.Id, statement, sourceRef));
        SourceManager.RegisterObject(nameAndHandle.Key, sourceRef);
    }

    private void RegisterViewRowType(ICreateStatement statement, SchemaIdentifier activeSchema, SourceRef source)
    {
        ObjectNameAndHandle rowType = GetAndValidateName(statement, activeSchema, source, PgNameScopes.Type);
        SourceManager.RegisterObject(rowType.Key, source);
    }

    protected ObjectNameAndHandle RegisterRelationName(Identifier name, SchemaIdentifier activeSchemaId, SourceRef sourceRef)
    {
        ObjectNameAndHandle nameAndHandle = GetAndValidateName(name, activeSchemaId, sourceRef);
        SourceManager.RegisterObject(nameAndHandle.Key, sourceRef);

        return nameAndHandle;
    }

    private PgTypeResolutionManager GetTypeResolutionManager()
    {
        return new PgTypeResolutionManager(
            Config,
            _tableBuilders.ToDictionary(
                tb => tb.Key with { NameScope = PgNameScopes.Type },
                tb => tb.Value.Name),
            _types,
            _domains,
            ComponentNormalizer,
            SourceManager
        );
    }

    private DatabaseObjectDict<PgCustomType> GetCustomTypes(PgTypeResolutionManager manager)
    {
        var types = new DatabaseObjectDict<PgCustomType>(Config.NameHandling);
        var builder = new PgTypeBuilder(Config, ComponentNormalizer, manager);
        foreach ((ObjectHandle handle, Declaration<CreateType> declaration) in _types)
        {
            types.Add(handle, builder.Build(declaration.Statement, manager.GetName(handle), declaration.SourceRef));
        }
        foreach ((ObjectHandle handle, Declaration<CreateDomain> declaration) in _domains)
        {
            types.Add(handle, builder.BuildDomain(declaration.Statement, manager.GetName(handle), declaration.SourceRef));
        }

        return types;
    }

    private PgRoutineOptions? NormalizeRoutineOptions(SqlValueList<PgStatementRoutineOption>? beforeBody,
        SqlValueList<PgStatementRoutineOption>? afterBody, Statement body, ObjectIdentifier routine, SourceRef sourceRef,
        FunctionReturn? returnType)
    {
        PgStatementRoutineOption[] statements = [.. beforeBody ?? [], .. afterBody ?? []];
        if (statements.Length == 0 && body is not (BeginAtomic or Return))
        {
            return null;
        }
        var language = new Identifier("sql", QuoteStyle.None);
        SecurityContext security = returnType == null
            ? Config.AttributeDefaults.ProcedureSecurityContext
            : Config.AttributeDefaults.FunctionSecurityContext;
        SqlValueList<PgRoutineSetting> settings = [];
        PgRoutineVolatility volatility = Config.AttributeDefaults.PgFunctionVolatility;
        bool strict = Config.AttributeDefaults.PgFunctionStrict;
        bool leakproof = false;
        PgRoutineParallel parallel = Config.AttributeDefaults.PgFunctionParallel;
        float? cost = null;
        float? rows = null;
        foreach (PgStatementRoutineOption statement in statements)
        {
            switch (statement)
            {
                case PgStatementRoutineOption.Language languageOption:
                    language = languageOption.Name;
                    break;
                case PgStatementRoutineOption.Security securityOption:
                    security = securityOption.Context;
                    break;
                case PgStatementRoutineOption.RoutineSetting setting:
                    PgRoutineSetting canonicalSetting = setting.Setting switch
                    {
                        PgRoutineSetting.ToValues values => values with { Values = [.. values.Values], Op = SettingAssignmentOperator.To },
                        PgRoutineSetting.FromCurrent current => throw new DefinitionException.RoutineSettingFromCurrent(routine, current.Name, sourceRef),
                        _ => throw new DefensiveGuardException("routine setting type", setting.Setting.GetType())
                    };
                    settings.Add(canonicalSetting);
                    break;
                default:
                    if (returnType == null)
                    {
                        throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"procedure option {statement.UniqueName}", sourceRef);
                    }
                    switch (statement)
                    {
                        case PgStatementRoutineOption.Volatility volatilityOption:
                            volatility = volatilityOption.Mode;
                            break;
                        case PgStatementRoutineOption.NullHandling nullHandling:
                            strict = nullHandling.Mode != PgRoutineNullHandling.CalledOnNullInput;
                            break;
                        case PgStatementRoutineOption.Leakproof:
                            leakproof = true;
                            break;
                        case PgStatementRoutineOption.Parallel parallelOption:
                            parallel = parallelOption.Mode;
                            break;
                        case PgStatementRoutineOption.Cost costOption:
                            cost = NormalizeRoutineEstimate(costOption.Value, costOption.UniqueName, sourceRef);
                            break;
                        case PgStatementRoutineOption.Rows rowsOption:
                            rows = NormalizeRoutineEstimate(rowsOption.Value, rowsOption.UniqueName, sourceRef);
                            break;
                        default:
                            throw new DefensiveGuardException("routine option type", statement.GetType());
                    }
                    break;
            }
        }
        language = ComponentNormalizer.NormalizeSingleIdentifier(language);
        if (returnType == null)
        {
            return new PgRoutineOptions.Procedure(language) { Security = security, Settings = settings };
        }
        bool returnsSet = returnType is FunctionReturn.SetOf or FunctionReturn.Table;
        if (rows.HasValue && !returnsSet)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, "ROWS on a function that does not return a set", sourceRef);
        }
        return new PgRoutineOptions.Function(language,
            cost ?? (language.Name is "c" or "internal" ? Config.AttributeDefaults.PgNativeFunctionCost : Config.AttributeDefaults.PgFunctionCost),
            rows ?? (returnsSet ? Config.AttributeDefaults.PgFunctionRows : 0))
        {
            Security = security,
            Settings = settings,
            Volatility = volatility,
            Strict = strict,
            Leakproof = leakproof,
            Parallel = parallel
        };
    }

    private static float NormalizeRoutineEstimate(Value.Number number, string option, SourceRef sourceRef)
    {
        if (!float.TryParse(number.DecimalText, NumberStyles.Float, CultureInfo.InvariantCulture, out float estimate)
            || !float.IsFinite(estimate) || estimate <= 0)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"{option} {number.Value}", sourceRef);
        }
        return estimate;
    }

    private FunctionReturn ResolveFunctionReturn(StatementFunctionReturn? returnType, SqlValueList<RoutineParameter.Postgres> parameters,
        ObjectIdentifier routine, PgRoutineTypeResolver manager, SourceRef sourceRef)
    {
        RoutineParameter.Postgres[] outputParameters = [.. parameters.Where(parameter => parameter.Direction == RoutineParameterDirection.Out || parameter.Direction == RoutineParameterDirection.InOut)];

        if (returnType == null)
        {
            return outputParameters.Length switch
            {
                1 => ToFunctionReturnElement(outputParameters[0].DataType),
                > 1 => new FunctionReturn.PseudoType(PgPseudoType.Record),
                _ => throw new SqlSyntaxException.UnsupportedDialect(SqlDialect.Postgres, "a function without RETURNS or output parameters", sourceRef)
            };
        }

        FunctionReturn resolved = ResolveFunctionReturnShape(returnType, routine, manager, sourceRef);
        if (outputParameters.Length == 0)
        {
            return resolved;
        }
        if (returnType is StatementFunctionReturn.Table)
        {
            throw new SqlSyntaxException.UnsupportedDialect(SqlDialect.Postgres, "RETURNS TABLE with OUT or INOUT parameters", sourceRef);
        }

        FunctionReturn outputType = resolved is FunctionReturn.SetOf set ? set.ReturnType : resolved;
        bool matchesOutput = outputParameters.Length == 1
            ? outputType == ToFunctionReturnElement(outputParameters[0].DataType)
            : outputType is FunctionReturn.PseudoType { Type: var type } && type == PgPseudoType.Record;
        if (!matchesOutput)
        {
            throw new SqlSyntaxException.UnsupportedDialect(SqlDialect.Postgres, "a RETURNS clause that conflicts with OUT or INOUT parameters", sourceRef);
        }
        return resolved;
    }

    private static FunctionReturn.Element ToFunctionReturnElement(DataType dataType)
    {
        return dataType is PgDataType.PseudoType pseudoType
            ? new FunctionReturn.PseudoType(pseudoType.Type)
            : new FunctionReturn.DataTypeReturn(dataType);
    }

    private FunctionReturn ResolveFunctionReturnShape(StatementFunctionReturn returnType, ObjectIdentifier routine,
        PgRoutineTypeResolver manager, SourceRef sourceRef)
    {
        return returnType switch
        {
            StatementFunctionReturn.DataTypeReturn scalar => ToFunctionReturnElement(manager.Resolve(scalar.DataType, routine.Schema, sourceRef)),
            StatementFunctionReturn.SetOf set => new FunctionReturn.SetOf((FunctionReturn.Element)ResolveFunctionReturnShape(set.ReturnType, routine, manager, sourceRef)),
            StatementFunctionReturn.Table table => ResolveTableReturn(table)
        };

        FunctionReturn.Table ResolveTableReturn(StatementFunctionReturn.Table table)
        {
            var names = new HashSet<Handle>();
            var columns = new SqlValueList<FunctionReturn.TableColumn>();
            foreach (StatementFunctionReturn.TableColumn column in table.Columns)
            {
                if (!names.Add(Handle.Create(column.Name, Config.NameHandling)))
                {
                    SourceRef location = column.Name.Source ?? sourceRef;
                    throw new SqlSyntaxException.SpecifiedMoreThanOnce("return column " + column.Name.Name, "function", routine, location);
                }
                columns.Add(new FunctionReturn.TableColumn(ComponentNormalizer.NormalizeSingleIdentifier(column.Name),
                    manager.Resolve(column.DataType, routine.Schema, sourceRef)));
            }
            return new FunctionReturn.Table(columns);
        }
    }

    public override PgDefinition ToDefinition()
    {
        PgTypeResolutionManager manager = GetTypeResolutionManager();

        DatabaseObjectDict<PgCustomType> declaredTypes = GetCustomTypes(manager);

        var typeDefaultResolver = new PgTypeDefaultsResolver(Config, manager, declaredTypes, ComponentNormalizer, SourceManager);
        ApplyIndexes();
        ApplyIndexAdoptions();
        DatabaseObjectDict<PgTable> tables = new PgPartitionResolver(Config, _tableBuilders, manager,
            typeDefaultResolver, ComponentNormalizer, SourceManager, _pendingIndexAttachments).Resolve();
        ValidateBackingSequenceNames(tables);
        var sequenceBuilder = new PgSequenceBuilder(Config, ComponentNormalizer, tables, SourceManager);
        var sequences = new DatabaseObjectDict<PgSequence>(Config.NameHandling);
        foreach ((ObjectHandle handle, Declaration<CreateSequence> declaration) in _sequences)
        {
            sequences.Add(handle, sequenceBuilder.Build(declaration));
        }
        sequenceBuilder.BindDefaults(sequences);
        DatabaseObjectDict<PgCollation> collations = _collations.Map(PgCollationBuilder.Build);
        manager.ValidateDependencies(new PgDefinition { Tables = tables, CustomTypes = declaredTypes }, SourceManager);
        DatabaseObjectDict<PgCustomType> types = typeDefaultResolver.FinalizeTypes();
        var routineTypeResolver = new PgRoutineTypeResolver(Config, manager, tables, types);
        (DatabaseObjectDict<PgView> views, DatabaseObjectDict<PgMaterializedView> materializedViews) = GetViews(tables);
        IEnumerable<PseudoTable> routineRelations = tables.Values.Select(table => table.ToPseudoTable())
            .Concat(views.Values.Select(view => view.ToPseudoTable()))
            .Concat(materializedViews.Values.Select(view => view.ToPseudoTable()));
        (DatabaseObjectDict<PgStoredFunction> functions, DatabaseObjectDict<PgStoredProcedure> procedures) =
            GetRoutines(routineTypeResolver, routineRelations);
        new PgTypeSupportFunctionBinder(Config, typeDefaultResolver, SourceManager, functions, procedures).Bind(types);
        new PgTableFinalizer(Config, typeDefaultResolver, functions, procedures, types,
            new PgExpressionNormalizer(Config, ComponentNormalizer)).FinalizeTables(tables);

        var definition = new PgDefinition
        {
            Tables = tables,
            Views = views,
            MaterializedViews = materializedViews,
            Sequences = sequences,
            Collations = collations,
            CustomTypes = types,
            TypeIdentities = new DatabaseObjectDict<PgTypeIdentity>(manager.TypeIdentities, Config.NameHandling),
            Functions = functions,
            Procedures = procedures,
            Triggers = GetTriggers(tables, functions, views)
        };

        var routineReferenceResolver = new PgRoutineReferenceResolver(Config, definition, manager);
        ApplyPolicies(definition);
        _declarativeAlters.Apply(definition);
        ApplyRoutineOwners(definition, routineReferenceResolver);
        List<SourcedException> errors =
            new PgOwnerPolicy(Config, SourceManager, _declarativeAlters.SequenceOwnerSources).Apply(definition);
        ApplyComments(definition, routineReferenceResolver);
        errors.AddRange(ValidateDefinition(definition));
        if (errors.Count != 0)
        {
            throw new ValidationExceptionSet(errors);
        }

        return definition;
    }

    private (DatabaseObjectDict<PgView> Views, DatabaseObjectDict<PgMaterializedView> MaterializedViews) GetViews(
        DatabaseObjectDict<PgTable> tables)
    {
        if (_views.Count == 0 && _materializedViews.Count == 0)
        {
            return ([], []);
        }

        var builder = new PgViewBuilder(Config, ComponentNormalizer);
        var views = new Dictionary<ObjectHandle, (PgView View, Select Query, SourceRef Source)>();
        foreach ((ObjectHandle handle, Declaration<CreateView> declaration) in _views)
        {
            PgView view = builder.Prepare(declaration.Statement, declaration.Name, declaration.SourceRef, out Select query);
            views.Add(handle, (view, query, declaration.SourceRef));
        }
        var materializedViews = new Dictionary<ObjectHandle, (PgMaterializedView View, Select Query, SourceRef Source)>();
        foreach ((ObjectHandle handle, PreMaterializedView declaration) in _materializedViews)
        {
            PgMaterializedView view = builder.Prepare(declaration.Statement, declaration.Name, declaration.SourceRef, out Select query);
            materializedViews.Add(handle, (view, query, declaration.SourceRef));
        }

        List<PseudoTable> tableSources = [.. tables.Values.Select(table => table.ToPseudoTable())];
        (ObjectHandle Key, PseudoTable Source)[] viewSources =
        [
            .. views.Select(entry => (entry.Key, Source: entry.Value.View.ToPseudoTable())),
            .. materializedViews.Select(entry => (entry.Key, Source: entry.Value.View.ToPseudoTable())),
        ];
        var result = new DatabaseObjectDict<PgView>(Config.NameHandling);
        foreach ((ObjectHandle handle, (PgView view, Select query, SourceRef source)) in views)
        {
            result.Add(handle, builder.Normalize(view, query, GetSources(handle), source));
        }
        var materializedResult = new DatabaseObjectDict<PgMaterializedView>(Config.NameHandling);
        foreach ((ObjectHandle handle, (PgMaterializedView view, Select query, SourceRef source)) in materializedViews)
        {
            PgMaterializedView normalized = builder.Normalize(view, query, GetSources(handle), source);
            List<(PgIndex Index, SourceRef Source)> declarations = _materializedViews[handle].Indexes;
            if (declarations.Count > 0)
            {
                var indexes = new DatabaseComponentDict<PgIndex>(Config.NameHandling);
                HashSet<string> columnNames = [.. normalized.OutputColumns.Select(column => column.Name)];
                foreach ((PgIndex index, SourceRef indexSource) in declarations)
                {
                    PgTableBuildingHelper.ValidateIndexColumnReferences(index.Definition.Columns, index.Definition.IncludedColumns, index.Name,
                        normalized.Name, columnNames, indexSource);
                    PgTableBuildingHelper.ValidateIndexExpressions(index.Definition.Columns, index.Definition.Predicate, columnNames,
                        Config.NameHandling, indexSource);
                    indexes.Add(index.Name, index);
                }
                normalized = normalized with { Indexes = indexes };
            }
            materializedResult.Add(handle, normalized);
        }
        return (result, materializedResult);

        IEnumerable<PseudoTable> GetSources(ObjectHandle handle)
        {
            return tableSources.Concat(viewSources.Where(entry => entry.Key != handle).Select(entry => entry.Source));
        }
    }

    private (DatabaseObjectDict<PgStoredFunction> Functions, DatabaseObjectDict<PgStoredProcedure> Procedures) GetRoutines(
        PgRoutineTypeResolver resolver, IEnumerable<PseudoTable> relations)
    {
        var functions = new DatabaseObjectDict<PgStoredFunction>(Config.NameHandling);
        var procedures = new DatabaseObjectDict<PgStoredProcedure>(Config.NameHandling);
        var registered = new Dictionary<ObjectHandle, (int Order, SourceRef Source)>();
        string[] searchPath = [.. Config.SearchPath.Select(schema => schema.Name)];

        foreach ((Declaration<CreateFunction> declaration, int order) in _functions)
        {
            PgStoredFunction builtFunction = BuildFunction(declaration.Statement, declaration.Name, resolver,
                relations, searchPath, declaration.SourceRef);
            ObjectHandle functionHandle = builtFunction.Identity;
            RegisterRoutine(functionHandle, order, declaration.SourceRef);
            functions.Add(functionHandle, builtFunction);
        }
        foreach ((Declaration<CreateProcedure> declaration, int order) in _procedures)
        {
            PgStoredProcedure builtProcedure = BuildProcedure(declaration.Statement, declaration.Name, resolver,
                relations, searchPath, declaration.SourceRef);
            ObjectHandle procedureHandle = builtProcedure.Identity;
            RegisterRoutine(procedureHandle, order, declaration.SourceRef);
            procedures.Add(procedureHandle, builtProcedure);
        }
        return (functions, procedures);

        void RegisterRoutine(ObjectHandle handle, int order, SourceRef source)
        {
            if (!registered.TryAdd(handle, (order, source)))
            {
                (int Order, SourceRef Source) = registered[handle];
                throw new SqlSyntaxException.DuplicateObject(handle.ToString(), order > Order ? source : Source);
            }
            SourceManager.RegisterObject(handle, source);
        }
    }

    private PgStoredFunction BuildFunction(CreateFunction statement, ObjectIdentifier name,
        PgRoutineTypeResolver resolver, IEnumerable<PseudoTable> relations, IReadOnlyList<string> searchPath, SourceRef sourceRef)
    {
        SqlValueList<RoutineParameter.Postgres> parameters = ResolveParameters(statement.Parameters, name, resolver,
            Config.AttributeDefaults.FunctionParameterDirection, isProcedure: false, sourceRef: sourceRef);
        FunctionReturn returnType = ResolveFunctionReturn(statement.ReturnType, parameters, name, resolver, sourceRef);
        PgRoutineTypeValidator.Validate(parameters, returnType, name, sourceRef);
        Statement body = PgRoutineDeclarationTypeBinder.Bind(statement.Body, Config, resolver, name, parameters, returnType, sourceRef);
        Statement? normalizedBody = NormalizeRoutineBody(body, name, parameters, relations, searchPath, sourceRef);

        return new PgStoredFunction(name, parameters, returnType, body)
        {
            Options = (PgRoutineOptions.Function?)NormalizeRoutineOptions(statement.PgOptionsBeforeBody,
                statement.PgOptionsAfterBody, statement.Body, name, sourceRef, returnType),
            NormalizedBody = normalizedBody,
            RawBodyText = SourceManager.GetText(sourceRef,
                statement.RoutineTailMeta.Start != null ? statement.RoutineTailMeta : statement.Body.Meta)
        };
    }

    private PgStoredProcedure BuildProcedure(CreateProcedure statement, ObjectIdentifier name,
        PgRoutineTypeResolver resolver, IEnumerable<PseudoTable> relations, IReadOnlyList<string> searchPath, SourceRef sourceRef)
    {
        SqlValueList<RoutineParameter.Postgres> parameters = ResolveParameters(statement.Parameters, name, resolver,
            Config.AttributeDefaults.ProcedureParameterDirection, isProcedure: true, sourceRef: sourceRef);
        PgRoutineTypeValidator.Validate(parameters, null, name, sourceRef);
        Statement body = PgRoutineDeclarationTypeBinder.Bind(statement.Body, Config, resolver, name, parameters, null, sourceRef);
        Statement? normalizedBody = NormalizeRoutineBody(body, name, parameters, relations, searchPath, sourceRef);

        return new PgStoredProcedure(name, parameters, body)
        {
            Options = (PgRoutineOptions.Procedure?)NormalizeRoutineOptions(statement.PgOptionsBeforeBody,
                statement.PgOptionsAfterBody, statement.Body, name, sourceRef, null),
            NormalizedBody = normalizedBody,
            RawBodyText = SourceManager.GetText(sourceRef,
                statement.RoutineTailMeta.Start != null ? statement.RoutineTailMeta : statement.Body.Meta)
        };
    }

    private Statement? NormalizeRoutineBody(Statement body, ObjectIdentifier name,
        SqlValueList<RoutineParameter.Postgres> parameters, IEnumerable<PseudoTable> relations,
        IReadOnlyList<string> searchPath, SourceRef source)
    {
        if (body is not (BeginAtomic or Return))
        {
            return null;
        }
        if (body is Return { Body: null })
        {
            throw new SqlSyntaxException.UnsupportedDialect(SqlDialect.Postgres, "a SQL-standard RETURN body without an expression", source);
        }
        if (body is BeginAtomic atomicBody
            && atomicBody.Statements.Any(statement => statement is not (InertOnly or Select or SimpleSelect or Insert or Update or Delete)))
        {
            return null;
        }

        List<Identifier> routineParameters = [];
        for (int i = 0; i < parameters.Count; i++)
        {
            Identifier? parameterName = parameters[i].Name;
            if (parameterName != null)
            {
                routineParameters.Add(parameterName);
            }
            routineParameters.Add(new Identifier(FormattableString.Invariant($"${i + 1}")));
        }

        var context = new PseudoTableSet(name.Schema, relations, searchPath: searchPath);
        var normalizer = new PgExpressionNormalizer(Config, ComponentNormalizer);
        return body switch
        {
            Return { Body: not null } result => result with
            {
                Body = normalizer.NormalizeExpression(result.Body, name.Schema, context, name, source)
            },
            BeginAtomic atomic => atomic with
            {
                Statements = atomic.Statements.Map(statement =>
                    statement is InertOnly
                        ? statement
                        : normalizer.NormalizeStatement(statement, name.Schema, context, name, source, routineParameters))
            },
            _ => throw new DefensiveGuardException("SQL-standard routine body", body.GetType())
        };
    }

    private void ValidateBackingSequenceNames(DatabaseObjectDict<PgTable> tables)
    {
        var names = tables.Keys.ToHashSet();
        names.UnionWith(_sequences.Keys);
        names.UnionWith(_views.Keys);
        names.UnionWith(_materializedViews.Keys);
        foreach (PreMaterializedView view in _materializedViews.Values)
        {
            foreach ((PgIndex index, _) in view.Indexes)
            {
                names.Add(ObjectHandle.Create(new ObjectIdentifier(index.Name.Name, view.Name.Schema, index.Name.QuoteStyle), Config.NameHandling));
            }
        }
        foreach (PgTable table in tables.Values)
        {
            foreach (Identifier index in table.Indexes.Values.Select(index => index.Name)
                .Concat(table.UniqueConstraints.Values.Select(unique => unique.Name!))
                .Concat(table.Exclusions.Values.Select(exclusion => exclusion.Name!))
                .Concat(table.PrimaryKey == null ? [] : new[] { table.PrimaryKey.Name }))
            {
                names.Add(ObjectHandle.Create(new ObjectIdentifier(index.Name, table.Name.Schema, index.QuoteStyle), Config.NameHandling));
            }
        }
        foreach ((ObjectHandle tableHandle, PgTable table) in tables)
        {
            if (table.PartitionOf != null)
            {
                continue;
            }
            SourceRef source = _tableBuilders[tableHandle].SourceRef;
            foreach (PgColumn column in table.Columns)
            {
                if (column.Identity?.BackingSequence.Name is not { } name)
                {
                    continue;
                }
                var handle = ObjectHandle.Create(name, Config.NameHandling);
                if (!names.Add(handle))
                {
                    throw new SqlSyntaxException.DuplicateObject(name, source);
                }
                SourceManager.RegisterObject(handle, source);
            }
        }
    }

    private DatabaseObjectDict<DatabaseComponentDict<PgTrigger>> GetTriggers(DatabaseObjectDict<PgTable> tables,
        DatabaseObjectDict<PgStoredFunction> functions,
        DatabaseObjectDict<PgView> views)
    {
        var triggerResolver = new PgTriggerResolutionManager(Config, ComponentNormalizer, tables, functions, views, SourceManager);
        var triggers = new DatabaseObjectDict<DatabaseComponentDict<PgTrigger>>(Config.NameHandling);
        foreach ((CreateTrigger Statement, SchemaIdentifier Schema, SourceRef Source) pending in _pendingTriggers)
        {
            PgTrigger trigger = triggerResolver.Resolve(pending.Statement, pending.Schema, pending.Source);
            if (!triggers.TryGetValue(trigger.OnTable, out DatabaseComponentDict<PgTrigger>? tableTriggers))
            {
                tableTriggers = [with(Config.NameHandling)];
                triggers.Add(trigger.OnTable, tableTriggers);
            }
            Handle triggerName = Handle.Create(trigger.Name, Config.NameHandling);
            if (tableTriggers.ContainsKey(triggerName))
            {
                throw new SqlSyntaxException.DuplicateObject(trigger.Name.Name + " ON " + trigger.OnTable, pending.Source);
            }
            tableTriggers.Add(triggerName, trigger);
        }
        return triggers;
    }

    private void ApplyPolicies(PgDefinition definition)
    {
        var normalizer = new PgExpressionNormalizer(Config, ComponentNormalizer);
        foreach ((SchemaIdentifier schema, CreatePolicy declaration, SourceRef source) in _pendingPolicies)
        {
            ObjectHandle handle = PgDeclarativeAlterBuilder.ResolveTable(definition, Config, declaration.Table, schema, source);
            PgTable table = definition.Tables[handle];
            Identifier name = ComponentNormalizer.NormalizeSingleIdentifier(declaration.Name);
            if (table.Policies.ContainsKey(name))
            {
                throw new SqlSyntaxException.DuplicateObject($"policy {name} on {table.Name}", source);
            }
            if (declaration.Command == PgPolicyCommand.Insert && declaration.Using != null
                || (declaration.Command == PgPolicyCommand.Select || declaration.Command == PgPolicyCommand.Delete)
                    && declaration.WithCheck != null)
            {
                throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"policy clauses for {declaration.Command}", source);
            }

            SqlValueList<Account> roles = NormalizePolicyRoles(declaration.Roles, source);
            Expression? usingExpression = declaration.Using;
            Expression? check = declaration.WithCheck;
            Expression? normalizedUsing = usingExpression == null ? null : normalizer.NormalizeExpression(usingExpression);
            Expression? normalizedCheck = check != null ? normalizer.NormalizeExpression(check)
                : declaration.Command == PgPolicyCommand.All || declaration.Command == PgPolicyCommand.Update ? normalizedUsing : null;
            table.Policies.Add(name, new PgPolicy(name, declaration.Mode == PgPolicyMode.Restrictive, declaration.Command, roles)
            {
                Using = usingExpression,
                WithCheck = check,
                NormalizedUsing = normalizedUsing,
                NormalizedWithCheck = normalizedCheck
            });
        }
    }

    private SqlValueList<Account> NormalizePolicyRoles(SqlValueList<Account>? roles, SourceRef source)
    {
        var names = new SortedDictionary<string, Identifier>(StringComparer.Ordinal);
        bool isPublic = roles == null;
        foreach (Account role in roles ?? [])
        {
            if (role is Account.Identity { Name.QuoteStyle: ExtendedQuoteStyle.None } identity
                && identity.Name.Name.Equals("public", StringComparison.OrdinalIgnoreCase))
            {
                isPublic = true;
                continue;
            }
            Identifier name = PgDeclarativeAlterBuilder.NormalizeNamedRole(role, ComponentNormalizer)
                ?? throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, "a policy role other than PUBLIC or a named role", source);
            names.TryAdd(name.Name, name);
        }
        return isPublic ? [] : [.. names.Values.Select(name => (Account)new Account.Identity(name))];
    }

    private void ApplyRoutineOwners(PgDefinition definition, PgRoutineReferenceResolver routineReferenceResolver)
    {
        var declaredOwners = new HashSet<ObjectHandle>();
        foreach ((SchemaIdentifier schema, AlterRoutine alter, SourceRef source) in _pendingRoutineAlters)
        {
            ObjectHandle handle = routineReferenceResolver.Resolve(alter, schema, source);
            var operation = (PgAlterRelationOperation.OwnerTo)((PgAlterRoutineOperation.Relation)alter.Operations[0]).Value;
            Identifier owner = PgDeclarativeAlterBuilder.NormalizeNamedRole(operation.Owner, ComponentNormalizer)
                ?? throw new DefinitionException.OwnerRequiresNamedRole(alter.Kind.ToString(), handle.ToString(), operation.Owner,
                    (operation.Owner as Account.Identity)?.Name.Source ?? source);
            if (!declaredOwners.Add(handle))
            {
                throw new SqlSyntaxException.DuplicateObject($"OWNER TO for {alter.Kind} {handle}", source);
            }
            if (alter.Kind == PgRoutineKind.Function)
            {
                definition.Functions[handle] = definition.Functions[handle] with { Owner = owner };
            }
            else
            {
                definition.Procedures[handle] = definition.Procedures[handle] with { Owner = owner };
            }
        }
    }

    private void ApplyComments(PgDefinition definition, PgRoutineReferenceResolver routineReferenceResolver)
    {
        var commentResolver = new PgCommentResolutionManager(Config, definition, routineReferenceResolver, SourceManager);
        var commentTargets = new HashSet<PgCommentTarget>();
        foreach ((CommentOn Statement, SchemaIdentifier Schema, SourceRef Source) pending in _pendingComments)
        {
            PgCommentTarget target = commentResolver.Resolve(pending.Statement.Target, pending.Schema, pending.Source);
            if (!commentTargets.Add(target))
            {
                throw new SqlSyntaxException.DuplicateObject("COMMENT ON " + target.ToStatementTarget().ToSql(), pending.Source);
            }
            string? comment = pending.Statement.Comment switch
            {
                Value.SingleQuotedString literal => literal.GetDecodedText(),
                Value.EscapeString literal => literal.DecodedValue,
                Value.UnicodeString literal => literal.DecodedValue,
                Value.DollarQuotedString literal => literal.Value,
                Value.Null => null,
                _ => throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, "non-string COMMENT ON value", pending.Source)
            };
            if (comment is { Length: > 0 })
            {
                definition.Comments.Add(target, comment);
            }
        }
    }

    private void ApplyIndexes()
    {
        var normalizer = new PgIndexNormalizer(ComponentNormalizer, new PgExpressionNormalizer(Config, ComponentNormalizer));
        foreach ((CreateIndex statement, SchemaIdentifier schema, SourceRef source) in _pendingIndexes)
        {
            ApplyIndex(statement, schema, source);
        }

        void ApplyIndex(CreateIndex statement, SchemaIdentifier schema, SourceRef source)
        {
            foreach (ObjectHandle handle in Config.GetCandidateHandles(statement.TableName, schema))
            {
                if (_tableBuilders.TryGetValue(handle, out PgTableBuilder? tableBuilder))
                {
                    tableBuilder.AddIndex(statement, source);
                    return;
                }
                if (_materializedViews.TryGetValue(handle, out PreMaterializedView? view))
                {
                    PgIndex index = normalizer.NormalizeIndex(statement, view.Name, Config.AttributeDefaults.IndexMethod,
                        Config.ServerDefaults, Config.NameHandling, source, RegisterRelationName);
                    view.Indexes.Add((index, source));
                    return;
                }
                if (_views.ContainsKey(handle) || _sequences.ContainsKey(handle))
                {
                    throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres,
                        $"CREATE INDEX on unsupported relation {statement.TableName}", source);
                }
            }
            throw new SqlSyntaxException.CreateIndexUnknownTable(ObjectIdentifier.FromObjectName(statement.TableName, schema, null), source);
        }
    }

    private void ApplyIndexAdoptions()
    {
        var renamed = new List<ObjectHandle>();
        foreach ((ObjectName table, SchemaIdentifier schema, StatementTableConstraint.PgUsingIndex constraint, SourceRef source) in _pendingIndexAdoptions)
        {
            PgTableBuilder? tableBuilder = null;
            foreach (ObjectHandle handle in Config.GetCandidateHandles(table, schema))
            {
                if (_tableBuilders.TryGetValue(handle, out tableBuilder))
                {
                    break;
                }
                if (_materializedViews.ContainsKey(handle) || _views.ContainsKey(handle) || _sequences.ContainsKey(handle))
                {
                    break;
                }
            }
            if (tableBuilder == null)
            {
                throw new SqlSyntaxException.SelectIdentifierNotFound($"table {table.ToSql()}", table.Source ?? source);
            }
            if (tableBuilder.AdoptIndex(constraint, source) is { } originalName)
            {
                renamed.Add(GetName(originalName, tableBuilder.Name.Schema).Key);
            }
        }

        // Keep original declaration names reserved, but only expose the final names to reference resolution.
        foreach (ObjectHandle handle in renamed)
        {
            SourceManager.UnregisterObject(handle);
        }
    }

    private SqlValueList<RoutineParameter.Postgres> ResolveParameters(SqlValueList<StatementRoutineParameter> parameters,
        ObjectIdentifier routineId, PgRoutineTypeResolver resolver, RoutineParameterDirection? defaultDirection,
        bool isProcedure, SourceRef sourceRef)
    {
        var expressionNormalizer = new PgExpressionNormalizer(Config, ComponentNormalizer);
        var names = new HashSet<string>();
        var seenNames = new BuilderDuplicateGuard("routine", routineId, null);

        SqlValueList<RoutineParameter.Postgres> result = [];

        bool hasInputDefault = false;
        bool hasVariadic = false;

        foreach (StatementRoutineParameter parameter in parameters)
        {
            Identifier? name = parameter.Name is { } parameterName
                ? ComponentNormalizer.NormalizeSingleIdentifier(parameterName)
                : null;

            seenNames.AddGuarded(name?.Name, sourceRef);

            DataType dataType = resolver.Resolve(parameter.DataType, routineId.Schema, sourceRef);
            if (parameter is StatementRoutineParameter.Undirected or StatementRoutineParameter.General { Options: not null })
            {
                throw new SqlSyntaxException.UnsupportedDialect(SqlDialect.Postgres, "SQL Server routine parameter options", sourceRef);
            }

            RoutineParameterDirection direction = parameter.Direction ?? defaultDirection ?? RoutineParameterDirection.In;
            Expression? defaultExpression = ResolveRoutineParameterDefault(parameter.ParameterDefault);

            bool isInput = direction != RoutineParameterDirection.Out;
            DataType? variadicElementType = null;
            if (direction == RoutineParameterDirection.Variadic)
            {
                if (hasVariadic)
                {
                    throw new SqlSyntaxException.SpecifiedMoreThanOnce("VARIADIC", "routine", routineId, sourceRef);
                }
                variadicElementType = dataType switch
                {
                    PgDataType.Array array => array.ElementType,
                    PgDataType.PseudoType { Type.Kind: PgPseudoType.ValueKind.Any } => dataType,
                    PgDataType.PseudoType { Type.Kind: PgPseudoType.ValueKind.AnyArray } => new PgDataType.PseudoType(PgPseudoType.AnyElement),
                    PgDataType.PseudoType { Type.Kind: PgPseudoType.ValueKind.AnyCompatibleArray } => new PgDataType.PseudoType(PgPseudoType.AnyCompatible),
                    _ => throw new SqlSyntaxException.UnsupportedDialect(SqlDialect.Postgres, "a non-array VARIADIC parameter", sourceRef)
                };
                hasVariadic = true;
            }
            else if (hasVariadic && (isInput || isProcedure))
            {
                throw new SqlSyntaxException.UnsupportedDialect(SqlDialect.Postgres,
                    isInput ? "input parameters after VARIADIC" : "procedure OUT parameters after VARIADIC", sourceRef);
            }

            if (direction == RoutineParameterDirection.Out && defaultExpression != null)
            {
                throw new SqlSyntaxException.UnsupportedDialect(SqlDialect.Postgres, "defaults on OUT parameters", sourceRef);
            }
            if (isInput)
            {
                if (defaultExpression == null && hasInputDefault)
                {
                    throw new SqlSyntaxException.UnsupportedDialect(SqlDialect.Postgres, "an input parameter without a default after a parameter with a default", sourceRef);
                }
                hasInputDefault |= defaultExpression != null;
            }
            else if (isProcedure && hasInputDefault)
            {
                throw new SqlSyntaxException.UnsupportedDialect(SqlDialect.Postgres, "procedure OUT parameters after a parameter with a default", sourceRef);
            }
            result.Add(new RoutineParameter.Postgres(name, dataType, direction, defaultExpression)
            {
                VariadicElementType = variadicElementType,
                NormalizedDefaultExpression = defaultExpression == null ? null : expressionNormalizer.NormalizeRoutineDefault(defaultExpression, dataType)
            });
        }
        return result;
    }

    private static Expression? ResolveRoutineParameterDefault(ParameterDefault? parameterDefault)
    {
        return parameterDefault switch
        {
            ParameterDefault.ExpressionDefault expression => expression.Expression,
            ParameterDefault.ValueDefault value => new LiteralValue(value.Value),
            null => null
        };
    }

    protected override List<SourcedException> ValidateDefinition(PgDefinition definition)
    {
        var errors = new List<SourcedException>();
        foreach (KeyValuePair<ObjectHandle, PgTable> entry in definition.Tables)
        {
            PgTable table = entry.Value;
            foreach (PgTableConstraint.ForeignKey foreignKey in table.ForeignKeys.Values)
            {
                string keyName = foreignKey.Name.Name;
                SourceRef? source = SourceManager.GetSourceRef(entry.Key);
                if (!definition.Tables.TryGetValue(foreignKey.ReferencedTable, out PgTable? referencedTable))
                {
                    errors.Add(new SqlSyntaxException.ForeignKeyReferencedTableNotFound(keyName, table.Name, foreignKey.ReferencedTable, source));
                    continue;
                }
                if (foreignKey.Columns.Count != foreignKey.ReferencedColumns.Count)
                {
                    errors.Add(new SqlSyntaxException.ForeignKeyColumnCountMismatch(keyName, table.Name,
                        foreignKey.Columns.Count, foreignKey.ReferencedColumns.Count, source));
                    continue;
                }
                var referencedNames = referencedTable.Columns.Select(column => column.Name.Name).ToHashSet();
                bool missing = false;
                foreach (Identifier column in foreignKey.ReferencedColumns)
                {
                    if (!referencedNames.Contains(column.Name))
                    {
                        errors.Add(new SqlSyntaxException.ForeignKeyReferencedColumnNotFound(keyName, table.Name, referencedTable.Name, column.Name, source));
                        missing = true;
                    }
                }
                if (missing)
                {
                    continue;
                }
                var referencedColumns = foreignKey.ReferencedColumns.Select(column => column.Name).ToHashSet();
                bool backed = referencedTable.PrimaryKey is { } primaryKey
                    && !primaryKey.Options.Deferrable
                    && primaryKey.Columns.Count == foreignKey.ReferencedColumns.Count
                    && referencedColumns.SetEquals(primaryKey.Columns.Select(column => column.Name));
                backed |= referencedTable.UniqueConstraints.Values.Any(unique =>
                    !unique.Options.Deferrable
                    && unique.Columns.Count == foreignKey.ReferencedColumns.Count
                    && referencedColumns.SetEquals(unique.Columns.Select(column => column.Name)));
                backed |= referencedTable.Indexes.Values.Any(index =>
                    index.Definition is { Unique: true, Predicate: null, Columns: var columns }
                    && !referencedTable.IsAdoptedIndex(index.Name)
                    && columns.Count == foreignKey.ReferencedColumns.Count
                    && columns.All(part => part is PgKeyPart.Column)
                    && referencedColumns.SetEquals(columns.Cast<PgKeyPart.Column>().Select(column => column.Name.Name)));
                if (!backed)
                {
                    errors.Add(new DefinitionException.ForeignKeyNoReferencedBackingIndex(keyName, table.Name, referencedTable.Name, source));
                }
            }
        }
        foreach (KeyValuePair<ObjectHandle, PgCustomType> entry in definition.CustomTypes)
        {
            if (entry.Value is not PgCustomType.Domain domain)
            {
                continue;
            }
            var names = new HashSet<string>();
            bool? notNull = null;
            foreach (PgDomainConstraint constraint in domain.Constraints)
            {
                if (constraint is not PgDomainConstraint.Nullability { NotNull: false }
                    && constraint.Name != null && !names.Add(constraint.Name.Name))
                {
                    errors.Add(new SqlSyntaxException.SpecifiedMoreThanOnce(constraint.Name.Name, "domain", domain.Name, SourceManager.GetSourceRef(entry.Key)));
                }
                if (constraint is PgDomainConstraint.Nullability nullability)
                {
                    if (notNull.HasValue && (notNull.Value || nullability.NotNull))
                    {
                        errors.Add(new SqlSyntaxException.SpecifiedMoreThanOnce("nullability", "domain", domain.Name, SourceManager.GetSourceRef(entry.Key)));
                    }
                    notNull = nullability.NotNull;
                }
            }
        }
        return errors;
    }

    private sealed record PreMaterializedView(
        ObjectIdentifier Name,
        CreateMaterializedView Statement,
        SourceRef SourceRef)
    {
        public List<(PgIndex Index, SourceRef Source)> Indexes { get; } = [];
    }
}
