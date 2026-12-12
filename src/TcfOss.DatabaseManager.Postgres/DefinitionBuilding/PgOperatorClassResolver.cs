using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.Configuration.Attributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using static TcfOss.DatabaseManager.Postgres.Configuration.PgOperatorClassCatalog;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

internal sealed class PgOperatorClassResolver(PgConfig config, DatabaseObjectDict<PgCustomType> declarations)
{
    private readonly PgConfig _config = config;
    private readonly DatabaseObjectDict<PgCustomType> _declarations = declarations;

    private static readonly Dictionary<DataType, SchemaQualifiedName> s_builtInNames = PgBuiltInTypes.ByCatalogName
        .ToDictionary(
            entry => PgRoutineIdentityBuilder.NormalizeIdentityType(entry.Value),
            entry => new SchemaQualifiedName("pg_catalog", entry.Key));

    private readonly ILookup<string, OperatorClass> _classes = config.ServerDefaults.OperatorClasses.Classes.ToLookup(entry => entry.AccessMethod);
    private readonly Dictionary<SchemaQualifiedName, CatalogType> _types = config.ServerDefaults.OperatorClasses.Types.ToDictionary(entry => entry.Name);
    private readonly HashSet<BinaryCast> _binaryCasts = [.. config.ServerDefaults.OperatorClasses.BinaryCasts];

    public ObjectName? Resolve(PgPartitionStrategy strategy, DataType type, ObjectName? explicitName)
    {
        IEnumerable<OperatorClass> classes = _classes[strategy == PgPartitionStrategy.Hash ? "hash" : "btree"];
        TypeInfo source = GetTypeInfo(type);
        TypeInfo baseType = source.BaseType ?? source;
        OperatorClass? result;
        if (explicitName != null)
        {
            result = FindNamedClass(classes, explicitName);
            if (result != null && result.InputType != source.Name && !IsBinaryCoercible(baseType, result.InputType))
            {
                result = null;
            }
        }
        else
        {
            result = FindDefaultClass(classes, baseType);
        }
        return result == null ? null : new ObjectName(
            [new Identifier(result.Name.Schema, _config.QuoteStyle), new Identifier(result.Name.Name, _config.QuoteStyle)]);
    }

    private OperatorClass? FindNamedClass(IEnumerable<OperatorClass> classes, ObjectName name)
    {
        string Part(int index)
        {
            return Handle.GetNamePart(name.Values[index], _config.NameHandling);
        }

        if (name.Values.Count == 2 || name.Values.Count == 3 && Part(0) == _config.CatalogName)
        {
            return classes.SingleOrDefault(entry => entry.Name == new SchemaQualifiedName(Part(name.Values.Count - 2), Part(name.Values.Count - 1)));
        }
        if (name.Values.Count != 1)
        {
            return null;
        }
        IEnumerable<string> searchPath = _config.SearchPath.Select(schema => Handle.GetNamePart(schema, _config.NameHandling));
        if (!searchPath.Contains("pg_catalog", StringComparer.Ordinal))
        {
            searchPath = searchPath.Prepend("pg_catalog");
        }
        foreach (string schema in searchPath)
        {
            // PostgreSQL skips the session's temporary namespace for unqualified operator classes.
            if (schema != "pg_temp" && classes.SingleOrDefault(entry => entry.Name == new SchemaQualifiedName(schema, Part(0))) is { } match)
            {
                return match;
            }
        }
        return null;
    }

    private OperatorClass? FindDefaultClass(IEnumerable<OperatorClass> classes, TypeInfo type)
    {
        OperatorClass[] defaults = [.. classes.Where(entry => entry.IsDefault)];
        if (defaults.SingleOrDefault(entry => entry.InputType == type.Name) is { } exact)
        {
            return exact;
        }
        OperatorClass[] compatible = [.. defaults.Where(entry => IsBinaryCoercible(type, entry.InputType))];
        OperatorClass[] preferred = [.. compatible.Where(entry => _types.TryGetValue(entry.InputType, out CatalogType? target)
            && target.IsPreferred && target.Category == type.Category)];
        return preferred.Length == 0 ? compatible is [var only] ? only : null
            : preferred is [var best] ? best : null;
    }

