using TcfOss.DatabaseManager.Core.IntegrationTests.FakeDatabaseTestContainer;
using Xunit.Sdk;

namespace TcfOss.DatabaseManager.Postgres.IntegrationTests.DatabaseFixtures;

public sealed class FakePgDbFixture(IMessageSink messageSink)
    : PgDbFixture<FakeDbBuilder, FakeDbContainer>(messageSink)
{
    protected override ushort Port => 5432;

    protected override FakeDbBuilder Configure()
    {
        return new FakeDbBuilder();
    }
}
