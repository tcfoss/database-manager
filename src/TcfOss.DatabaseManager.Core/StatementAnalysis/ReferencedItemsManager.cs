using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

public partial class ReferencedItemsManager
{
    private LinkedList<ReferencedItemsContext> ContextStack { get; } = [];
    private readonly List<LocalScope> _localScopes = [];
    private readonly List<ReferenceBindingTime> _bindingTimes = [];
    private int _tableScopeDepth;

    public ObjectNameFilters Filters { get; init; }

    public IFunctionNameProvider? FunctionNameProvider { get; init; }
    public IHaveObjects? Definition { get; init; }
    public PseudoTableSet? PseudoTables { get; set; }
    public SchemaIdentifier? ActiveSchema { get; set; }
    public HashSet<Identifier> LocalVariables { get; } = [];
    public NameHandling NameHandling { get; init; }

    /// <summary>
    /// Schemas searched, in order, for unqualified object names. When null, unqualified names resolve in
    /// <see cref="ActiveSchema"/>.
    /// </summary>
    public IReadOnlyList<SchemaIdentifier>? SearchPath { get; init; }

    /// <summary>
    /// Whether BEGIN/END blocks introduce variable scopes. Disable for SQL Server.
    /// Routine and parameter scopes are independent of this policy.
    /// </summary>
    public bool BlockScopedVariables { get; init; } = true;

    public bool HasLocalScope => _localScopes.Count > 0;
    public ReferencedItemsContext? CurrentContext => ContextStack.First?.Value;
    public ReferenceBindingTime? CurrentBindingTime => _bindingTimes.Count == 0 ? null : _bindingTimes[^1];

    private static ObjectNameFilters TypeToFilter(ItemType type)
    {
        return type switch
        {
            ItemType.Unknown => ObjectNameFilters.Unknown,
            ItemType.Table => ObjectNameFilters.Table,
            ItemType.TableColumn => ObjectNameFilters.TableColumn,
            ItemType.View => ObjectNameFilters.View,
            ItemType.ViewColumn => ObjectNameFilters.ViewColumn,
            ItemType.DerivedTable => ObjectNameFilters.DerivedTable,
            ItemType.DerivedColumn => ObjectNameFilters.DerivedColumn,
            ItemType.Function => ObjectNameFilters.Function,
            ItemType.Procedure => ObjectNameFilters.Procedure,
            ItemType.Variable => ObjectNameFilters.Variable,
            ItemType.Event => ObjectNameFilters.Event,
            ItemType.BuiltInFunction => ObjectNameFilters.BuiltInFunction,
            ItemType.Parameter => ObjectNameFilters.Parameter,
            ItemType.RecordField => ObjectNameFilters.RecordField,
            ItemType.Type => ObjectNameFilters.Type,
            ItemType.Sequence => ObjectNameFilters.Sequence,
            ItemType.Collation => ObjectNameFilters.Collation,
            ItemType.UnanalyzedContent => ObjectNameFilters.UnanalyzedContent,
            _ => ObjectNameFilters.None,
        };
    }

    private static ItemType PseudoTableTypeToItemRefType(PseudoTableType type)
    {
        return type switch
        {
            PseudoTableType.Table => ItemType.Table,
            PseudoTableType.View => ItemType.View,
            PseudoTableType.CommonTableExpression => ItemType.DerivedTable,
            PseudoTableType.DerivedTable => ItemType.DerivedTable,
            _ => throw new DefensiveGuardException("pseudo-table type", type.ToString()),
        };
    }

    private static ItemType PseudoTableTypeToColumnItemRefType(PseudoTableType type)
    {
        return type switch
        {
            PseudoTableType.Table => ItemType.TableColumn,
            PseudoTableType.View => ItemType.ViewColumn,
            PseudoTableType.CommonTableExpression => ItemType.DerivedColumn,
            PseudoTableType.DerivedTable => ItemType.DerivedColumn,
            _ => throw new DefensiveGuardException("pseudo-table type", type.ToString()),
        };
    }

