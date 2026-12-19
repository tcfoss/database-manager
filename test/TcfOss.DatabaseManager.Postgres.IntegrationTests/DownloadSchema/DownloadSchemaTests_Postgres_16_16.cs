using TcfOss.DatabaseManager.Core.IntegrationTests;
using TcfOss.DatabaseManager.Postgres.IntegrationTests.DatabaseFixtures;
using Testcontainers.PostgreSql;
using Xunit.Sdk;

namespace TcfOss.DatabaseManager.Postgres.IntegrationTests.DownloadSchema;

// ReSharper disable once UnusedMember.Global
public class DownloadSchemaTests_Postgres_16_16 : PgDownloadSchemaTests<PostgreSqlBuilder, PostgreSqlContainer, DownloadSchemaTests_Postgres_16_16.ThisFixture>
{
    public DownloadSchemaTests_Postgres_16_16(ThisFixture fixture)
    {
        Fixture = fixture;
    }

    protected override int MajorVersion => 16;

    public class ThisFixture : PgDownloadSchemaFixture<PostgreSqlBuilder, PostgreSqlContainer>
    {
        public ThisFixture(IMessageSink messageSink)
        {
            DbFixture = new PgFixture_16_16(messageSink);
            FsProjectFixture = new FsProjectFixture();
        }
    }
}
