using Microsoft.Extensions.DependencyInjection;
using TcfOss.DatabaseManager.Core.DatabaseComms;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Hosting;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.Hosting;

public class PgAppServiceProvider : AppServiceProvider
{
    public static ILoadFsDefinition<PgDefinition> FilesystemDefinitionLoader
    {
        get
        {
            return ServiceProvider.GetRequiredService<ILoadFsDefinition<PgDefinition>>();
        }
    }

    public static ILoadDbDefinition<PgDefinition> DatabaseDefinitionLoader
    {
        get
        {
            return ServiceProvider.GetRequiredService<ILoadDbDefinition<PgDefinition>>();
        }
    }
}
