using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public sealed record PgTypeSupportFunction(ObjectName Name, ValueArray<string>? Parameters = null);
