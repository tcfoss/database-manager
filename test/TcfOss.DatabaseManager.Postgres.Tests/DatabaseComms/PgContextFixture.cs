using Microsoft.EntityFrameworkCore;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public sealed class PgContextFixture : IDisposable
{
    public PgContext Context { get; }

    public PgContextFixture()
    {
        var options = new DbContextOptionsBuilder<PgContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        Context = new PgContext(options);
        Context.AddRange(PostgresContextTestData.GetSchemaEntities());
        Context.AddRange(PostgresContextTestData.GetRelationEntities());
        Context.AddRange(PostgresContextTestData.GetColumnEntities());
        Context.AddRange(PostgresContextTestData.GetDataTypeEntities());
        Context.AddRange(PostgresContextTestData.GetConstraintEntities());
        Context.AddRange(PostgresContextTestData.GetIndexEntities());
        Context.AddRange(PostgresContextTestData.GetRoutineEntities());
        Context.AddRange(PostgresContextTestData.GetTriggerEntities());
        Context.AddRange(PostgresContextTestData.GetRewriteRuleEntities());
        Context.AddRange(PostgresContextTestData.GetDependencyEntities());
        Context.AddRange(PostgresContextTestData.GetObjectCommentEntities());
        Context.AddRange(PostgresContextTestData.GetCollationEntities());
        Context.AddRange(PostgresContextTestData.GetEnumLabelEntities());
        Context.AddRange(PostgresContextTestData.GetSequenceEntities());
        Context.AddRange(PostgresContextTestData.GetColumnExpressionEntities());
        Context.AddRange(PostgresContextTestData.GetAccessMethodEntities());
        Context.AddRange(PostgresContextTestData.GetRangeTypeEntities());
        Context.AddRange(PostgresContextTestData.GetRelationInheritanceEntities());
        Context.AddRange(PostgresContextTestData.GetPartitionedTableEntities());
        Context.AddRange(PostgresContextTestData.GetExtensionEntities());
        Context.AddRange(PostgresContextTestData.GetRoutineLanguageEntities());
        Context.AddRange(PostgresContextTestData.GetTablespaceEntities());
        Context.AddRange(PostgresContextTestData.GetOperatorClassEntities());
        Context.SaveChanges();
        Context.ChangeTracker.Clear();
    }

    public void Dispose()
    {
        Context.Database.EnsureDeleted();
        Context.Dispose();
    }
}
