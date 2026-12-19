using TcfOss.DatabaseManager.Core.IntegrationTests;
using Testcontainers.PostgreSql;
using Xunit.Sdk;

namespace TcfOss.DatabaseManager.Postgres.IntegrationTests.DatabaseFixtures;

public sealed class PgFixture_16_16(IMessageSink messageSink)
    : PgDbFixture<PostgreSqlBuilder, PostgreSqlContainer>(messageSink)
{
    protected override ushort Port => PostgreSqlBuilder.PostgreSqlPort;

    protected override PostgreSqlBuilder Configure()
    {
        return new PostgreSqlBuilder(FixtureImages.Postgres_16)
            .WithStandardOptions();
    }
}
