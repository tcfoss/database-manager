using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>Custom types and their lookup identities mapped from a PostgreSQL snapshot.</summary>
public sealed record PgTypeMappingResult(
    DatabaseObjectDict<PgCustomType> Types,
    DatabaseObjectDict<PgTypeIdentity> Identities);
