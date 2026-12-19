using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.IntegrationTests;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.Hosting;
using Testcontainers.PostgreSql;

using ConfigParsing = TcfOss.DatabaseManager.Core.Configuration.Parsing;using TcfOss.DatabaseManager.Core.App;

namespace TcfOss.DatabaseManager.Postgres.IntegrationTests;

public static class PgIntTestHelpers
{
    private static DirectoryInfo SchemasDirectory { get; } = new(Path.Combine(CommonDirectoryPath.GetProjectDirectory().DirectoryPath, "..", "Resources", "TestSchemas", "Postgres"));
    private static DirectoryInfo LibraryInitialDirectory { get; } = new(Path.Combine(SchemasDirectory.FullName, "Library", "Initial"));

    public static PostgreSqlBuilder WithStandardOptions(this PostgreSqlBuilder builder)
    {
        return builder
            .WithName($"container_postgres_{Guid.NewGuid():N}")
            .WithPrivileged(true)
            .WithUsername("root")
            .WithPassword("postgres")
            .WithResourceMapping(LibraryInitialDirectory, "/InitialSchemas");
    }

    public static async Task<ExecResult> ExecScriptAsync(this IDatabaseContainer container, string script, CancellationToken ct)
    {
        return await container.ExecScriptAsync(script, ct);
    }

    public static (PgConfig Config, IHost Host) GetLibrarySchemaConfig(this IDatabaseContainer container, string rootPath, bool includeScripts, bool includeRefactors, ushort port, SqlDialect dialect = SqlDialect.MariaDb, EnvironmentVariableReaderBase? environmentVariableReader = null, bool objectNamePrefixWithSchema = true, bool enableSensitiveLogging = false)
    {
        ConfigParsing.DeployScript[] catalogScripts = [];
        ConfigParsing.DeployScript[] activityScripts = [];
        string[] catalogRefactors = [];
        string[] activityRefactors = [];
        string[] activityExclusions = [];
        if (includeScripts)
        {
            catalogScripts = [
                new ConfigParsing.DeployScript()
                {
                    Type = Core.DatabaseComms.DeployScriptType.PreDeployment,
                    FilePath = "../Scripts/01_preserve_book_info.sql",
                    UniqueId = "00000000-0000-0000-0000-000000000010",
                },
                new ConfigParsing.DeployScript()
                {
                    Type = Core.DatabaseComms.DeployScriptType.PreDeployment,
                    FilePath = "../Scripts/02_preserve_active_rental.sql",
                    UniqueId = "00000000-0000-0000-0000-000000000011",
                },
                new ConfigParsing.DeployScript()
                {
                    Type = Core.DatabaseComms.DeployScriptType.PreAddConstraints,
                    FilePath = "../Scripts/03_populate_item_status.sql",
                    UniqueId = "00000000-0000-0000-0000-000000000012",
                },
                new ConfigParsing.DeployScript()
                {
                    Type = Core.DatabaseComms.DeployScriptType.PreAddConstraints,
                    FilePath = "../Scripts/04_populate_acquisition.sql",
                    UniqueId = "00000000-0000-0000-0000-000000000013",
                },
                new ConfigParsing.DeployScript()
                {
                    Type = Core.DatabaseComms.DeployScriptType.PreAddConstraints,
                    FilePath = "../Scripts/05_populate_item.sql",
                    UniqueId = "00000000-0000-0000-0000-000000000014",
                }
            ];
            activityScripts = [
                new ConfigParsing.DeployScript()
                {
                    Type = Core.DatabaseComms.DeployScriptType.PreDeployment,
                    FilePath = "Tables/misplaced_script.sql",
                    UniqueId = "00000000-0000-0000-0000-000000000003",
                }
            ];
        }
        else
        {
            activityExclusions = ["Tables/misplaced_script.sql"];
        }

        if (includeRefactors)
        {
            catalogRefactors = ["refactors.yaml"];
            activityRefactors = ["refactors.yaml"];
        }

        var password = dialect switch
        {
            SqlDialect.Postgres => "postgres",
            SqlDialect.Generic => "generic",
            _ => throw new NotSupportedException($"Dialect {dialect} is not supported.")
        };

        var rawConfig = new ConfigParsing.Config
        {
            ProjectDirectory = rootPath,
            Catalog = "postgres",
            Dialect = dialect,
            QuoteStyle = QuoteStyle.Ansi,
            Credentials = new ConfigParsing.Credentials
            {
                Hostname = container.Hostname,
                Username = "root",
                Password = password,
                Port = container.GetMappedPublicPort(port).ToString(),
            },
            Schemas =
            [
                new ConfigParsing.SchemaMapping
                {
                    SchemaName = "library_catalog",
                    RootPath = "LibraryCatalog",
                    DeployScripts = catalogScripts,
                    RefactorFiles = catalogRefactors,
                },
                new ConfigParsing.SchemaMapping
                {
                    SchemaName = "library_identity",
                    RootPath = "LibraryIdentity",
                },
                new ConfigParsing.SchemaMapping
                {
                    SchemaName = "library_activity",
                    RootPath = "LibraryActivity",
                    ExcludeFilePatterns = activityExclusions,
                    DeployScripts = activityScripts,
                    RefactorFiles = activityRefactors,
                }
            ],
            Logging = new LogSettings()
            {
                DatabaseLogLevel = LogLevel.Information,
                Target = LogTarget.File,
                EnableSensitiveDataLogging = enableSensitiveLogging,
                LogDirectory = Path.Combine(rootPath, "Logs")
            },
            DifferFormatting = new ConfigParsing.DifferFormattingSettings
            {
                ObjectNamePrefixWithSchema = objectNamePrefixWithSchema,
                OmitModifiersIfDefault = true,
            },
            Formatting = new FormattingSettings
            {
                ObjectNamePrefixWithSchema = objectNamePrefixWithSchema,
            }
        };

        if (Path.Exists(Path.Combine(rootPath, "LibraryCatalog", "refactors.yaml")))
        {
            rawConfig.Schemas[0].RefactorFiles = ["refactors.yaml"];
        }
        if (Path.Exists(Path.Combine(rootPath, "LibraryIdentity", "refactors.yaml")))
        {
            rawConfig.Schemas[1].RefactorFiles = ["refactors.yaml"];
        }
        if (Path.Exists(Path.Combine(rootPath, "LibraryActivity", "refactors.yaml")))
        {
            rawConfig.Schemas[2].RefactorFiles = ["refactors.yaml"];
        }

        Core.Hosting.StartupBase<PgConfig> startup = new PgStartup();

        var result = startup.StartApp(
            rootPath,
            rawConfig,
            relaxed: false,
            environmentVariableReader: environmentVariableReader
        );

        return ((PgConfig)result.Config, result.Host);
    }
}
