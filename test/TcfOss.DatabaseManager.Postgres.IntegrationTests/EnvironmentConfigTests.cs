using System.IO.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.Hosting;

using ConfigParsing = TcfOss.DatabaseManager.Core.Configuration.Parsing;

namespace TcfOss.DatabaseManager.Postgres.IntegrationTests;

public class EnvironmentConfigTests
{
    [Fact]
    public void LoadCredentialsFromEnvironment()
    {
        string suffix = Guid.NewGuid().ToString("N");
        (string Name, string Value)[] environmentValues =
        [
            ($"DBMAN_PG_HOST_{suffix}", "127.0.0.1"),
            ($"DBMAN_PG_USER_{suffix}", "envuser"),
            ($"DBMAN_PG_PASSWORD_{suffix}", "envpassword"),
            ($"DBMAN_PG_PORT_{suffix}", "1"),
            ($"DBMAN_PG_SSLMODE_{suffix}", "Require")
        ];

        try
        {
            foreach ((string name, string value) in environmentValues)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            var rawConfig = new ConfigParsing.Config
            {
                ProjectDirectory = AppContext.BaseDirectory,
                Catalog = "postgres",
                Dialect = SqlDialect.Postgres,
                Credentials = new ConfigParsing.Credentials
                {
                    Hostname = $"${{ENV:{environmentValues[0].Name}}}",
                    Username = $"prefix${{ENV:{environmentValues[1].Name}}}",
                    Password = $"pre${{ENV:{environmentValues[2].Name}}}",
                    Port = $"${{ENV:{environmentValues[3].Name}}}",
                    SslMode = $"${{ENV:{environmentValues[4].Name}}}"
                },
                Schemas =
                [
                    new ConfigParsing.SchemaMapping
                    {
                        SchemaName = "public",
                        RootPath = "Library"
                    }
                ]
            };

            var environmentReader = new EnvironmentVariableReader();
            PgConfig config = new PgStartup().BuildConfiguration(
                AppContext.BaseDirectory,
                rawConfig,
                environmentReader,
                new FileSystem(),
                relaxed: false,
                NullLogger<PgStartup>.Instance);

            Assert.Equal("127.0.0.1", config.DatabaseCredentials.Hostname);
            Assert.Equal("prefixenvuser", config.DatabaseCredentials.Username);
            Assert.Equal("preenvpassword", config.DatabaseCredentials.Password);
            Assert.Equal(1, config.DatabaseCredentials.Port);
            Assert.Equal(Npgsql.SslMode.Require, config.DatabaseCredentials.SslMode);
            Assert.Null(environmentReader.TryGetValue($"DBMAN_PG_MISSING_{suffix}"));
            Assert.Throws<ConfigurationException.EnvironmentVariableNotSet>(
                () => environmentReader.GetValue($"DBMAN_PG_MISSING_{suffix}"));
        }
        finally
        {
            foreach ((string name, _) in environmentValues)
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }
    }
}
