using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>
/// Decides which objects in a <see cref="PgDbSnapshot"/> the definition manages.
/// </summary>
/// <remarks>
/// An object is managed when it is in a configured schema, was created after the system
/// objects (OID at least <see cref="FirstNormalObjectId"/>), is neither an extension member nor
/// created implicitly by PostgreSQL (such as an array type, a table's row type, or a range
/// constructor), and its stored name is not excluded for its schema. Extension members are
/// external prerequisites.
/// </remarks>
public sealed class PgObjectScope
{
    /// <summary>The first OID PostgreSQL assigns to objects created after <c>initdb</c>.</summary>
    public const uint FirstNormalObjectId = 16384;

    private const char ExtensionDependency = 'e';
    private const char ImplicitDependency = 'i';

    private readonly Dictionary<uint, string> _schemaNames;
    private readonly Dictionary<string, HashSet<string>> _excludedNames;
    private readonly HashSet<(uint ClassId, uint ObjectId)> _extensionMembers;
    private readonly HashSet<(uint ClassId, uint ObjectId)> _implicitObjects;

    /// <param name="snapshot">The rows to scope.</param>
    /// <param name="excludedNamesBySchema">
    /// The stored names of the configured schemas, each with the stored object names excluded
    /// from it.
    /// </param>
    public PgObjectScope(
        PgDbSnapshot snapshot,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> excludedNamesBySchema)
    {
        _excludedNames = excludedNamesBySchema.ToDictionary(
            entry => entry.Key,
            entry => entry.Value.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        _schemaNames = snapshot.SchemasById.Values
            .Where(schema => _excludedNames.ContainsKey(schema.Name))
            .ToDictionary(schema => schema.SchemaId, schema => schema.Name);

        _extensionMembers = [];
        _implicitObjects = [];
        foreach (DependencyEntity dependency in snapshot.DependenciesByObject.Values.SelectMany(rows => rows))
        {
            if (dependency.ObjectSubId != 0)
            {
                continue;
            }

            if (dependency.DependencyKind == ExtensionDependency)
            {
                _extensionMembers.Add((dependency.ObjectClassId, dependency.ObjectId));
            }
            else if (dependency.DependencyKind == ImplicitDependency)
            {
                _implicitObjects.Add((dependency.ObjectClassId, dependency.ObjectId));
            }
        }
    }

    /// <summary>Whether the object belongs to an extension.</summary>
    /// <param name="classId">The OID of the object's system table (see <see cref="PgSystemTableIds"/>).</param>
    public bool IsExtensionMember(uint classId, uint objectId)
    {
        return _extensionMembers.Contains((classId, objectId));
    }

    /// <summary>Whether the definition manages the object.</summary>
    /// <param name="classId">The OID of the object's system table (see <see cref="PgSystemTableIds"/>).</param>
    public bool IsManaged(uint classId, uint objectId, uint schemaId, string name)
    {
        return objectId >= FirstNormalObjectId
            && _schemaNames.TryGetValue(schemaId, out string? schemaName)
            && !_excludedNames[schemaName].Contains(name)
            && !_extensionMembers.Contains((classId, objectId))
            && !_implicitObjects.Contains((classId, objectId));
    }

    /// <summary>
    /// Returns the managed rows, ordered by schema name and then object name, so the result
    /// does not depend on OID assignment. Rows sharing a name, such as routine overloads,
    /// are ordered by OID.
    /// </summary>
    public IReadOnlyList<T> SelectManaged<T>(
        IEnumerable<T> rows,
        uint classId,
        Func<T, uint> getObjectId,
        Func<T, uint> getSchemaId,
        Func<T, string> getName)
    {
        return rows
            .Where(row => IsManaged(classId, getObjectId(row), getSchemaId(row), getName(row)))
            .OrderBy(row => _schemaNames[getSchemaId(row)], StringComparer.Ordinal)
            .ThenBy(getName, StringComparer.Ordinal)
            .ThenBy(getObjectId)
            .ToList();
    }
}
