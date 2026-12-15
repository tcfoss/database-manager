namespace TcfOss.DatabaseManager.Core.StatementAnalysis;

/// <summary>
/// When a referenced name is bound by the database engine.
/// </summary>
public enum ReferenceBindingTime
{
    Creation,
    Execution
}
