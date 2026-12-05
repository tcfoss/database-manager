using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgTypeResolutionManager
{
    private readonly PgConfig _config;
    private readonly Dictionary<ObjectHandle, PgTypeIdentity> _identities;
    private readonly Dictionary<ObjectHandle, ObjectIdentifier> _multiranges;
    private readonly HashSet<ObjectHandle> _shells;

    public IReadOnlyDictionary<ObjectHandle, PgTypeIdentity> TypeIdentities => _identities;

    public PgTypeResolutionManager(
        PgConfig config,
        Dictionary<ObjectHandle, ObjectIdentifier> tableNames,
        Dictionary<ObjectHandle, Declaration<CreateType>> typeDeclarations,
        Dictionary<ObjectHandle, Declaration<CreateDomain>> domainDeclarations,
        INormalizeComponents componentNormalizer,
        SourceManager sources)
    {
        _config = config;
        Dictionary<ObjectHandle, PgTypeIdentity> identities = [];

        foreach ((ObjectHandle handle, ObjectIdentifier name) in tableNames)
        {
            identities.Add(handle, new PgTypeIdentity(name, new PgDataType.Custom(name)));
        }
        foreach ((ObjectHandle handle, Declaration<CreateDomain> domainDeclaration) in domainDeclarations)
        {
            identities.Add(handle, new PgTypeIdentity(domainDeclaration.Name, new PgDataType.Custom(domainDeclaration.Name)));
        }
        foreach ((ObjectHandle handle, Declaration<CreateType> typeDeclaration) in typeDeclarations)
        {
            identities.Add(handle, new PgTypeIdentity(typeDeclaration.Name, new PgDataType.Custom(typeDeclaration.Name)));
        }
        _identities = identities;

        foreach ((ObjectHandle handle, PgTypeIdentity identity) in identities)
        {
            if (config.TryGetBuiltInType(handle, out _))
            {
                throw new SqlSyntaxException.DuplicateObject(identity.Name, sources.GetSourceRef(handle));
            }
        }

        var builder = new PgTypeIdentityBuilder(config, identities, componentNormalizer, sources);

        HashSet<ObjectHandle> shells = [];
        Dictionary<ObjectHandle, ObjectIdentifier> multiranges = [];

        foreach ((ObjectHandle typeHandle, Declaration<CreateType> typeDeclaration) in typeDeclarations)
        {
            if (typeDeclaration.Statement is CreateType.PgShell)
            {
                shells.Add(typeHandle);
            }
            else if (typeDeclaration.Statement is CreateType.PgRange range)
            {
                multiranges.Add(typeHandle, builder.AddMultirange(GetName(typeHandle), range, typeDeclaration.SourceRef));
            }
        }
        builder.AddArrays(shells);
        _shells = shells;
        _multiranges = multiranges;
    }

    public ObjectIdentifier GetName(ObjectHandle handle)
    {
        return _identities[handle].Name;
    }

    public ObjectIdentifier GetMultirangeName(ObjectIdentifier rangeName)
    {
        return _multiranges[ObjectHandle.Create(rangeName, _config.NameHandling, PgNameScopes.Type)];
    }

    public DataType Resolve(DataTypeReference reference, SchemaIdentifier activeSchema, SourceRef? sourceRef = null)
    {
        if (reference is DataTypeReference.Array array)
        {
            DataTypeReference elementReference = array.ElementType;
            while (elementReference is DataTypeReference.Array nested)
            {
                elementReference = nested.ElementType;
            }
            DataType element = Resolve(elementReference, activeSchema, sourceRef);
            if (element is PgDataType.Array
                || (element is PgDataType.PseudoType pseudo && !SupportsArrayType(pseudo.Type))
                || (element is PgDataType.Custom custom && _shells.Contains(ObjectHandle.Create(custom.Name, _config.NameHandling, PgNameScopes.Type))))
            {
                if (elementReference is DataTypeReference.Named arrayElement)
                {
                    throw TypeNotFound(arrayElement, activeSchema, sourceRef);
                }
                throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", array.ToSql(), sourceRef);
            }
            return new PgDataType.Array(element);
        }
        if (reference is DataTypeReference.BuiltIn builtIn)
        {
            if (builtIn.DataType is PgDataType.Array && GetArrayElementType(builtIn.DataType) is PgDataType.PseudoType pseudo
                && !SupportsArrayType(pseudo.Type))
            {
                throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", reference.ToSql(), sourceRef);
            }
            return builtIn.DataType;
        }
        if (reference is DataTypeReference.PgPseudoType pseudoType)
        {
            return new PgDataType.PseudoType(pseudoType.Type);
        }
        if (reference is DataTypeReference.PgTypeOf typeOf)
        {
            return new PgDataType.PgTypeOf(typeOf.Name);
        }

        var named = (DataTypeReference.Named)reference;
        foreach (SchemaIdentifier schema in GetCandidateSchemas(named.Name, activeSchema))
        {
            ObjectHandle handle = ObjectHandle.Create(named.Name, schema, _config.NameHandling, PgNameScopes.Type);
            if (_identities.TryGetValue(handle, out PgTypeIdentity? identity))
            {
                return identity.DataType;
            }
            if (_config.TryGetBuiltInType(handle, out DataType? builtInType))
            {
                return builtInType;
            }
        }

        throw TypeNotFound(named, activeSchema, sourceRef);
    }

    public DataType ResolveStoredType(DataTypeReference reference, ObjectIdentifier owner, SourceRef? sourceRef = null)
    {
        DataType dataType = Resolve(reference, owner.Schema, sourceRef);
        if (GetArrayElementType(dataType) is PgDataType.PseudoType)
        {
            throw new DefinitionException.PseudoTypeInStoredDefinition(dataType, owner, sourceRef);
        }
        return dataType;
    }

    private static DataType GetArrayElementType(DataType type)
    {
        while (type is PgDataType.Array array)
        {
            type = array.ElementType;
        }
        return type;
    }

    private static bool SupportsArrayType(PgPseudoType type)
    {
        return type.Kind is PgPseudoType.ValueKind.Record or PgPseudoType.ValueKind.CString;
    }

    public void ValidateDependencies(PgDefinition definition, SourceManager sources)
    {
        var dependencies = _identities.Keys.ToDictionary(handle => handle, _ => new HashSet<ObjectHandle>());
        foreach ((ObjectHandle handle, PgTypeIdentity identity) in _identities)
        {
            if (identity.Owner != null)
            {
                dependencies[handle].Add(ObjectHandle.Create(identity.Owner, _config.NameHandling, PgNameScopes.Type));
            }
        }
        foreach (KeyValuePair<ObjectHandle, PgCustomType> type in definition.CustomTypes)
        {
            IEnumerable<DataType> references = type.Value switch
            {
                PgCustomType.Domain domain => [domain.BaseType],
                PgCustomType.Composite composite => composite.Attributes.Select(field => field.DataType),
                PgCustomType.Range range => [range.Subtype],
                PgCustomType.Base baseType => new[] { baseType.Options.Like, baseType.Options.Element }.OfType<DataType>(),
                _ => []
            };
            AddDependencies(type.Key, references);
        }
        foreach (KeyValuePair<ObjectHandle, PgTable> table in definition.Tables)
        {
            AddDependencies(table.Key with { NameScope = PgNameScopes.Type }, table.Value.Columns.Select(column => column.DataType));
        }

        var dependents = _identities.Keys.ToDictionary(handle => handle, _ => new List<ObjectHandle>());
        foreach (KeyValuePair<ObjectHandle, HashSet<ObjectHandle>> entry in dependencies)
        {
            foreach (ObjectHandle dependency in entry.Value)
            {
                dependents[dependency].Add(entry.Key);
            }
        }
        var remaining = dependencies.ToDictionary(entry => entry.Key, entry => entry.Value.Count);
        var ready = new Queue<ObjectHandle>(remaining.Where(entry => entry.Value == 0).Select(entry => entry.Key));
        while (ready.TryDequeue(out ObjectHandle next))
        {
            remaining.Remove(next);
            foreach (ObjectHandle dependent in dependents[next])
            {
                remaining[dependent]--;
                if (remaining[dependent] == 0)
                {
                    ready.Enqueue(dependent);
                }
            }
        }
        if (remaining.Count == 0)
        {
            return;
        }

        ObjectHandle current = remaining.Keys.First();
        var path = new List<ObjectHandle>();
        var positions = new Dictionary<ObjectHandle, int>();
        while (!positions.ContainsKey(current))
        {
            positions.Add(current, path.Count);
            path.Add(current);
            current = dependencies[current].First(remaining.ContainsKey);
        }
        ObjectIdentifier[] cycle = [.. path.Skip(positions[current]).Append(current).Select(handle => _identities[handle].Name)];
        throw new SqlSyntaxException.CyclicTypeDependency(cycle, sources.GetSourceRef(current));

        void AddDependencies(ObjectHandle owner, IEnumerable<DataType> references)
        {
            foreach (DataType reference in references)
            {
                DataType elementType = GetArrayElementType(reference);
                if (elementType is PgDataType.Custom custom)
                {
                    dependencies[owner].Add(ObjectHandle.Create(custom.Name, _config.NameHandling, PgNameScopes.Type));
                }

            }
        }
    }

    private SqlSyntaxException.TypeNotFound TypeNotFound(DataTypeReference.Named reference, SchemaIdentifier activeSchema, SourceRef? sourceRef)
    {
        SourceRef? location = reference.Name.Source;
        if (location != null && sourceRef != null)
        {
            location = location.Value with { SourceId = sourceRef.Value.SourceId };
        }
        SchemaIdentifier[] searchedSchemas = [.. GetCandidateSchemas(reference.Name, activeSchema)];
        return new SqlSyntaxException.TypeNotFound(reference.Name, searchedSchemas, location ?? sourceRef);
    }

    private IEnumerable<SchemaIdentifier> GetCandidateSchemas(ObjectName name, SchemaIdentifier activeSchema)
    {
        if (name.Values.Count == 1
            && !_config.SearchPath.Any(schema => Handle.GetNamePart(schema, _config.NameHandling) == "pg_catalog"))
        {
            yield return new SchemaIdentifier("pg_catalog", activeSchema.Catalog);
        }
        foreach (SchemaIdentifier schema in _config.GetCandidateSchemas(name, activeSchema))
        {
            yield return schema;
        }
    }
}