    private bool MaybeExpectingTableOrView()
    {
        ReferencedItemsContext? ctx = CurrentContext;
        return ctx == ReferencedItemsContext.FromClause
            || ctx == ReferencedItemsContext.InsertTarget
            || ctx == ReferencedItemsContext.UpdateClause
            || ctx == ReferencedItemsContext.AlterTableTarget
            || ctx == ReferencedItemsContext.DropObjectStatement
            || ctx == ReferencedItemsContext.TruncateTarget
            || ctx == ReferencedItemsContext.CreateTriggerTable
            || ctx == ReferencedItemsContext.CreateTablePartitionParent
            || ctx == ReferencedItemsContext.CreateIndexTable
            || ctx == ReferencedItemsContext.ConstraintTable
            || ctx == ReferencedItemsContext.SequenceOwnedBy;
    }

    // private bool MaybeExpectingAnyObject()
    // {
    //     ReferencedItemsContext? ctx = CurrentContext;
    //     return ctx == ReferencedItemsContext.DropObjectStatement;
    // }

    private bool IsLocalVariable(Identifier identifier)
    {
        return LocalVariables.Any(v => string.Equals(v.Name, identifier.Name, StringComparison.OrdinalIgnoreCase));
    }

    public void AddLocalVariable(Identifier identifier)
    {
        LocalVariables.Add(identifier);
    }

    private bool MaybeExpectingColumn()
    {
        ReferencedItemsContext? ctx = CurrentContext;
        return ctx == ReferencedItemsContext.SelectItem
            || ctx == ReferencedItemsContext.SelectValueList
            || ctx == ReferencedItemsContext.WhereClause
            || ctx == ReferencedItemsContext.JoinCondition
            || ctx == ReferencedItemsContext.GroupByClause
            || ctx == ReferencedItemsContext.OrderByClause
            || ctx == ReferencedItemsContext.HavingClause
            || ctx == ReferencedItemsContext.UpdateColumn
            || ctx == ReferencedItemsContext.UpdateValue
            || ctx == ReferencedItemsContext.InsertColumnList
            || ctx == ReferencedItemsContext.InsertValueList;
    }

    private ItemType DetermineType(SqlValueList<Identifier> identifiers,
        out ObjectHandle? objectHandle,
        out ColumnIdentifier? columnIdentifier,
        out LocalNameBinding? localBinding)
    {
        objectHandle = null;
        columnIdentifier = null;
        localBinding = null;

        if (MaybeExpectingTableOrView())
        {
            if (PseudoTables != null)
            {
                PseudoTable[] matches = PseudoTables.GetPseudoTables(
                    tableName: identifiers.Last().Name,
                    schemaName: identifiers.Count >= 2 ? identifiers[^2].Name : null,
                    catalogName: identifiers.Count == 3 ? identifiers[0].Name : null);

                if (matches.Length > 0)
                {
                    objectHandle = ObjectHandle.Create(matches[0].Identifier!, NameHandling);
                    return PseudoTableTypeToItemRefType(matches[0].Type);
                }
            }

            if (Definition != null)
            {
                foreach (ObjectHandle candidate in GetCandidateHandles(identifiers))
                {
                    ItemType? relationType = Definition.GetObjectType(candidate) switch
                    {
                        ObjectType.Table => ItemType.Table,
                        ObjectType.View or ObjectType.MaterializedView => ItemType.View,
                        ObjectType.Sequence => ItemType.Sequence,
                        _ => null
                    };
                    if (relationType is { } found)
                    {
                        objectHandle = candidate;
                        return found;
                    }
                }
            }

            return ItemType.Unknown;
        }

        ItemType localType = ItemType.Unknown;
        if (CurrentContext is not (ReferencedItemsContext.UpdateColumn or ReferencedItemsContext.InsertColumnList
            or ReferencedItemsContext.AlterIndexTarget))
        {
            localBinding = FindLocal(identifiers, out localType);
        }

        if (MaybeExpectingColumn())
        {
            if (PseudoTables != null && identifiers.Count >= 1)
            {
                PseudoTableSet.SelectableItem[] items;
                if (identifiers.Count >= 2)
                {
                    items = PseudoTables.GetSelectableElements(
                        GetReferenceName(identifiers[^1]),
                        GetReferenceName(identifiers[^2]),
                        identifiers.Count == 3 ? GetReferenceName(identifiers[0]) : null);
                }
                else
                {
                    items = PseudoTables.GetSelectableElements(GetReferenceName(identifiers[0]));
                }

                if (items.Length > 0 && localBinding != null)
                {
                    throw new SqlSyntaxException.AmbiguousProceduralName(new ObjectName(identifiers), identifiers[0].Source);
                }
                if (items.Length == 1)
                {
                    ItemType colType = PseudoTableTypeToColumnItemRefType(items[0].SourceType);

                    if (items[0].SourceIdentifier != null)
                    {
                        ObjectIdentifier tableIdentifier = items[0].SourceIdentifier!;
                        columnIdentifier = new ColumnIdentifier(GetReferenceName(identifiers.Last()), tableIdentifier);
                        objectHandle = ObjectHandle.Create(tableIdentifier, NameHandling);
                    }

                    return colType;
                }
            }

            if (localBinding != null)
            {
                return localType;
            }
            if (identifiers.Count == 1 && (IsLocalVariable(identifiers[0]) || identifiers[0].Sigil == SigilKind.Variable))
            {
                return ItemType.Variable;
            }

            return ItemType.Unknown;
        }

        if (localBinding != null)
        {
            return localType;
        }
        if (identifiers is [{ Sigil: SigilKind.Variable }])
        {
            return ItemType.Variable;
        }

        return ItemType.Unknown;
    }

