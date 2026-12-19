using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

/// <summary>
/// Runs the <see cref="PgDefinitionSql"/> deparse queries. When the context already has a
/// transaction, the queries join it, and <c>search_path</c> stays <c>pg_catalog</c> until that
/// transaction ends.
/// </summary>
public class DeparsedTextRetriever : IRetrieveDeparsedText
{
    public async Task<PgDeparsedText> GetDeparsedTextAsync(
        PgContext context, IReadOnlyCollection<string> schemas, CancellationToken cancellationToken = default)
    {
        IDbContextTransaction? ownTransaction = null;
        if (context.Database.CurrentTransaction == null)
        {
            ownTransaction = await context.Database.BeginTransactionAsync(cancellationToken);
        }

        try
        {
            await context.Database.ExecuteSqlRawAsync(PgDefinitionSql.DeparseSetup, cancellationToken);
            string[] schemaArray = [.. schemas];
            return new PgDeparsedText(
                await QueryAsync<DeparsedColumnEntity>(context, PgDefinitionSql.DeparsedColumns, schemaArray, cancellationToken),
                await QueryAsync<DeparsedRelationEntity>(context, PgDefinitionSql.DeparsedRelations, schemaArray, cancellationToken),
                await QueryAsync<DeparsedDomainEntity>(context, PgDefinitionSql.DeparsedDomains, schemaArray, cancellationToken),
                await QueryAsync<DeparsedObjectEntity>(context, PgDefinitionSql.DeparsedObjects, schemaArray, cancellationToken),
                await QueryAsync<DeparsedPolicyEntity>(context, PgDefinitionSql.DeparsedPolicies, schemaArray, cancellationToken));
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

    private static async Task<List<T>> QueryAsync<T>(PgContext context, string sql, string[] schemas, CancellationToken cancellationToken)
    {
        var parameter = new NpgsqlParameter("schemas", schemas);
        return await context.Database.SqlQueryRaw<T>(sql, parameter).ToListAsync(cancellationToken);
    }
}