    private bool IsBinaryCoercible(TypeInfo source, SchemaQualifiedName target)
    {
        if (source.Name == target || source.Name is { } name && _binaryCasts.Contains(new BinaryCast(name, target)))
        {
            return true;
        }
        return target.Schema == "pg_catalog" && (target.Name switch
        {
            "any" or "anyelement" or "anycompatible" => true,
            "anyarray" or "anycompatiblearray" => source.IsArray,
            "anynonarray" or "anycompatiblenonarray" => !source.IsArray,
            "anyenum" => source.Kind == TypeKind.Enum,
            "anyrange" or "anycompatiblerange" => source.Kind == TypeKind.Range,
            "anymultirange" or "anycompatiblemultirange" => source.Kind == TypeKind.Multirange,
            "record" => source.Kind == TypeKind.Composite,
            "_record" => source.IsCompositeArray,
            _ => false
        });
    }

    private TypeInfo GetTypeInfo(DataType type)
    {
        if (type is PgDataType.Array array)
        {
            DataType elementType = array.GetBaseDataType();
            TypeInfo element = GetTypeInfo(elementType);
            SchemaQualifiedName? arrayName = element.Name is { } name && _types.TryGetValue(name, out CatalogType? metadata)
                ? metadata.ArrayType : null;
            arrayName ??= GetBuiltInName(new PgDataType.Array(elementType));
            return new TypeInfo(arrayName, TypeKind.Base, TypeCategory.Array,
                IsArray: true, IsCompositeArray: element.Kind == TypeKind.Composite);
        }

        if (type is not PgDataType.Custom custom)
        {
            return GetTypeInfo(GetBuiltInName(type));
        }

        var customName = new SchemaQualifiedName(custom.Name.Schema.Name, custom.Name.Name);
        if (!_declarations.TryGetValue(ObjectHandle.Create(custom.Name, _config.NameHandling, PgNameScopes.Type), out PgCustomType? declaration))
        {
            return GetTypeInfo(customName);
        }

        if (declaration is PgCustomType.Domain domain)
        {
            TypeInfo baseType = GetTypeInfo(domain.BaseType);
            return new TypeInfo(customName, TypeKind.Domain, null, BaseType: baseType.BaseType ?? baseType);
        }

        string kind = declaration switch
        {
            PgCustomType.Enumerated => TypeKind.Enum,
            PgCustomType.Range => TypeKind.Range,
            PgCustomType.Composite => TypeKind.Composite,
            _ => TypeKind.Base
        };
        return new TypeInfo(customName, kind, GetTypeInfo(customName).Category);
    }

    private TypeInfo GetTypeInfo(SchemaQualifiedName? name)
    {
        if (name is not { } qualifiedName || !_types.TryGetValue(qualifiedName, out CatalogType? metadata))
        {
            return new TypeInfo(name, null, null);
        }
        TypeInfo? baseType = null;
        if (metadata.BaseType is { } parent)
        {
            TypeInfo parentType = GetTypeInfo(parent);
            baseType = parentType.BaseType ?? parentType;
        }
        return new TypeInfo(name, metadata.Kind, metadata.Category, metadata.ArrayElement != null,
            metadata.ArrayElement is { } element && _types.TryGetValue(element, out CatalogType? elementType)
                && elementType.Kind == TypeKind.Composite,
            baseType);
    }

    private static SchemaQualifiedName? GetBuiltInName(DataType type)
    {
        return s_builtInNames.TryGetValue(PgRoutineIdentityBuilder.NormalizeIdentityType(type), out SchemaQualifiedName name) ? name : null;
    }

    private sealed record TypeInfo(SchemaQualifiedName? Name, string? Kind, string? Category,
        bool IsArray = false, bool IsCompositeArray = false, TypeInfo? BaseType = null);
}