    private string GetReferenceName(Identifier identifier)
    {
        return Handle.GetNamePart(identifier, NameHandling);
    }

    /// <summary>
    /// Returns the handles a name could refer to, in search-path order.
    /// </summary>
    public IEnumerable<ObjectHandle> GetCandidateHandles(SqlValueList<Identifier> name)
    {
        if (name.Count == 1 && SearchPath != null)
        {
            foreach (SchemaIdentifier schema in SearchPath)
            {
                yield return ObjectHandle.Create(name, schema, NameHandling);
            }
            yield break;
        }
        if ((ActiveSchema ?? (SearchPath is [var first, ..] ? first : null)) is { } schemaContext)
        {
            yield return ObjectHandle.Create(name, schemaContext, NameHandling);
        }
    }

    public ItemRef? CreateItemRef(SingleIdentifier identifier)
    {
        SqlValueList<Identifier> identifiers = [identifier.Identifier];
        ItemType type = DetermineType(identifiers, out ObjectHandle? objectHandle, out ColumnIdentifier? columnIdentifier, out LocalNameBinding? binding);
        if (!Filters.HasFlag(TypeToFilter(type)))
        {
            return null;
        }

        return new ItemRef.SingleIdentifierRef(type, identifier)
        {
            ObjectHandle = objectHandle,
            ColumnIdentifier = columnIdentifier,
            LocalBinding = binding,
            BindingTime = CurrentBindingTime
        };
    }

    public ItemRef? CreateItemRef(CompoundIdentifier identifier)
    {
        ItemType type = DetermineType(identifier.Identifiers,
            out ObjectHandle? objectHandle,
            out ColumnIdentifier? columnIdentifier,
            out LocalNameBinding? binding);
        if (!Filters.HasFlag(TypeToFilter(type)))
        {
            return null;
        }

        return new ItemRef.CompoundIdentifierRef(type, identifier)
        {
            ObjectHandle = objectHandle,
            ColumnIdentifier = columnIdentifier,
            LocalBinding = binding,
            BindingTime = CurrentBindingTime
        };
    }

    public ItemRef? CreateObjectRef(ObjectName name)
    {
        ItemType type = DetermineType(name.Values, out ObjectHandle? objectHandle, out _, out LocalNameBinding? binding);
        if (!Filters.HasFlag(TypeToFilter(type)))
        {
            return null;
        }

        return new ItemRef.ObjectNameRef(type, name)
        {
            ObjectHandle = objectHandle,
            IsUndeclared = type == ItemType.Unknown && MaybeExpectingTableOrView(),
            LocalBinding = binding,
            BindingTime = CurrentBindingTime
        };
    }

    internal ItemRef? CreateDeclaredObjectRef(ObjectName name, ObjectType objectType, ItemType itemType)
    {
        foreach (ObjectHandle candidate in GetCandidateHandles(name.Values))
        {
            if (Definition?.GetObjectType(candidate) == objectType)
            {
                return CreateResolvedObjectRef(itemType, name, candidate);
            }
        }
        return CreateResolvedObjectRef(itemType, name, null);
    }

