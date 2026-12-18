namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

public interface IRetrievePgObjects
{
    /// <summary>
    /// Reads a consistent snapshot of the system-table rows for <paramref name="schemas"/>,
    /// which are stored (case-folded) schema names.
    /// </summary>
    Task<PgDbSnapshot> GetSnapshotAsync(
        IReadOnlyCollection<string> schemas, CancellationToken cancellationToken = default);
}
