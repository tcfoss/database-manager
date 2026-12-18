using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

public sealed record PgTableMappingResult(
    DatabaseObjectDict<PgTable> Tables,
    DatabaseObjectDict<PgSequence> Sequences);
