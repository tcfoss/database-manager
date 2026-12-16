using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

/// <summary>
/// The provider's interpretation of a data type name.
/// </summary>
public closed record TypeResolution
{
    /// <summary>
    /// A type provided by the system, which never creates a dependency.
    /// </summary>
    public sealed record BuiltIn : TypeResolution;

    /// <summary>
    /// A type owned by a definition object, such as a custom type or a relation's row type.
    /// </summary>
    public sealed record Found(ItemType ItemType, ObjectName Name, ObjectHandle Handle) : TypeResolution;
}
