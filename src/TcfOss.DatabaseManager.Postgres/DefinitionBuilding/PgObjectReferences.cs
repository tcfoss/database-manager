using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

/// <summary>
/// Creates references from names that canonical construction has already resolved.
/// </summary>
internal static class PgObjectReferences
{
    public static ValueArray<string> TriggerFunctionSignature { get; } = PgRoutineIdentityBuilder.GetSignature([]);

    /// <summary>
    /// Tags references from declarations that PostgreSQL binds when the object is created.
    /// </summary>
    public static IEnumerable<ItemRef> AtCreation(ReferencedItemsManager context, Func<IEnumerable<ItemRef>> references)
    {
        using ReferencedItemsManager.BindingScope scope = context.EnterBindingScope(ReferenceBindingTime.Creation);
        foreach (ItemRef item in references())
        {
            yield return item;
        }
    }

    public static IEnumerable<ItemRef> GetTypeReferences(DataType dataType, ReferencedItemsManager context)
    {
        if (dataType.GetBaseDataType() is not PgDataType.Custom custom)
        {
            yield break;
        }

        ObjectIdentifier name = custom.Name;
        ObjectHandle typeHandle = ObjectHandle.Create(name, context.NameHandling, PgNameScopes.Type);

        // Multiranges are created implicitly by their range type.
        if (context.Definition is PgDefinition definition
            && definition.TypeIdentities.TryGetValue(typeHandle, out PgTypeIdentity? identity) && identity.Owner is { } owner)
        {
            name = owner;
            typeHandle = ObjectHandle.Create(name, context.NameHandling, PgNameScopes.Type);
        }

        ItemType type = ItemType.Type;
        ObjectHandle? handle = null;
        if (context.Definition?.GetObjectType(typeHandle) == ObjectType.Type)
        {
            handle = typeHandle;
        }
        else
        {
            ObjectHandle relationHandle = ObjectHandle.Create(name, context.NameHandling);
            ItemType? relationType = context.Definition?.GetObjectType(relationHandle) switch
            {
                ObjectType.Table => ItemType.Table,
                ObjectType.View or ObjectType.MaterializedView => ItemType.View,
                ObjectType.Sequence => ItemType.Sequence,
                _ => null
            };
            if (relationType is { } found)
            {
                type = found;
                handle = relationHandle;
            }
        }
        if (context.CreateResolvedObjectRef(type, name.ToObjectName(2), handle) is { } reference)
        {
            yield return reference;
        }
    }

    public static IEnumerable<ItemRef> GetTypeReferences(FunctionReturn returnType, ReferencedItemsManager context)
    {
        return returnType switch
        {
            FunctionReturn.DataTypeReturn result => GetTypeReferences(result.DataType, context),
            FunctionReturn.SetOf set => GetTypeReferences(set.ReturnType, context),
            FunctionReturn.Table table => table.Columns.SelectMany(column => GetTypeReferences(column.DataType, context)),
            _ => []
        };
    }

    /// <summary>
    /// Creates a reference to a routine whose overload was selected during construction.
    /// </summary>
    public static ItemRef? CreateRoutineRef(ObjectName name, ObjectHandle key, ItemType unresolvedType,
        ReferencedItemsManager context)
    {
        ItemType? type = context.Definition?.GetObjectType(key) switch
        {
            ObjectType.Function => ItemType.Function,
            ObjectType.Procedure => ItemType.Procedure,
            _ => null
        };
        return context.CreateResolvedObjectRef(type ?? unresolvedType, name, type == null ? null : key);
    }

    public static ItemRef? CreateSupportFunctionRef(PgTypeSupportFunction function, SchemaIdentifier ownerSchema,
        ReferencedItemsManager context)
    {
        if (function.Parameters is not { } parameters)
        {
            return context.CreateFunctionOrProcRef(function.Name);
        }
        ObjectHandle key = ObjectHandle.Create(function.Name.Values, ownerSchema, context.NameHandling, parameters: parameters);
        // Construction binds support functions to either a declared function or a catalog built-in.
        return CreateRoutineRef(function.Name, key, ItemType.BuiltInFunction, context);
    }
}
