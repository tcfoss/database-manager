using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

public sealed record PgRoutineMappingDiagnostic(ObjectIdentifier Name, string Kind);

public sealed record PgRoutineMappingResult(
    DatabaseObjectDict<PgStoredFunction> Functions,
    DatabaseObjectDict<PgStoredProcedure> Procedures,
    IReadOnlyList<PgRoutineMappingDiagnostic> Diagnostics);
