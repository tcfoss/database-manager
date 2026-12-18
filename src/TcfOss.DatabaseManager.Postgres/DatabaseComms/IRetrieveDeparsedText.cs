using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

public interface IRetrieveDeparsedText
{
    /// <summary>
    /// Returns the server-deparsed definitions for the objects in <paramref name="schemas"/>,
    /// with every name outside <c>pg_catalog</c> schema-qualified. The queries run on
    /// <paramref name="context"/> and join its current transaction, if any.
    /// </summary>
    Task<PgDeparsedText> GetDeparsedTextAsync(
        PgContext context, IReadOnlyCollection<string> schemas, CancellationToken cancellationToken = default);
}
