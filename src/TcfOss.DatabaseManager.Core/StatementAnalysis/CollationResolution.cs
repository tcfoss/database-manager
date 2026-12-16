using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

/// <summary>The provider's interpretation of a collation name.</summary>
public closed record CollationResolution
{
    /// <summary>A collation provided by the database system, which never creates a dependency.</summary>
    public sealed record BuiltIn : CollationResolution;

    /// <summary>A collation declared in the current definition.</summary>
    public sealed record Found(ObjectName Name, ObjectHandle Handle) : CollationResolution;

    /// <summary>A collation name that could not be resolved against the definition or catalog.</summary>
    public sealed record Unresolved : CollationResolution;
}
