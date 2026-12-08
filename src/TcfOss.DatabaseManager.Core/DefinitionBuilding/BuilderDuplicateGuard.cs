using System.Diagnostics.CodeAnalysis;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;

namespace TcfOss.DatabaseManager.Core.DefinitionBuilding;

public class BuilderDuplicateGuard(string objectType, Identifier targetName, Func<Identifier, Identifier>? idTransform = null)
{
    private readonly HashSet<string> _seen = [];
    private readonly string _objectType = objectType;
    private readonly Identifier _targetName = targetName;
    private readonly Func<Identifier, Identifier> _idTransform = idTransform ?? (id => id);

    public bool Add([NotNullWhen(false)] string? key)
    {
        if (key == null)
        {
            return true;
        }
        return _seen.Add(key);
    }

    public void AddGuarded(string? key, SourceRef? sourceRef, Identifier? targetName = null)
    {
        if (!Add(key))
        {
            throw new SqlSyntaxException.SpecifiedMoreThanOnce(key, _objectType, targetName != null ? _idTransform(targetName) : _targetName, sourceRef);
        }
    }

    public void AddGuarded(IHaveDuplicateCheckKey item, SourceRef? sourceRef, Identifier? targetName = null)
    {
        AddGuarded(item.DuplicateCheckKey, sourceRef, targetName);
    }

    public bool Contains(string key)
    {
        return _seen.Contains(key);
    }

    public int Count => _seen.Count;
}
