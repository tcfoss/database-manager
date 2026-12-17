using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.Expressions.Components;

namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

// Interface also provided for library usage
// ReSharper disable UnusedMemberInSuper.Global
public interface IHaveObjects
{
    public ObjectType? GetObjectType(ObjectHandle handle);
    public ObjectType? GetObjectType(SqlValueList<Identifier> name, SchemaIdentifier activeSchema, NameHandling nameHandling);

    /// <summary>
    /// Resolves a data type name against search-path candidates, in order. Returns null when the name is not found.
    /// </summary>
    public TypeResolution? ResolveType(ObjectName name, IEnumerable<ObjectHandle> candidates, NameHandling nameHandling)
    {
        foreach (ObjectHandle candidate in candidates)
        {
            if (GetObjectType(candidate) == ObjectType.Type)
            {
                return new TypeResolution.Found(ItemType.Type, name, candidate);
            }
        }
        return null;
    }

    /// <summary>
    /// Resolves a collation name against search-path candidates, in order. Returns null when collation analysis is unsupported.
    /// </summary>
    public CollationResolution? ResolveCollation(ObjectName name, IEnumerable<ObjectHandle> candidates)
    {
        return null;
    }

    /// <summary>
    /// Returns the keys of all routines with the given name, ignoring <see cref="ObjectHandle.Parameters"/>.
    /// </summary>
    public IEnumerable<ObjectHandle> GetRoutineOverloads(ObjectHandle name)
    {
        return GetObjectType(name) is ObjectType.Function or ObjectType.Procedure ? [name] : [];
    }

    /// <summary>
    /// Narrows visible routine overloads to those that can accept a call's arguments, and selects the bound overload
    /// when it is known. By default, every visible overload is a candidate and only a sole overload is selected.
    /// </summary>
    public RoutineCallSelection SelectRoutineCallCandidates(IReadOnlyList<ObjectHandle> visibleOverloads,
        FunctionArguments arguments, bool procedureCall, ReferencedItemsManager context)
    {
        return RoutineCallSelection.FromCandidates(visibleOverloads);
    }
}