    /// <summary>
    /// Creates a reference to an object whose identity was resolved before analysis, such as a canonical data type.
    /// </summary>
    public ItemRef? CreateResolvedObjectRef(ItemType type, ObjectName name, ObjectHandle? objectHandle)
    {
        if (!Filters.HasFlag(TypeToFilter(type)))
        {
            return null;
        }
        return new ItemRef.ObjectNameRef(type, name)
        {
            ObjectHandle = objectHandle,
            IsUndeclared = objectHandle == null && type != ItemType.BuiltInFunction,
            BindingTime = CurrentBindingTime
        };
    }

    /// <summary>
    /// Creates a reference to a named data type. Returns null for built-in types.
    /// </summary>
    public ItemRef? CreateTypeRef(ObjectName name)
    {
        return Definition?.ResolveType(name, GetCandidateHandles(name.Values), NameHandling) switch
        {
            TypeResolution.BuiltIn => null,
            TypeResolution.Found found => CreateResolvedObjectRef(found.ItemType, found.Name, found.Handle),
            _ => CreateResolvedObjectRef(ItemType.Type, name, null)
        };
    }

    /// <summary>
    /// Creates a reference to a collation when the active definition supports collation resolution.
    /// System-provided collations do not create references.
    /// </summary>
    public ItemRef? CreateCollationRef(ObjectName name)
    {
        return Definition?.ResolveCollation(name, GetCandidateHandles(name.Values)) switch
        {
            CollationResolution.Found found => CreateResolvedObjectRef(ItemType.Collation, found.Name, found.Handle),
            CollationResolution.Unresolved => CreateResolvedObjectRef(ItemType.Collation, name, null),
            CollationResolution.BuiltIn or null => null
        };
    }

    public ItemRef? CreateUnanalyzedContentRef(UnanalyzedContentKind kind)
    {
        if (!Filters.HasFlag(ObjectNameFilters.UnanalyzedContent))
        {
            return null;
        }
        return new ItemRef.UnanalyzedContentRef(kind) { BindingTime = CurrentBindingTime };
    }

    /// <summary>
    /// Creates a reference to a sequence named by an already-qualified identifier, such as a resolved column default.
    /// </summary>
    public ItemRef? CreateSequenceRef(ObjectIdentifier name)
    {
        ObjectHandle handle = ObjectHandle.Create(name, NameHandling);
        return CreateResolvedObjectRef(ItemType.Sequence, name.ToObjectName(2),
            Definition?.GetObjectType(handle) == ObjectType.Sequence ? handle : null);
    }

    /// <summary>
    /// Creates a reference to a called function or procedure. When <paramref name="arguments"/> is supplied, the
    /// definition may narrow overloads to those that can accept them.
    /// </summary>
    public ItemRef? CreateFunctionOrProcRef(ObjectName name, FunctionArguments? arguments = null)
    {
        return CreateRoutineRef(name, arguments, procedureOnly: false);
    }

    /// <inheritdoc cref="CreateFunctionOrProcRef"/>
    public ItemRef? CreateProcedureRef(ObjectName name, FunctionArguments? arguments = null)
    {
        return CreateRoutineRef(name, arguments, procedureOnly: true);
    }

    private ItemRef.ObjectNameRef? CreateRoutineRef(ObjectName name, FunctionArguments? arguments, bool procedureOnly)
    {
        ItemType type = ItemType.Unknown;
        ObjectHandle? objectHandle = null;

        if (!procedureOnly && FunctionNameProvider != null && IsBuiltInBeforeLookup(FunctionNameProvider, name.Values))
        {
            type = ItemType.BuiltInFunction;
        }
        else
        {
            if (Definition != null)
            {
                type = ResolveRoutine(Definition, name.Values, arguments, procedureOnly, out objectHandle);
            }
            if (type == ItemType.Unknown && !procedureOnly && name.Values.Count == 1
                && FunctionNameProvider is { BuiltInNamesTakePrecedence: false } provider
                && provider.IsBuiltInFunction(name.Values[0].Name))
            {
                type = ItemType.BuiltInFunction;
            }
        }

        if (!Filters.HasFlag(TypeToFilter(type)))
        {
            return null;
        }

        return new ItemRef.ObjectNameRef(type, name)
        {
            ObjectHandle = objectHandle,
            IsUndeclared = type == ItemType.Unknown,
            BindingTime = CurrentBindingTime
        };
    }

