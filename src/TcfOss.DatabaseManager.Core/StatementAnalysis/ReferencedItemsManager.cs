using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;

namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

public partial class ReferencedItemsManager
{
    private LinkedList<ReferencedItemsContext> ContextStack { get; } = [];
    private readonly List<LocalScope> _localScopes = [];
    private int _tableScopeDepth;

    public ObjectNameFilters Filters { get; init; }

    public IFunctionNameProvider? FunctionNameProvider { get; init; }
    public IHaveObjects? Definition { get; init; }
    public PseudoTableSet? PseudoTables { get; set; }
    public SchemaIdentifier? ActiveSchema { get; set; }
    public HashSet<Identifier> LocalVariables { get; } = [];
    public NameHandling NameHandling { get; init; }

    /// <summary>
    /// Whether BEGIN/END blocks introduce variable scopes. Disable for SQL Server.
    /// Routine and parameter scopes are independent of this policy.
    /// </summary>
    public bool BlockScopedVariables { get; init; } = true;

    public bool HasLocalScope => _localScopes.Count > 0;
    public ReferencedItemsContext? CurrentContext => ContextStack.First?.Value;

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
            _ => ItemType.Unknown,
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
            _ => ItemType.Unknown,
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

    private ItemType DetermineType(SqlValueList<Identifier> identifiers, out ObjectHandle? objectHandle,
        out ColumnIdentifier? columnIdentifier, out LocalNameBinding? localBinding)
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

            if (Definition != null && ActiveSchema != null)
            {
                ObjectType? objectType = Definition.GetObjectType(identifiers, ActiveSchema, NameHandling);
                if (objectType != null)
                {
                    objectHandle = ObjectHandle.Create(identifiers, ActiveSchema, NameHandling);
                    return objectType == ObjectType.View ? ItemType.View : ItemType.Table;
                }
            }

            return ItemType.Unknown;
        }

        ItemType localType = ItemType.Unknown;
        if (CurrentContext is not (ReferencedItemsContext.UpdateColumn or ReferencedItemsContext.InsertColumnList))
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

                    if (colType != ItemType.Unknown && items[0].SourceIdentifier != null)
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
            LocalBinding = binding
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
        };
    }

    public ItemRef? CreateObjectRef(ObjectName name)
    {
        ItemType type = DetermineType(name.Values, out ObjectHandle? objectHandle, out _, out LocalNameBinding? binding);
        if (!Filters.HasFlag(TypeToFilter(type)))
        {
            return null;
        }

        return new ItemRef.ObjectNameRef(type, name) { ObjectHandle = objectHandle, LocalBinding = binding };
    }

    public ItemRef? CreateFunctionOrProcRef(ObjectName name)
    {
        return CreateRoutineRef(name, procedureOnly: false);
    }

    public ItemRef? CreateProcedureRef(ObjectName name)
    {
        return CreateRoutineRef(name, procedureOnly: true);
    }

    private ItemRef.ObjectNameRef? CreateRoutineRef(ObjectName name, bool procedureOnly)
    {
        ItemType type;
        ObjectHandle? objectHandle = null;

        if (!procedureOnly && name.Values.Count == 1 && FunctionNameProvider != null && FunctionNameProvider.IsBuiltInFunction(name.Values[0].Name))
        {
            type = ItemType.BuiltInFunction;
        }
        else if (Definition != null && ActiveSchema != null)
        {
            ObjectType? objectType = Definition.GetObjectType(name.Values, ActiveSchema, NameHandling);
            if (!procedureOnly && objectType == ObjectType.Function)
            {
                objectHandle = ObjectHandle.Create(name.Values, ActiveSchema, NameHandling);
                type = ItemType.Function;
            }
            else if (objectType == ObjectType.Procedure)
            {
                objectHandle = ObjectHandle.Create(name.Values, ActiveSchema, NameHandling);
                type = ItemType.Procedure;
            }
            else
            {
                type = ItemType.Unknown;
            }
        }
        else
        {
            type = ItemType.Unknown;
        }

        if (!Filters.HasFlag(TypeToFilter(type)))
        {
            return null;
        }

        return new ItemRef.ObjectNameRef(type, name) { ObjectHandle = objectHandle };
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
                yield return new ItemRef.LocalTargetRef(type, target) { LocalBinding = binding };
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
            ? new ItemRef.PositionalParameterRef(type, parameter) { LocalBinding = binding }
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
