using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.Configuration.Parsing;
using TcfOss.DatabaseManager.Core.Hosting;
using TcfOss.DatabaseManager.Postgres.Configuration;

namespace TcfOss.DatabaseManager.Postgres.Hosting;

public class PgStartApp : StartAppBase<PgStartResult>
{
    protected override SqlDialect Dialect => SqlDialect.Postgres;

    public override PgStartResult Start(string? configFilePath = null, Config? rawConfig = null, string? workingDirectory = null, bool relaxed = false, StartupOptions? options = null)
    {
        StartResult result = StartCommon(configFilePath, rawConfig, workingDirectory, relaxed, options);

        return new PgStartResult(result.Host)
        {
            Config = (PgConfig)result.Config,
            ServiceProvider = new PgAppServiceProvider(),
            UsingDefaultConfig = result.UsingDefaultConfig,
        };
    }

    protected override StartupBase GetStartup()
    {
        return new PgStartup();
    }
}