    private bool IsBuiltInBeforeLookup(IFunctionNameProvider provider, SqlValueList<Identifier> name)
    {
        if (name is [{ QuoteStyle: QuoteStyle.None } keyword] && provider.IsKeywordFunction(keyword.Name))
        {
            return true;
        }
        if (name.Count > 1 && provider.IsCatalogSchema(Handle.GetNamePart(name[name.Count - 2], NameHandling)))
        {
            return true;
        }
        return provider.BuiltInNamesTakePrecedence && name.Count == 1 && provider.IsBuiltInFunction(name[0].Name);
    }

    /// <summary>
    /// Resolves a routine only when exactly one visible overload matches. Overloads in earlier search-path
    /// schemas mask same-signature overloads in later ones, and the definition may narrow the remaining overloads
    /// by the call's arguments. Ambiguous names keep their routine kind but no handle.
    /// </summary>
    private ItemType ResolveRoutine(IHaveObjects definition, SqlValueList<Identifier> name, FunctionArguments? arguments,
        bool procedureOnly, out ObjectHandle? objectHandle)
    {
        objectHandle = null;
        var visibleSignatures = new HashSet<ValueArray<string>?>();
        List<ObjectHandle> overloads = [];
        foreach (ObjectHandle candidate in GetCandidateHandles(name))
        {
            foreach (ObjectHandle overload in definition.GetRoutineOverloads(candidate))
            {
                if (visibleSignatures.Add(overload.Parameters) && GetRoutineItemType(definition, overload, procedureOnly) != null)
                {
                    overloads.Add(overload);
                }
            }
        }

        RoutineCallSelection selection = arguments == null || overloads.Count == 0
            ? RoutineCallSelection.FromCandidates(overloads)
            : definition.SelectRoutineCallCandidates(overloads, arguments, procedureOnly, this);
        ItemType type = ItemType.Unknown;
        foreach (ObjectHandle match in selection.Candidates)
        {
            if (GetRoutineItemType(definition, match, procedureOnly) is { } found)
            {
                type = type == ItemType.Unknown || type == found ? found : ItemType.Function;
            }
        }
        objectHandle = selection.Selected;
        return type;
    }

    private static ItemType? GetRoutineItemType(IHaveObjects definition, ObjectHandle overload, bool procedureOnly)
    {
        return definition.GetObjectType(overload) switch
        {
            ObjectType.Function when !procedureOnly => ItemType.Function,
            ObjectType.Procedure => ItemType.Procedure,
            _ => null
        };
    }

    public void AddScopedLocal(Identifier name, ItemType type = ItemType.Variable)
    {
        if (type is not (ItemType.Variable or ItemType.Parameter))
        {
            throw new ArgumentOutOfRangeException(nameof(type));
        }
        if (!HasLocalScope)
        {
            throw new InvalidOperationException("A local scope is required before declaring a local name.");
        }
        LocalScope scope = _localScopes[^1];
        AddBinding(name, new LocalNameBinding(name, type, scope.Label));
    }

    public void AddScopedParameter(Identifier? name, int ordinal)
    {
        var positionalName = new Identifier(FormattableString.Invariant($"${ordinal}"));
        AddScopedLocal(name ?? positionalName, ItemType.Parameter);
        if (name != null)
        {
            LocalNameBinding binding = _localScopes[^1].Bindings[Handle.Create(name, NameHandling)];
            AddBinding(positionalName, binding);
        }
    }

    private void AddBinding(Identifier name, LocalNameBinding binding)
    {
        if (!_localScopes[^1].Bindings.TryAdd(Handle.Create(name, NameHandling), binding))
        {
            throw new SqlSyntaxException.DuplicateProceduralName(name, name.Source);
        }
    }

    private LocalNameBinding? FindLocal(SqlValueList<Identifier> names, out ItemType type)
    {
        type = ItemType.Unknown;
        if (names.Count == 0)
        {
            return null;
        }
        for (int i = _localScopes.Count - 1; i >= 0; i--)
        {
            LocalScope scope = _localScopes[i];
            if (scope.Bindings.TryGetValue(Handle.Create(names[0], NameHandling), out LocalNameBinding? binding))
            {
                type = names.Count == 1 ? binding.Type : ItemType.RecordField;
                return binding;
            }
            if (names.Count >= 2 && scope.Label != null
                && Handle.Create(names[0], NameHandling) == Handle.Create(scope.Label, NameHandling)
                && scope.Bindings.TryGetValue(Handle.Create(names[1], NameHandling), out binding))
            {
                type = names.Count == 2 ? binding.Type : ItemType.RecordField;
                return binding;
            }
        }
        return null;
    }

