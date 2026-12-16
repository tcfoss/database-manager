namespace TcfOss.DatabaseManager.Core.BuiltIn;

public interface IFunctionNameProvider
{
    public bool IsBuiltInFunction(string name);
    public bool IsReservedKeyword(string name);

    /// <summary>
    /// Whether an unquoted, unqualified call with this name is a grammar construct that never resolves to a
    /// declared routine.
    /// </summary>
    public bool IsKeywordFunction(string name) => false;

    /// <summary>
    /// Whether the normalized schema name is the system catalog, whose routines are all built in.
    /// </summary>
    public bool IsCatalogSchema(string schema) => false;

    /// <summary>
    /// Whether recognized built-in names win over declared routines for unqualified calls. When false, visible
    /// declared overloads are checked first and name-based recognition is only a fallback.
    /// </summary>
    public bool BuiltInNamesTakePrecedence => true;
}
