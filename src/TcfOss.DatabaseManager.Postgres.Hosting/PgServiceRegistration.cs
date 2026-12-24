using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DatabaseComms;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.DefinitionMapping;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Postgres.App;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Hosting;

public static class PgServiceRegistration
{
    public static void RegisterPgServices(this IServiceCollection services, PgConfig config)
    {
        services.AddScoped<PgConfig>(_ => config);
        services.AddScoped<ConfigWithSchemaMapsBase<PgSchemaMapping>>(_ => config);
        services.AddScoped<ILexer, PgLexer>();
        services.AddScoped<IParser, PgParser>();
        services.AddScoped<IParseText, TextParser>();
        services.AddPooledDbContextFactory<PgContext>((_, options) =>
        {
            options.UseNpgsql(
                config.ConnectionString,
                pgSqlOpts =>
                {
                    pgSqlOpts.EnableRetryOnFailure();
                });
            options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
            options.EnableDetailedErrors();
            if (config.Logging.EnableSensitiveDataLogging)
            {
                options.EnableSensitiveDataLogging();
            }
        });
        services.AddScoped<PgContext>(sp => sp.GetRequiredService<IDbContextFactory<PgContext>>().CreateDbContext());
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<PgContext>());
        services.AddScoped<IRetrievePgObjects, PgObjectRepo>();
        services.AddScoped<IRetrieveDeparsedText, DeparsedTextRetriever>();
        services.AddScoped<ILoadFsDefinition<PgDefinition>, PgFsDefinitionLoader>();
        services.AddScoped<ILoadDbDefinition<PgDefinition>, PgDbDefinitionLoader>();
        // services.AddScoped<IGetUnappliedRefactors, PgDbDefinitionLoader>();
        // services.AddScoped<IGetUnappliedDeployScripts, PgDbDefinitionLoader>();
        services.AddScoped<IDownloadSchema, PgDownloadSchema>();
        services.AddScoped<IComputeChanges, PgChangeComputer>();
        services.AddScoped<IRunCommands, CommandRunner<PgConfig, PgDefinition>>();
        services.AddScoped<IReadSchemaMapFiles, DefinitionFileLoader<PgSchemaMapping>>();
        services.AddScoped<IFormatSqlFiles, SqlFormatter<PgConfig, PgDefinition>>();
        services.AddSingleton<IFunctionNameProvider, PgFunctionNameProvider>();
    }
}
