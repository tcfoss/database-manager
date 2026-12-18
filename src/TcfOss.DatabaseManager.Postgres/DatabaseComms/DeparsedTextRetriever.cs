using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

/// <summary>
/// Runs the <see cref="PgDefinitionSql"/> deparse queries. When the context already has a
/// transaction, the queries join it, and <c>search_path</c> stays <c>pg_catalog</c> until that
/// transaction ends.
/// </summary>
public class DeparsedTextRetriever(DbContext context) : IRetrieveDeparsedText
{
    private readonly DbContext _context = context;

    public async Task<PgDeparsedText> GetDeparsedTextAsync(
        IReadOnlyCollection<string> schemas, CancellationToken cancellationToken = default)
    {
        IDbContextTransaction? ownTransaction = null;
        if (_context.Database.CurrentTransaction == null)
        {
            ownTransaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        }

        try
        {
            await _context.Database.ExecuteSqlRawAsync(PgDefinitionSql.DeparseSetup, cancellationToken);
            string[] schemaArray = [.. schemas];
            return new PgDeparsedText(
                await QueryAsync<DeparsedColumnEntity>(PgDefinitionSql.DeparsedColumns, schemaArray, cancellationToken),
                await QueryAsync<DeparsedRelationEntity>(PgDefinitionSql.DeparsedRelations, schemaArray, cancellationToken),
                await QueryAsync<DeparsedDomainEntity>(PgDefinitionSql.DeparsedDomains, schemaArray, cancellationToken),
                await QueryAsync<DeparsedObjectEntity>(PgDefinitionSql.DeparsedObjects, schemaArray, cancellationToken));
        }
        finally
        {
            if (ownTransaction != null)
            {
                await ownTransaction.RollbackAsync(CancellationToken.None);
                await ownTransaction.DisposeAsync();
            }
        }
    }

    private async Task<List<T>> QueryAsync<T>(string sql, string[] schemas, CancellationToken cancellationToken)
    {
        var parameter = new NpgsqlParameter("schemas", schemas);
        return await _context.Database.SqlQueryRaw<T>(sql, parameter).ToListAsync(cancellationToken);
    }
}
