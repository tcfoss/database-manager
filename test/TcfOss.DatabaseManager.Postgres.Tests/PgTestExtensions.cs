using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Postgres.Tests;

public static class PgTestExtensions
{
    public static T GetEntry<T>(this DatabaseObjectDict<T> dict, string name, string schema = "public", string catalog = "catalog", string? nameScope = null)
        where T : IEquatable<T>
    {
        return dict[new ObjectHandle(catalog, schema, name, nameScope)];
    }
}
