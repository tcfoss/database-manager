using System.IO.Abstractions.TestingHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Tests;
using TcfOss.DatabaseManager.Postgres.Configuration;
using ConfigParsing = TcfOss.DatabaseManager.Core.Configuration.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Tests.Configuration;

public class PgConfigurationBuilderTests
{
    [Fact]
    public void GetDefaultConfig_UsesPostgresDefaults()
    {
        var config = new PgConfigurationBuilder().GetDefaultConfig(Path.GetTempPath());

        Assert.Equal(SqlDialect.Postgres, config.Dialect);
        Assert.Equal("postgres", config.Catalog);
        Assert.Equal(QuoteStyle.Ansi, config.QuoteStyle);
        Assert.Equal("5432", config.Credentials!.Port);
        Assert.Equal(nameof(SslMode.Prefer), config.Credentials.SslMode);
    }

    [Fact]
    public void BuildConfiguration_OfflineUsesConfiguredAndFallbackValues()
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Version = "17.3";
        rawConfig.Credentials = new ConfigParsing.Credentials
        {
            Hostname = "127.0.0.1",
            Username = "MixedUser",
            Password = "${ENV:PG_PASSWORD}",
            Port = "1",
            ConnectionTimeout = 1,
            SslMode = "disable"
        };
        rawConfig.SearchPath = ["MiXeD", "\"KeepCase\"", "$user"];
        rawConfig.ServerDefaults = new ConfigParsing.PgServerDefaults
        {
            TableAccessMethod = "custom_am",
            Tablespace = "",
            DatabaseEncoding = "LATIN1"
        };
        rawConfig.AttributeDefaults = new ConfigParsing.AttributeDefaults
        {
            IndexMethod = ConfigParsing.Attributes.IndexMethod.Hash,
            ForeignKeyOnUpdate = ConfigParsing.Attributes.ReferentialAction.Cascade,
            NumericAttribute = ConfigParsing.Attributes.MySqlNumericAttribute.Unsigned
        };

        PgConfig config = builder.BuildConfiguration(
            Path.GetTempPath(),
            rawConfig,
            new TestEnvironmentReader(new Dictionary<string, string> { ["PG_PASSWORD"] = "secret" }),
            new MockFileSystem(),
            false,
            NullLogger.Instance);

