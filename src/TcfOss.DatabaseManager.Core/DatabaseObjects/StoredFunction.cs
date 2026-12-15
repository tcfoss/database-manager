using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;

namespace TcfOss.DatabaseManager.Core.DatabaseObjects;

public abstract record StoredFunction<TParam>(
    ObjectIdentifier Name,
    SqlValueList<TParam> Parameters,
    FunctionReturn ReturnType,
    Statement Body)
    : IDatabaseObject<CreateFunction>
    where TParam : RoutineParameter, IEquatable<TParam>
{
    public ObjectType ObjectType => ObjectType.Function;

    public string? RawBodyText { get; init; }

    public Statement? NormalizedBody { get; init; }

    public virtual ObjectHandle GetHandle(NameHandling nameHandling)
    {
        return ObjectHandle.Create(Name, nameHandling);
    }

    public virtual bool Equals(StoredFunction<TParam>? other)
    {
        if (other == null)
        {
            return false;
        }

        // `RawBodyText` is excluded from the equality contract.
        return Name == other.Name
            && Parameters.Equals(other.Parameters)
            && ReturnType == other.ReturnType
            && (NormalizedBody ?? Body) == (other.NormalizedBody ?? other.Body);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Name, Parameters, ReturnType, NormalizedBody ?? Body);
    }

    public abstract CreateFunction ToCreateStatement(bool includeSchema, DifferFormatManager? manager = null);

    public virtual IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        foreach (ItemRef item in Body.GetReferencedItems(context))
        {
            yield return item;
        }
    }
}
