using System.Data.Common;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Hosting;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using Testcontainers.Xunit;
using Xunit.Sdk;

namespace TcfOss.DatabaseManager.Postgres.IntegrationTests.DatabaseFixtures;

public abstract class PgDbFixture<TBuilderEntity, TContainerEntity>(IMessageSink messageSink)
    : DbContainerFixture<TBuilderEntity, TContainerEntity>(messageSink)
    where TBuilderEntity : IContainerBuilder<TBuilderEntity, TContainerEntity, IContainerConfiguration>, new()
    where TContainerEntity : IContainer, IDatabaseContainer
{
    protected abstract ushort Port { get; }

    public override DbProviderFactory DbProviderFactory => Npgsql.NpgsqlFactory.Instance;

    public void InitializeLibrarySchema()
    {
        Container.ExecAsync(["bash", "/InitialSchemas/Init/initialize_library.sh"]).GetAwaiter().GetResult();
    }

    public (PgConfig Config, IHost Host) GetLibrarySchemaConfig(string rootPath, bool includeScripts, bool includeRefactors, SqlDialect dialect = SqlDialect.Postgres, bool objectNamePrefixWithSchema = true, bool enableSensitiveLogging = false)
    {
        return Container.GetLibrarySchemaConfig(rootPath, includeScripts, includeRefactors, Port, dialect, objectNamePrefixWithSchema: objectNamePrefixWithSchema, enableSensitiveLogging: enableSensitiveLogging);
    }
}
