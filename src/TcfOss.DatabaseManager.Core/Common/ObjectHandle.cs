using System.Diagnostics;
using TcfOss.DatabaseManager.Core.Errors;

namespace TcfOss.DatabaseManager.Core.Common;

/// <summary>
/// Represents a handle to a database object, consisting of catalog, schema, name, and an optional name scope. This is
/// used as a key in dictionaries. It should be instantiated in the correct case (or *a* correct
/// case) for the SQL dialect.
/// </summary>
/// <param name="Catalog"></param>
/// <param name="Schema"></param>
/// <param name="Name"></param>
/// <param name="NameScope">An ordinal, provider-defined naming scope, not an SQL schema or identifier.</param>
[DebuggerDisplay("{Catalog}.{Schema}.{Name} [{NameScope}]")]
public readonly record struct ObjectHandle(string Catalog, string Schema, string Name, string? NameScope = null)
    : IComparable<ObjectHandle>
{
    public override string ToString()
    {
        return $"{Catalog}.{Schema}.{Name}";
    }

    public static ObjectHandle Create(ObjectIdentifier identifier, NameHandling nameHandling, string? nameScope = null)
    {
        return new ObjectHandle(
            Handle.GetNamePart(identifier.Schema.Catalog, nameHandling),
            Handle.GetNamePart(identifier.Schema, nameHandling),
            Handle.GetNamePart(identifier, nameHandling),
            nameScope);
    }

    public static ObjectHandle Create(SqlValueList<Identifier> name, SchemaIdentifier schema, NameHandling nameHandling, string? nameScope = null)
    {
        if (name.Count == 3)
        {
            return new ObjectHandle(
                Handle.GetNamePart(name[0], nameHandling),
                Handle.GetNamePart(name[1], nameHandling),
                Handle.GetNamePart(name[2], nameHandling),
                nameScope);
        }
        if (name.Count == 2)
        {
            return new ObjectHandle(
                Handle.GetNamePart(schema.Catalog, nameHandling),
                Handle.GetNamePart(name[0], nameHandling),
                Handle.GetNamePart(name[1], nameHandling),
                nameScope);
        }
        if (name.Count == 1)
        {
            return new ObjectHandle(
                Handle.GetNamePart(schema.Catalog, nameHandling),
                Handle.GetNamePart(schema, nameHandling),
                Handle.GetNamePart(name[0], nameHandling),
                nameScope);
        }
        throw new IdentifierMismatchException.IdentifierLengthException("object", 3, name.Count, name.Select(n => n.Name));
    }

    public static ObjectHandle Create(ObjectName name, SchemaIdentifier schema, NameHandling nameHandling, string? nameScope = null)
    {
        return Create(name.Values, schema, nameHandling, nameScope);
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
        return string.Compare(NameScope, other.NameScope, StringComparison.Ordinal);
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