    public IEnumerable<ItemRef> GetLocalTargetReferences(IEnumerable<ObjectName> targets)
    {
        foreach (ObjectName target in targets)
        {
            LocalNameBinding? binding = FindLocal(target.Values, out ItemType type);
            if (Filters.HasFlag(TypeToFilter(type)))
            {
                yield return new ItemRef.LocalTargetRef(type, target) { LocalBinding = binding, BindingTime = CurrentBindingTime };
            }
        }
    }

    public ItemRef? CreateParameterRef(PositionalParameter parameter)
    {
        if (!HasLocalScope)
        {
            return null;
        }
        var name = new Identifier(FormattableString.Invariant($"${parameter.Number}")) { Source = parameter.Source };
        LocalNameBinding? binding = FindLocal([name], out ItemType type);
        return Filters.HasFlag(TypeToFilter(type))
            ? new ItemRef.PositionalParameterRef(type, parameter) { LocalBinding = binding, BindingTime = CurrentBindingTime }
            : null;
    }

    public ContextScope Enter(ReferencedItemsContext context)
    {
        return new ContextScope(this, context);
    }

    public TableScope EnterTableScope()
    {
        return new TableScope(this);
    }

    public BindingScope EnterBindingScope(ReferenceBindingTime binding)
    {
        return new BindingScope(this, binding);
    }

    public LocalScope? EnterBlockScope(Identifier? label = null)
    {
        return BlockScopedVariables ? EnterLocalScope(label) : null;
    }

    public LocalScope EnterLocalScope(Identifier? label = null)
    {
        var scope = new LocalScope(this, label);
        _localScopes.Add(scope);
        return scope;
    }

    public readonly struct ContextScope : IDisposable
    {
        private readonly ReferencedItemsManager _manager;

        public ContextScope(ReferencedItemsManager manager, ReferencedItemsContext context)
        {
            _manager = manager;
            _manager.ContextStack.AddFirst(context);
        }

        public void Dispose()
        {
            _manager.ContextStack.RemoveFirst();
        }
    }

    public readonly struct BindingScope : IDisposable
    {
        private readonly ReferencedItemsManager _manager;

        internal BindingScope(ReferencedItemsManager manager, ReferenceBindingTime binding)
        {
            _manager = manager;
            _manager._bindingTimes.Add(binding);
        }

        public void Dispose()
        {
            _manager._bindingTimes.RemoveAt(_manager._bindingTimes.Count - 1);
        }
    }

    public readonly struct TableScope : IDisposable
    {
        private readonly ReferencedItemsManager _manager;
        private readonly PseudoTableSet? _savedPseudoTables;

        public TableScope(ReferencedItemsManager manager)
        {
            _manager = manager;
            _savedPseudoTables = manager.PseudoTables;

            if (manager.PseudoTables != null)
            {
                manager.PseudoTables = manager._tableScopeDepth == 0
                    ? manager.PseudoTables.CloneExternalOnly()
                    : manager.PseudoTables.Clone();
                manager.PseudoTables.EnterSelectScope();
            }

            manager._tableScopeDepth++;
        }

        public void Dispose()
        {
            _manager._tableScopeDepth--;
            _manager.PseudoTables?.LeaveSelectScope();
            _manager.PseudoTables = _savedPseudoTables;
        }
    }

    public readonly struct LocalScope : IDisposable
    {
        private readonly ReferencedItemsManager _manager;
        private readonly Identifier[] _savedLocalVariables;
        internal Identifier? Label { get; }
        internal Dictionary<Handle, LocalNameBinding> Bindings { get; } = [];

        internal LocalScope(ReferencedItemsManager manager, Identifier? label)
        {
            _manager = manager;
            _savedLocalVariables = [.. manager.LocalVariables];
            Label = label;
        }

        public void Dispose()
        {
            _manager._localScopes.RemoveAt(_manager._localScopes.Count - 1);
            _manager.LocalVariables.Clear();
            _manager.LocalVariables.UnionWith(_savedLocalVariables);
        }
    }
}
