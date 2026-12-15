using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;

namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

// Interface also provided for library usage
// ReSharper disable UnusedMemberInSuper.Global
public interface IHaveObjects
{
    public ObjectType? GetObjectType(ObjectHandle handle);
    public ObjectType? GetObjectType(SqlValueList<Identifier> name, SchemaIdentifier activeSchema, NameHandling nameHandling);

    /// <summary>
    /// Returns the keys of all routines with the given name, ignoring <see cref="ObjectHandle.Parameters"/>.
    /// </summary>
    public IEnumerable<ObjectHandle> GetRoutineOverloads(ObjectHandle name)
    {
        return GetObjectType(name) is ObjectType.Function or ObjectType.Procedure ? [name] : [];
    }
}
