using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

/// <summary>
/// Serves the recorded deparse output, which the in-memory provider cannot produce.
/// </summary>
public sealed class RecordedDeparsedTextRetriever : IRetrieveDeparsedText
{
    public PgContext? Context { get; private set; }
    public IReadOnlyCollection<string>? Schemas { get; private set; }

    public Task<PgDeparsedText> GetDeparsedTextAsync(
        PgContext context, IReadOnlyCollection<string> schemas, CancellationToken cancellationToken = default)
    {
        Context = context;
        Schemas = schemas;
        return Task.FromResult(new PgDeparsedText(
            PostgresContextTestData.GetDeparsedColumnEntities(),
            PostgresContextTestData.GetDeparsedRelationEntities(),
            PostgresContextTestData.GetDeparsedDomainEntities(),
            PostgresContextTestData.GetDeparsedObjectEntities(),
            PostgresContextTestData.GetDeparsedPolicyEntities()));
    }
}
