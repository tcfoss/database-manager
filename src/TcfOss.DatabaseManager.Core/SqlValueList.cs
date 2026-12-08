using System.Diagnostics;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Core;

/// <summary>
/// A list-like entity implementing value-equality.
/// </summary>
/// <typeparam name="T"></typeparam>
public sealed class SqlValueList<T> : ValueList<T>, IEquatable<SqlValueList<T>>, IWriteSql
    where T : IEquatable<T>?
{
    [DebuggerStepThrough]
    public SqlValueList()
    { }

    [DebuggerStepThrough]
    public SqlValueList(IEnumerable<T> sequence) : base(sequence)
    { }

    [DebuggerStepThrough]
    public SqlValueList(int capacity) : base(capacity)
    { }

    public void ToSql(SqlTextWriter writer)
    {
        for (int i = 0; i < Count; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }
            T item = this[i];
            if (item is IWriteSql sql)
            {
                sql.ToSql(writer);
            }
            else
            {
                writer.Write(item?.ToString());
            }
        }
    }

    public bool Equals(SqlValueList<T>? other)
    {
        return base.Equals(other);
    }

    public static implicit operator T[](SqlValueList<T> list)
    {
        return [.. list];
    }

    public static implicit operator SqlValueList<T>(T[] array)
    {
        return [.. array];
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as SqlValueList<T>);
    }

    public override int GetHashCode()
    {
        return base.GetHashCode();
    }

    public SqlValueList<TNew> Map<TNew>(Func<T, TNew> selector)
        where TNew : IEquatable<TNew>?
    {
        ArgumentNullException.ThrowIfNull(selector);
        var mapped = new SqlValueList<TNew>(Count);
        foreach (T item in this)
        {
            mapped.Add(selector(item));
        }
        return mapped;
    }

    public SqlValueList<T> Filter(Func<T, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var filtered = new SqlValueList<T>(Count);
        foreach (T item in this)
        {
            if (predicate(item))
            {
                filtered.Add(item);
            }
        }
        return filtered;
    }

    public SqlValueList<TNew> MapFiltered<TNew>(Func<T, bool> predicate, Func<T, TNew> selector)
        where TNew : IEquatable<TNew>?
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(selector);
        var mapped = new SqlValueList<TNew>(Count);
        foreach (T item in this)
        {
            if (predicate(item))
            {
                mapped.Add(selector(item));
            }
        }
        return mapped;
    }
}