        Assert.False(config.DatabaseAvailable);
        Assert.Equal(new Version(17, 3), config.Version);
        Assert.Equal("MixedUser", config.DatabaseCredentials.Username);
        Assert.Equal("secret", config.DatabaseCredentials.Password);
        Assert.Equal("postgres", config.DatabaseCredentials.DatabaseName);
        Assert.Equal("127.0.0.1", new NpgsqlConnectionStringBuilder(config.ConnectionString).Host);
        Assert.Equal(["pg_catalog", "mixed", "KeepCase", "MixedUser"], config.SearchPath.Select(schema => schema.Name));
        Assert.Equal("custom_am", config.ServerDefaults.TableAccessMethod.Name);
        Assert.Null(config.ServerDefaults.Tablespace);
        Assert.Equal("LATIN1", config.ServerDefaults.DatabaseEncoding);
        Assert.Equal(BuiltInIndexMethod.Hash, config.AttributeDefaults.IndexMethod);
        Assert.Equal(ReferentialAction.Cascade, config.AttributeDefaults.ForeignKeyOnUpdate);
    }

    [Fact]
    public void BuildConfiguration_AttributeDefaultsOverridePreservesOtherDefaults()
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.Port = "1";
        rawConfig.Credentials.ConnectionTimeout = 1;
        rawConfig.AttributeDefaults = new ConfigParsing.AttributeDefaults
        {
            ForeignKeyOnUpdate = ConfigParsing.Attributes.ReferentialAction.Cascade
        };

        PgConfig config = builder.BuildConfiguration(
            Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance);

        PgAttributeDefaults expectedDefaults = DefaultSettings.GetAttributeDefaults() with
        {
            ForeignKeyOnUpdate = ReferentialAction.Cascade
        };
        Assert.Equal(expectedDefaults, config.AttributeDefaults);
    }

    [Fact]
    public void BuildConfiguration_OfflineDefaultsSearchPathToUserAndPublic()
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.Port = "1";
        rawConfig.Credentials.ConnectionTimeout = 1;
        rawConfig.Credentials.Username = "test_user";

        PgConfig config = builder.BuildConfiguration(
            Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance);

        Assert.Equal(["pg_catalog", "test_user", "public"], config.SearchPath.Select(schema => schema.Name));
    }

    [Fact]
    public void BuildConfiguration_OmittedCredentialFieldsUseDefaults()
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials = new ConfigParsing.Credentials { Hostname = "127.0.0.1", ConnectionTimeout = 1 };

        PgDatabaseCredentials credentials = builder.BuildConfiguration(
            Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance).DatabaseCredentials;

        Assert.Equal(5432, credentials.Port);
        Assert.Equal(Environment.UserName, credentials.Username);
        Assert.Null(credentials.Password);
        Assert.Equal(SslMode.Prefer, credentials.SslMode);
    }

    [Fact]
    public void BuildConfiguration_ServerDefaultsOverridesReplaceFallbackValues()
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.Port = "1";
        rawConfig.Credentials.ConnectionTimeout = 1;
        rawConfig.ServerDefaults = new ConfigParsing.PgServerDefaults
        {
            Float8PassByValue = false,
            CatalogTablespace = "pg_global_custom",
            Tablespace = "fast_space",
            DatabaseCollation = "C",
            DatabaseCharacterType = "C"
        };

        PgServerDefaults defaults = builder.BuildConfiguration(
            Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance).ServerDefaults;

        Assert.False(defaults.Float8PassByValue);
        Assert.Equal(new Identifier("pg_global_custom"), defaults.CatalogTablespace);
        Assert.Equal(new Identifier("fast_space"), defaults.Tablespace);
        Assert.Equal("C", defaults.DatabaseCollation);
        Assert.Equal("C", defaults.DatabaseCharacterType);
    }

    [Fact]
    public void BuildConfiguration_EmptyServerDefaultsOverridesKeepFallbackValues()
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.Port = "1";
        rawConfig.Credentials.ConnectionTimeout = 1;
        PgConfig baseline = builder.BuildConfiguration(
            Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance);
        rawConfig.ServerDefaults = new ConfigParsing.PgServerDefaults();

        PgConfig config = builder.BuildConfiguration(
            Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance);

        Assert.Equal(baseline.ServerDefaults, config.ServerDefaults);
    }

    [Fact]
    public void BuildConfiguration_ExpandsCredentialEnvironmentVariables()
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials = new ConfigParsing.Credentials
        {
            Hostname = "${ENV:PG_HOST}",
            Username = "${ENV:PG_USER}",
            Password = "${ENV:PG_PASSWORD}",
            Port = "${ENV:PG_PORT}",
            ConnectionTimeout = 1,
            SslMode = "${ENV:PG_SSL_MODE}"
        };
        var environment = new TestEnvironmentReader(new Dictionary<string, string>
        {
            ["PG_HOST"] = "127.0.0.1",
            ["PG_USER"] = "pg_user",
            ["PG_PASSWORD"] = "pg_password",
            ["PG_PORT"] = "1",
            ["PG_SSL_MODE"] = "Require"
        });

        PgConfig config = builder.BuildConfiguration(Path.GetTempPath(), rawConfig, environment, new MockFileSystem(), false, NullLogger.Instance);

        Assert.Equal("127.0.0.1", config.DatabaseCredentials.Hostname);
        Assert.Equal("pg_user", config.DatabaseCredentials.Username);
        Assert.Equal("pg_password", config.DatabaseCredentials.Password);
        Assert.Equal(1, config.DatabaseCredentials.Port);
        Assert.Equal(SslMode.Require, config.DatabaseCredentials.SslMode);
    }

    [Fact]
    public void BuildConfiguration_UnsetCredentialEnvironmentVariableThrows()
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.Password = "${ENV:PG_MISSING}";

        Assert.Throws<ConfigurationException.EnvironmentVariableNotSet>(() =>
            builder.BuildConfiguration(Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("not-a-port")]
    public void BuildConfiguration_RejectsInvalidPort(string port)
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.Port = port;

        Assert.Throws<ConfigurationException.InvalidPortException>(() =>
            builder.BuildConfiguration(Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance));
    }

    [Fact]
    public void BuildConfiguration_RejectsInvalidSslMode()
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.SslMode = "not-a-mode";

        Assert.Throws<ConfigurationException.InvalidFieldOneOfException>(() =>
            builder.BuildConfiguration(Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance));
    }

    [Theory]
    [InlineData(null, "Catalog")]
    [InlineData(" ", "Catalog")]
    public void BuildConfiguration_RejectsMissingCatalog(string? catalog, string fieldName)
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Catalog = catalog;

        var error = Assert.Throws<ConfigurationException.MissingFieldException>(() =>
            builder.BuildConfiguration(Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance));

        Assert.Contains(fieldName, error.Message);
    }

    [Fact]
    public void BuildConfiguration_RejectsMissingCredentials()
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials = null;

        var error = Assert.Throws<ConfigurationException.MissingFieldException>(() =>
            builder.BuildConfiguration(Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance));

        Assert.Contains("Credentials", error.Message);
    }

    [Theory]
    [InlineData(null, null, "Credentials.Hostname")]
    [InlineData("${ENV:PG_BLANK}", null, "Credentials.Hostname")]
    [InlineData("localhost", "${ENV:PG_BLANK}", "Credentials.Username")]
    public void BuildConfiguration_RejectsBlankCredentialFields(string? hostname, string? username, string fieldName)
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.Hostname = hostname!;
        rawConfig.Credentials.Username = username;
        var environment = new TestEnvironmentReader(new Dictionary<string, string> { ["PG_BLANK"] = " " });

        var error = Assert.Throws<ConfigurationException.MissingFieldException>(() =>
            builder.BuildConfiguration(Path.GetTempPath(), rawConfig, environment, new MockFileSystem(), false, NullLogger.Instance));

        Assert.Contains(fieldName, error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void BuildConfiguration_RejectsNonPositiveConnectionTimeout(int timeout)
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.ConnectionTimeout = timeout;

        var error = Assert.Throws<ConfigurationException.InvalidFieldOneOfException>(() =>
            builder.BuildConfiguration(Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance));

        Assert.Contains("Credentials.ConnectionTimeout", error.Message);
    }

    [Theory]
    [InlineData("TableAccessMethod")]
    [InlineData("CatalogTablespace")]
    [InlineData("Tablespace")]
    [InlineData("DatabaseEncoding")]
    public void BuildConfiguration_RejectsWhitespaceServerDefaultsOverride(string fieldName)
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.Port = "1";
        rawConfig.Credentials.ConnectionTimeout = 1;
        ConfigParsing.PgServerDefaults overrides = fieldName switch
        {
            "TableAccessMethod" => new() { TableAccessMethod = " " },
            "CatalogTablespace" => new() { CatalogTablespace = " " },
            "Tablespace" => new() { Tablespace = " " },
            _ => new() { DatabaseEncoding = " " }
        };
        rawConfig.ServerDefaults = overrides;

        var error = Assert.Throws<ConfigurationException.MissingFieldException>(() =>
            builder.BuildConfiguration(Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance));

        Assert.Contains($"ServerDefaults.{fieldName}", error.Message);
    }

    [Theory]
    [InlineData(null, null, QuoteStyle.None)]
    [InlineData(" Admin ", "admin", QuoteStyle.None)]
    [InlineData("\"admin\"", "admin", QuoteStyle.None)]
    [InlineData("\"Admin\"", "Admin", QuoteStyle.Ansi)]
    [InlineData("\"CURRENT_USER\"", "CURRENT_USER", QuoteStyle.Ansi)]
    [InlineData("\"a\"\"b\"", "a\"b", QuoteStyle.Ansi)]
    [InlineData("\"select\"", "select", QuoteStyle.Ansi)]
    [InlineData("Owner$1", "owner$1", QuoteStyle.Ansi)]
    public void BuildConfiguration_NormalizesDefaultOwner(string? rawOwner, string? expectedName, QuoteStyle expectedQuoteStyle)
    {
        PgConfig config = BuildWithDefaultOwner(rawOwner);

        Assert.Equal(expectedName == null ? null : new Identifier(expectedName, expectedQuoteStyle), config.DefaultOwner);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"\"")]
    [InlineData("CURRENT_USER")]
    [InlineData("current_role")]
    [InlineData("Session_User")]
    [InlineData("public")]
    [InlineData("\"public\"")]
    [InlineData("NONE")]
    [InlineData("two words")]
    public void BuildConfiguration_RejectsDefaultOwnersThatAreNotNamedRoles(string rawOwner)
    {
        var error = Assert.Throws<ConfigurationException.InvalidDefaultOwner>(() => BuildWithDefaultOwner(rawOwner));

        Assert.Contains($"'{rawOwner}'", error.Message);
    }

    [Fact]
    public void BuildConfiguration_LoadsPostgresLibraryYaml()
    {
        string yamlPath = FindRepositoryResource(
            Path.Combine("test", "Resources", "TestSchemas", "Postgres", "Library", "Initial", "database-manager.yaml"));
        ConfigParsing.Config rawConfig = Serialization.ParseConfig<ConfigParsing.Config>(yamlPath);
        rawConfig.Credentials!.Port = "1";
        rawConfig.Credentials.ConnectionTimeout = 1;

        PgConfig config = new PgConfigurationBuilder().BuildConfiguration(
            Path.GetDirectoryName(yamlPath)!,
            rawConfig,
            new TestEnvironmentReader([]),
            new MockFileSystem(),
            false,
            NullLogger.Instance);

        Assert.Equal(SqlDialect.Postgres, config.Dialect);
        Assert.Equal("postgres", config.CatalogName);
        Assert.Equal(3, config.Schemas.Count);
        Assert.Contains(config.Schemas.Values, schema => schema.SchemaName.Name == "library_catalog");
        Assert.Equal(new Identifier("admin"), config.DefaultOwner);
        Assert.False(config.DatabaseAvailable);
    }

    [Fact]
    public void Parsing_DeserializesPostgresSettings()
    {
        ConfigParsing.Config config = Serialization.ParseConfig<ConfigParsing.Config>("""
            Dialect: Postgres
            Catalog: sample
            Credentials:
              HostName: localhost
              UserName: postgres
              SslMode: VerifyFull
            SearchPath:
            - public
            - "\"MixedCase\""

            ServerDefaults:
              TableAccessMethod: heap
              Tablespace: ""
            """, "in-memory.yaml");

        Assert.Equal("VerifyFull", config.Credentials!.SslMode);
        Assert.Equal(["public", "\"MixedCase\""], config.SearchPath!);
        Assert.Equal("heap", config.ServerDefaults.TableAccessMethod);
        Assert.Equal("", config.ServerDefaults.Tablespace);
    }

    private static PgConfig BuildWithDefaultOwner(string? rawOwner)
    {
        var builder = new PgConfigurationBuilder();
        ConfigParsing.Config rawConfig = builder.GetDefaultConfig(Path.GetTempPath());
        rawConfig.Credentials!.Port = "1";
        rawConfig.Credentials.ConnectionTimeout = 1;
        rawConfig.DefaultOwner = rawOwner;
        return builder.BuildConfiguration(Path.GetTempPath(), rawConfig, new TestEnvironmentReader([]), new MockFileSystem(), false, NullLogger.Instance);
    }

    private static string FindRepositoryResource(string relativePath)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            string candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Could not locate repository resource '{relativePath}'.");
    }
}
