using System.IO.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionMapping;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.Hosting;
using TcfOss.DatabaseManager.Core.Lexing;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.MsSql.Configuration;
using TcfOss.DatabaseManager.MsSql.Hosting;
using TcfOss.DatabaseManager.MsSql.Lexing;
using TcfOss.DatabaseManager.MsSql.Parsing;
using TcfOss.DatabaseManager.MariaDb.Hosting;
using TcfOss.DatabaseManager.MySql.App;
using TcfOss.DatabaseManager.MySql.Configuration;
using TcfOss.DatabaseManager.MySql.DatabaseObjects;
using TcfOss.DatabaseManager.MySql.Hosting;
using TcfOss.DatabaseManager.MySql.Lexing;
using TcfOss.DatabaseManager.MySql.Parsing;
using TcfOss.DatabaseManager.Postgres.App;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Hosting;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;
using System.IO.Abstractions.TestingHelpers;

namespace TcfOss.DatabaseManager.Hosting.Tests;

public class ProviderSpecificConstructionTests
{
    [Theory]
    [InlineData("Generic")]
    [InlineData("MySql")]
    [InlineData("MsSql")]
    [InlineData("Postgres")]
    public void TextParser_DocumentationDirectConstruction_ParsesWithoutServices(string dialect)
    {
        var parser = dialect switch
        {
            "Generic" => new TextParser(new GenericLexer(), new Parser()),
            "MySql" => new TextParser(new MyLexer(), new MyParser()),
            "MsSql" => new TextParser(new MsLexer(), new MsParser()),
            "Postgres" => new TextParser(new PgLexer(), new PgParser()),
            _ => throw new ArgumentOutOfRangeException(nameof(dialect))
        };

        Assert.Single(parser.ParseText("CREATE TABLE widgets (id INT);", filename: "widgets.sql"));
    }

    [Fact]
    public void Formatter_DocumentationDirectConstruction_FormatsWithoutServices()
    {
        var workingDirectory = Directory.GetCurrentDirectory();
        var startup = new GenericStartup();
        var rawConfig = startup.GetDefaultConfig(workingDirectory);
        var config = startup.BuildConfiguration(
            workingDirectory, rawConfig, new EnvironmentVariableReader(), new FileSystem(),
            relaxed: false, logger: NullLogger.Instance);

        var parser = new TextParser(new GenericLexer(), new Parser());
        var functionNames = new FunctionNameProvider();
        using var formatter = new Formatter(config, parser, functionNames);

        var formatted = formatter.GetFormatted("create table widgets(id int);");

        Assert.Contains("CREATE TABLE", formatted);
        Assert.Single(parser.ParseText(formatted));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Formatter_WithoutDefinitionSupport_ResolvesFromServices(bool generic)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        if (generic)
        {
            var config = new GenericConfig
            {
                ProjectDirectory = "/project",
                Catalog = new CatalogIdentifier("def"),
                DatabaseAvailable = false,
                ValidationSettings = new ValidationSettings()
            };
            services.RegisterCommonServices(config, new MockFileSystem());
            services.RegisterGenericServices(config);
        }
        else
        {
            var config = new MsConfig
            {
                ProjectDirectory = "/project",
                Catalog = new CatalogIdentifier("master"),
                DatabaseAvailable = false,
                ValidationSettings = new ValidationSettings(),
                Version = new Version(16, 0),
                DatabaseCredentials = new MsDatabaseCredentials
                {
                    Host = "localhost",
                    Username = "test",
                    Encrypt = false,
                    ConnectionTimeout = 1
                }
            };
            services.RegisterCommonServices(config, new MockFileSystem());
            services.RegisterMsSqlServices(config);
        }

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var formatter = scope.ServiceProvider.GetRequiredService<IFormatSqlFiles>();

        if (generic)
        {
            Assert.IsType<SqlFormatter<GenericConfig>>(formatter);
        }
        else
        {
            Assert.IsType<SqlFormatter<MsConfig>>(formatter);
        }
    }

    [Fact]
    public async Task PostgresRunner_ResolvesAndUsesChangeComputerStub()
    {
        var config = new PgConfig
        {
            ProjectDirectory = "/project",
            Catalog = new CatalogIdentifier("catalog"),
            CatalogName = "catalog",
            Dialect = SqlDialect.Postgres,
            DatabaseAvailable = false,
            ValidationSettings = new ValidationSettings(),
            Version = new Version(18, 0),
            ServerDefaults = new FallbackDatabaseDefaultLoader(NullLogger.Instance).GetServerDefaults(),
            DatabaseCredentials = new PgDatabaseCredentials
            {
                Hostname = "localhost",
                Port = 5432,
                Username = "test",
                DatabaseName = "catalog",
                ConnectionTimeout = 1,
                SslMode = SslMode.Prefer
            }
        };
        var services = new ServiceCollection();
        services.AddLogging();
        services.RegisterCommonServices(config, new MockFileSystem());
        services.RegisterPgServices(config);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var runner = Assert.IsType<CommandRunner<PgConfig, PgDefinition>>(scope.ServiceProvider.GetRequiredService<IRunCommands>());
        Assert.IsType<PgDownloadSchema>(scope.ServiceProvider.GetRequiredService<IDownloadSchema>());
        Assert.IsType<PgChangeComputer>(scope.ServiceProvider.GetRequiredService<IComputeChanges>());
        await Assert.ThrowsAsync<NotImplementedException>(() => runner.ComputeChangesAsync(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MySqlFamilyRunner_ResolvesFromServices(bool mariaDb)
    {
        var config = new MyConfig
        {
            ProjectDirectory = "/project",
            Catalog = new CatalogIdentifier("def"),
            Dialect = mariaDb ? SqlDialect.MariaDb : SqlDialect.MySql,
            DatabaseAvailable = false,
            ValidationSettings = new ValidationSettings(),
            Version = mariaDb ? new Version(10, 11) : new Version(8, 4),
            ServerDefaults = new SchemaDefaults { Engine = "InnoDB", CharacterSet = "utf8mb4", Collation = "utf8mb4_general_ci" },
            CharacterSets = [],
            DatabaseCredentials = new DatabaseCredentials { Host = "localhost", Username = "test", ConnectionTimeout = 1 }
        };
        var services = new ServiceCollection();
        services.AddLogging();
        services.RegisterCommonServices(config, new MockFileSystem());
        if (mariaDb)
        {
            services.RegisterMariaDbServices(config);
        }
        else
        {
            services.RegisterMySqlServices(config);
        }
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<CommandRunner<MyConfig, MyDefinition>>(scope.ServiceProvider.GetRequiredService<IRunCommands>());
        Assert.IsType<MyDownloadSchema>(scope.ServiceProvider.GetRequiredService<IDownloadSchema>());
        Assert.IsType<MyChangeComputer>(scope.ServiceProvider.GetRequiredService<IComputeChanges>());
    }
}
