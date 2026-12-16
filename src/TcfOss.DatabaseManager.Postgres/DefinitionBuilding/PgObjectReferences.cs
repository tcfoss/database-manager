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

    /// <summary>
    /// Resolves a type name that canonical construction left unresolved, such as an expression's cast target.
    /// </summary>
    public static TypeResolution? ResolveType(PgDefinition definition, IEnumerable<ObjectHandle> candidates,
        NameHandling nameHandling)
    {
        foreach (ObjectHandle candidate in candidates)
        {
            if (candidate.Schema == "pg_catalog" && PgBuiltInTypes.IsCatalogTypeName(candidate.Name))
            {
                return new TypeResolution.BuiltIn();
            }

            ObjectHandle typeHandle = candidate with { NameScope = PgNameScopes.Type };
            ObjectHandle relationHandle = candidate with { NameScope = null };
            // View row types are not in the stored type identity map.
            ObjectIdentifier? typeName =
                (definition.TypeIdentities.GetValueOrDefault(typeHandle)?.DataType.GetBaseDataType() as PgDataType.Custom)?.Name
                ?? definition.CustomTypes.GetValueOrDefault(typeHandle)?.Name
                ?? definition.Views.GetValueOrDefault(relationHandle)?.Name
                ?? definition.MaterializedViews.GetValueOrDefault(relationHandle)?.Name
                ?? definition.Tables.GetValueOrDefault(relationHandle)?.Name;
            if (typeName != null
                && ResolveCustomType(typeName, definition, nameHandling) is (ItemType type, ObjectName resolvedName, { } handle))
            {
                return new TypeResolution.Found(type, resolvedName, handle);
            }
        }
        return null;
    }

    public static CollationResolution ResolveCollation(PgDefinition definition, ObjectName name, IEnumerable<ObjectHandle> candidates)
    {
        foreach (ObjectHandle candidate in candidates)
        {
            ObjectHandle collationHandle = candidate with { NameScope = PgNameScopes.Collation };
            if (definition.Collations.TryGetValue(collationHandle, out PgCollation? collation))
            {
                return new CollationResolution.Found(collation.Name.ToObjectName(2), collationHandle);
            }
            if (candidate.Schema == "pg_catalog"
                && (name.Values.Count > 1 || IsCatalogProvidedCollation(candidate.Name)))
            {
                return new CollationResolution.BuiltIn();
            }
        }
        return new CollationResolution.Unresolved();
    }

    private static bool IsCatalogProvidedCollation(string name)
    {
        if (name is "default" or "C" or "POSIX" or "ucs_basic" or "unicode" or "pg_c_utf8" or "pg_unicode_fast")
        {
            return true;
        }
        if (name.StartsWith("C.", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("-x-icu", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // PostgreSQL can import operating-system locale names into pg_catalog.
        int separator = name.IndexOf('_');
        if (separator is not (2 or 3) || name.Length < separator + 3)
        {
            return false;
        }

        int regionEnd = name.IndexOfAny(['.', '@'], separator + 1);
        if (regionEnd < 0)
        {
            regionEnd = name.Length;
        }
        int regionLength = regionEnd - separator - 1;
        return regionLength is 2 or 3 && name.AsSpan(separator + 1, regionLength).ToString().All(char.IsLetter);
    }

    public static IEnumerable<ItemRef> GetTypeReferences(DataType dataType, ReferencedItemsManager context)
    {
        if (dataType.GetBaseDataType() is not PgDataType.Custom custom)
        {
            yield break;
        }

        (ItemType type, ObjectName name, ObjectHandle? handle) = ResolveCustomType(custom.Name, context.Definition, context.NameHandling);
        if (context.CreateResolvedObjectRef(type, name, handle) is { } reference)
        {
            yield return reference;
        }
    }

    private static (ItemType Type, ObjectName Name, ObjectHandle? Handle) ResolveCustomType(ObjectIdentifier name,
        IHaveObjects? definition, NameHandling nameHandling)
    {
        ObjectHandle typeHandle = ObjectHandle.Create(name, nameHandling, PgNameScopes.Type);

        // Multiranges are created implicitly by their range type.
        if (definition is PgDefinition pgDefinition
            && pgDefinition.TypeIdentities.TryGetValue(typeHandle, out PgTypeIdentity? identity) && identity.Owner is { } owner)
        {
            name = owner;
            typeHandle = ObjectHandle.Create(name, nameHandling, PgNameScopes.Type);
        }

        if (definition?.GetObjectType(typeHandle) == ObjectType.Type)
        {
            return (ItemType.Type, name.ToObjectName(2), typeHandle);
        }

        ObjectHandle relationHandle = ObjectHandle.Create(name, nameHandling);
        ItemType? relationType = definition?.GetObjectType(relationHandle) switch
        {
            ObjectType.Table => ItemType.Table,
            ObjectType.View or ObjectType.MaterializedView => ItemType.View,
            ObjectType.Sequence => ItemType.Sequence,
            _ => null
        };
        return relationType is { } found
            ? (found, name.ToObjectName(2), relationHandle)
            : (ItemType.Type, name.ToObjectName(2), null);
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
