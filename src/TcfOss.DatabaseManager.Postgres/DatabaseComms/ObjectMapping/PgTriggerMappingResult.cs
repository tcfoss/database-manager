using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

public sealed record PgTriggerMappingResult(DatabaseObjectDict<DatabaseComponentDict<PgTrigger>> Triggers);
