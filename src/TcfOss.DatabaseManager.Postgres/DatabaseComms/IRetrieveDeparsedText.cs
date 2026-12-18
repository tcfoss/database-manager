namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

public interface IRetrieveDeparsedText
{
    /// <summary>
    /// Returns the server-deparsed definitions for the objects in <paramref name="schemas"/>,
    /// with every name outside <c>pg_catalog</c> schema-qualified.
    /// </summary>
    Task<PgDeparsedText> GetDeparsedTextAsync(
        IReadOnlyCollection<string> schemas, CancellationToken cancellationToken = default);
}
