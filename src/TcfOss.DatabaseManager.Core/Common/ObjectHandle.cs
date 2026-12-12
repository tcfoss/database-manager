using System.Diagnostics;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Core.Common;

/// <summary>
/// Represents a handle to a database object, consisting of catalog, schema, name, an optional name scope,
/// and an optional parameter list. This is used as a key in dictionaries. It should be instantiated
/// in the correct case (or *a* correct case) for the SQL dialect.
/// </summary>
/// <param name="Catalog"></param>
/// <param name="Schema"></param>
/// <param name="Name"></param>
/// <param name="NameScope">An ordinal, provider-defined naming scope, not an SQL schema or identifier.</param>
/// <param name="Parameters">Disambiguating parameters (e.g. Postgres routine type signature).</param>
[DebuggerDisplay("{ToString(),nq} [{NameScope}]")]
public readonly record struct ObjectHandle(string Catalog, string Schema, string Name, string? NameScope = null,
    ValueArray<string>? Parameters = null)
    : IComparable<ObjectHandle>
{
    public override string ToString()
    {
        string name = $"{Catalog}.{Schema}.{Name}";
        return Parameters is { } types ? $"{name}({string.Join(", ", types)})" : name;
    }

    public static ObjectHandle Create(ObjectIdentifier identifier, NameHandling nameHandling, string? nameScope = null,
        ValueArray<string>? parameters = null)
    {
        return new ObjectHandle(
            Handle.GetNamePart(identifier.Schema.Catalog, nameHandling),
            Handle.GetNamePart(identifier.Schema, nameHandling),
            Handle.GetNamePart(identifier, nameHandling),
            nameScope,
            parameters);
    }

    public static ObjectHandle Create(SqlValueList<Identifier> name, SchemaIdentifier schema, NameHandling nameHandling, string? nameScope = null,
        ValueArray<string>? parameters = null)
    {
        if (name.Count == 3)
        {
            return new ObjectHandle(
                Handle.GetNamePart(name[0], nameHandling),
                Handle.GetNamePart(name[1], nameHandling),
                Handle.GetNamePart(name[2], nameHandling),
                nameScope,
                parameters);
        }
        if (name.Count == 2)
        {
            return new ObjectHandle(
                Handle.GetNamePart(schema.Catalog, nameHandling),
                Handle.GetNamePart(name[0], nameHandling),
                Handle.GetNamePart(name[1], nameHandling),
                nameScope,
                parameters);
        }
        if (name.Count == 1)
        {
            return new ObjectHandle(
                Handle.GetNamePart(schema.Catalog, nameHandling),
                Handle.GetNamePart(schema, nameHandling),
                Handle.GetNamePart(name[0], nameHandling),
                nameScope,
                parameters);
        }
        throw new IdentifierMismatchException.IdentifierLengthException("object", 3, name.Count, name.Select(n => n.Name));
    }

    public static ObjectHandle Create(ObjectName name, SchemaIdentifier schema, NameHandling nameHandling, string? nameScope = null,
        ValueArray<string>? parameters = null)
    {
        return Create(name.Values, schema, nameHandling, nameScope, parameters);
    }

    public int CompareTo(ObjectHandle other)
    {
        int catalogComp = string.Compare(Catalog, other.Catalog, StringComparison.Ordinal);
        if (catalogComp != 0)
        {
            return catalogComp;
        }
        int schemaComp = string.Compare(Schema, other.Schema, StringComparison.Ordinal);
        if (schemaComp != 0)
        {
            return schemaComp;
        }
        int nameComp = string.Compare(Name, other.Name, StringComparison.Ordinal);
        if (nameComp != 0)
        {
            return nameComp;
        }
        int scopeComp = string.Compare(NameScope, other.NameScope, StringComparison.Ordinal);
        if (scopeComp != 0)
        {
            return scopeComp;
        }
        if (Parameters is not { } types)
        {
            return other.Parameters.HasValue ? -1 : 0;
        }
        if (other.Parameters is not { } otherTypes)
        {
            return 1;
        }
        for (int i = 0; i < Math.Min(types.Count, otherTypes.Count); i++)
        {
            int typeComp = string.Compare(types[i], otherTypes[i], StringComparison.Ordinal);
            if (typeComp != 0)
            {
                return typeComp;
            }
        }
        return types.Count.CompareTo(otherTypes.Count);
    }

    public static bool operator <(ObjectHandle left, ObjectHandle right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(ObjectHandle left, ObjectHandle right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(ObjectHandle left, ObjectHandle right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(ObjectHandle left, ObjectHandle right)
    {
        return left.CompareTo(right) >= 0;
    }
}
