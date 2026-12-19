using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Hosting;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.Hosting;
using TcfOss.DatabaseManager.Core.IntegrationTests;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.IntegrationTests.DatabaseFixtures;

namespace TcfOss.DatabaseManager.Postgres.IntegrationTests.DownloadSchema;

public abstract class PgDownloadSchemaFixture<TBuilderEntity, TContainerEntity> : IAsyncLifetime
    where TBuilderEntity : IContainerBuilder<TBuilderEntity, TContainerEntity, IContainerConfiguration>, new()
    where TContainerEntity : IContainer, IDatabaseContainer
{
    private IHost? _host;

    protected PgDbFixture<TBuilderEntity, TContainerEntity> DbFixture { get; init; } = null!;
    protected FsProjectFixture FsProjectFixture { get; init; } = null!;
    public PgConfig PgConfig { get; private set; } = null!;
    public DirectoryInfo RootDirectory => FsProjectFixture.RootDirectory;

    public virtual async ValueTask InitializeAsync()
    {
        await DbFixture.Container.StartAsync();
        DbFixture.InitializeLibrarySchema();
        (PgConfig, _host) = DbFixture.GetLibrarySchemaConfig(RootDirectory.FullName, false, false, SqlDialect.Postgres, objectNamePrefixWithSchema: true);

        var schemaDownloader = AppServiceProvider.SchemaDownloader;
        await schemaDownloader.ExecuteAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _host?.Dispose();
        await DbFixture.Container.StopAsync();
        await DbFixture.Container.DisposeAsync();
        FsProjectFixture.Dispose();
        GC.SuppressFinalize(this);
    }
}
