using Microsoft.Extensions.Hosting;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Hosting;
using TcfOss.DatabaseManager.Postgres.Configuration;

namespace TcfOss.DatabaseManager.Postgres.Hosting;

public class PgStartup : StartupBase<PgConfig>
{
    protected override ConfigurationBuilder<PgConfig> ConfigurationBuilder { get; } = new PgConfigurationBuilder();

    protected override void RegisterServices(IHostApplicationBuilder builder, PgConfig config)
    {
        builder.Services.RegisterPgServices(config);
    }
}
