namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

/// <summary>
/// Content whose references cannot be determined statically.
/// </summary>
public enum UnanalyzedContentKind
{
    DynamicSql,
    OpaqueBody
}
