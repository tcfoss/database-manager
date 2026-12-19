using Microsoft.Extensions.DependencyInjection;
using TcfOss.DatabaseManager.Core.Hosting;
using TcfOss.DatabaseManager.Core.IntegrationTests;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.Hosting;

namespace TcfOss.DatabaseManager.Postgres.IntegrationTests.Hosting;

public class PostgresStartAppIntegrationTests
{
    [Fact]
    public void PostgresStartApp_UsesFallbackConfigurationWhenServerIsUnavailable()
    {
        using var fixture = new FsProjectFixture();
        var rawConfig = new PgConfigurationBuilder().GetDefaultConfig(fixture.RootDirectory.FullName);
        rawConfig.Credentials!.Hostname = "127.0.0.1";
        rawConfig.Credentials.Port = "1";
        rawConfig.Credentials.ConnectionTimeout = 1;

        using var result = new PgStartApp().Start(
            rawConfig: rawConfig,
            workingDirectory: fixture.RootDirectory.FullName,
            options: new StartupOptions
            {
                ConfigureBuilder = builder => builder.Services.AddSingleton<ITestRegistration>(new TestRegistration())
            }
        );

        Assert.NotNull(result.Services);
        Assert.IsType<PgConfig>(result.Config);
        Assert.IsType<PgAppServiceProvider>(result.ServiceProvider);
        Assert.NotNull(result.Services.GetRequiredService<ITestRegistration>());
        Assert.False(result.Config.DatabaseAvailable);
    }

    private interface ITestRegistration;

    private sealed class TestRegistration : ITestRegistration;
}
