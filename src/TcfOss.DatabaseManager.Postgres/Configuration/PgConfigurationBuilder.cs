using Microsoft.Extensions.Logging;
using Npgsql;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO.JsonConverters;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using ConfigParsing = TcfOss.DatabaseManager.Core.Configuration.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Configuration;

public sealed partial class PgConfigurationBuilder : ConfigurationBuilder<PgConfig>
{
    public override ConfigParsing.Config GetDefaultConfig(string rootDirectory)
    {
        return new ConfigParsing.Config
        {
            ProjectDirectory = rootDirectory,
            Catalog = "postgres",
            QuoteStyle = QuoteStyle.Ansi,
            Dialect = SqlDialect.Postgres,
            Credentials = new ConfigParsing.Credentials
            {
                Hostname = "localhost",
                Username = Environment.UserName,
                Password = null,
                Port = "5432",
                ConnectionTimeout = DefaultTimeoutSeconds,
                SslMode = nameof(SslMode.Prefer)
            }
        };
    }

    public override PgConfig BuildConfiguration(
        string rootDirectory,
        ConfigParsing.Config rawConfig,
        EnvironmentVariableReaderBase environmentVariableReader,
        bool relaxed,
        ILogger logger)
    {
        PgDatabaseCredentials credentials = ExtractDatabaseCredentials(rawConfig, environmentVariableReader);
        Dictionary<string, object> otherInformation = GetOtherInformation(rawConfig, credentials, logger);
        return new PgConfigLoader(logger).LoadConfig(rootDirectory, rawConfig, otherInformation, relaxed);
    }

    private static PgDatabaseCredentials ExtractDatabaseCredentials(
        ConfigParsing.Config rawConfig,
        EnvironmentVariableReaderBase environmentVariableReader)
    {
        if (string.IsNullOrWhiteSpace(rawConfig.Catalog))
        {
            throw new ConfigurationException.MissingFieldException("Catalog");
        }
        if (rawConfig.Credentials == null)
        {
            throw new ConfigurationException.MissingFieldException("Credentials");
        }
        if (string.IsNullOrWhiteSpace(rawConfig.Credentials.Hostname))
        {
            throw new ConfigurationException.MissingFieldException("Credentials.Hostname");
        }

        string? portValue = rawConfig.Credentials.Port == null
            ? "5432"
            : environmentVariableReader.SubstituteVariables(rawConfig.Credentials.Port);
        if (!int.TryParse(portValue, out int port) || port is < 1 or > 65535)
        {
            throw new ConfigurationException.InvalidPortException(portValue ?? "");
        }

        string username = rawConfig.Credentials.Username == null
            ? Environment.UserName
            : environmentVariableReader.SubstituteVariables(rawConfig.Credentials.Username);
        if (string.IsNullOrWhiteSpace(username))
        {
            throw new ConfigurationException.MissingFieldException("Credentials.Username");
        }

        int connectionTimeout = rawConfig.Credentials.ConnectionTimeout ?? DefaultTimeoutSeconds;
        if (connectionTimeout <= 0)
        {
            throw new ConfigurationException.InvalidFieldOneOfException(
                "Credentials.ConnectionTimeout", connectionTimeout, ["positive integer"]);
        }

        string? sslModeValue = rawConfig.Credentials.SslMode == null
            ? nameof(SslMode.Prefer)
            : environmentVariableReader.SubstituteVariables(rawConfig.Credentials.SslMode);
        if (!Enum.TryParse(sslModeValue, ignoreCase: true, out SslMode sslMode)
            || !Enum.IsDefined(sslMode))
        {
            throw new ConfigurationException.InvalidFieldOneOfException(
                "Credentials.SslMode", sslModeValue, Enum.GetNames<SslMode>());
        }

        string hostname = environmentVariableReader.SubstituteVariables(rawConfig.Credentials.Hostname);
        if (string.IsNullOrWhiteSpace(hostname))
        {
            throw new ConfigurationException.MissingFieldException("Credentials.Hostname");
        }

        return new PgDatabaseCredentials
        {
            Hostname = hostname,
            Port = port,
            Username = username,
            Password = rawConfig.Credentials.Password == null
                ? null
                : environmentVariableReader.SubstituteVariables(rawConfig.Credentials.Password),
            ConnectionTimeout = connectionTimeout,
            SslMode = sslMode,
            DatabaseName = rawConfig.Catalog
        };
    }

    private static Dictionary<string, object> GetOtherInformation(
        ConfigParsing.Config rawConfig,
        PgDatabaseCredentials credentials,
        ILogger logger)
    {
        bool databaseAvailable = false;
        Version version = GetFallbackVersion(rawConfig.Version);
        PgServerDefaults? serverDefaults = null;
        SqlValueList<Identifier> searchPath = GetConfiguredSearchPath(rawConfig.Postgres, credentials.Username);

        using var connection = new NpgsqlConnection(credentials.ConnectionString);
        try
        {
            connection.Open();
            databaseAvailable = true;
        }
        catch (NpgsqlException exception)
        {
            serverDefaults = new FallbackDatabaseDefaultLoader(logger).GetServerDefaults();
            s_logCouldNotConnect(
                logger, credentials.Hostname, credentials.Port, credentials.DatabaseName, credentials.Username, exception);
        }

        if (databaseAvailable)
        {
            var defaultLoader = new PgDatabaseDefaultLoader(connection);
            version = defaultLoader.GetVersion();
            if (rawConfig.Postgres?.SearchPath != null)
            {
                searchPath = GetConfiguredSearchPath(rawConfig.Postgres, credentials.Username);
                defaultLoader.SetSearchPath(searchPath);
            }
            else
            {
                searchPath = defaultLoader.GetSearchPath();
            }
            serverDefaults = defaultLoader.GetServerDefaults();
        }

        return new Dictionary<string, object>
        {
            ["DatabaseCredentials"] = credentials,
            ["DatabaseAvailable"] = databaseAvailable,
            ["Version"] = version,
            ["ServerDefaults"] = ApplyOverrides(serverDefaults
                ?? throw new InvalidOperationException("PostgreSQL server defaults were not loaded."), rawConfig.Postgres?.ServerDefaults),
            ["SearchPath"] = FoldSearchPath(searchPath)
        };
    }

    private static Version GetFallbackVersion(string? configuredVersion)
    {
        return Version.TryParse(configuredVersion, out Version? version)
            ? version
            : new Version(18, 0);
    }

    private static SqlValueList<Identifier> GetConfiguredSearchPath(ConfigParsing.PgSettings? settings, string username)
    {
        if (settings?.SearchPath == null)
        {
            return [new Identifier(username, QuoteStyle.Ansi), new Identifier("public")];
        }

        return
        [
            .. settings.SearchPath.Select(entry => entry == "$user"
                ? new Identifier(username, QuoteStyle.Ansi)
                : IdentifierConverter.Parse(entry))
        ];
    }

    private static SqlValueList<Identifier> FoldSearchPath(SqlValueList<Identifier> searchPath)
    {
        return
        [
            .. searchPath.Select(schema => schema with
            {
                Name = Handle.GetNamePart(schema, NameHandling.Postgres)
            })
        ];
    }

    private static PgServerDefaults ApplyOverrides(
        PgServerDefaults defaults,
        ConfigParsing.PgServerDefaultsOverrides? overrides)
    {
        if (overrides == null)
        {
            return defaults;
        }

        return defaults with
        {
            Float8PassByValue = overrides.Float8PassByValue ?? defaults.Float8PassByValue,
            TableAccessMethod = GetIdentifier(overrides.TableAccessMethod, defaults.TableAccessMethod, "Postgres.ServerDefaults.TableAccessMethod"),
            CatalogTablespace = GetIdentifier(overrides.CatalogTablespace, defaults.CatalogTablespace, "Postgres.ServerDefaults.CatalogTablespace"),
            Tablespace = GetTablespace(overrides.Tablespace, defaults.Tablespace),
            DatabaseEncoding = GetStringOverride(overrides.DatabaseEncoding, defaults.DatabaseEncoding, "Postgres.ServerDefaults.DatabaseEncoding"),
            DatabaseCollation = GetStringOverride(overrides.DatabaseCollation, defaults.DatabaseCollation, "Postgres.ServerDefaults.DatabaseCollation"),
            DatabaseCharacterType = GetStringOverride(overrides.DatabaseCharacterType, defaults.DatabaseCharacterType, "Postgres.ServerDefaults.DatabaseCharacterType")
        };
    }

    private static Identifier GetIdentifier(string? value, Identifier defaultValue, string fieldName)
    {
        if (value == null)
        {
            return defaultValue;
        }
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ConfigurationException.MissingFieldException(fieldName);
        }
        return new Identifier(value);
    }

    private static Identifier? GetTablespace(string? value, Identifier? defaultValue)
    {
        if (value == null)
        {
            return defaultValue;
        }
        if (value.Length == 0)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ConfigurationException.MissingFieldException("Postgres.ServerDefaults.Tablespace");
        }
        return new Identifier(value);
    }

    private static string GetStringOverride(string? value, string defaultValue, string fieldName)
    {
        if (value == null)
        {
            return defaultValue;
        }
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ConfigurationException.MissingFieldException(fieldName);
        }
        return value;
    }

    [LoggerMessage(
        EventId = 0,
        Level = LogLevel.Warning,
        Message = "Could not connect to PostgreSQL at {Hostname}:{Port}/{DatabaseName} as {Username}. Using configured or fallback server values.")]
    private static partial void s_logCouldNotConnect(
        ILogger logger,
        string hostname,
        int port,
        string databaseName,
        string username,
        Exception exception);
}
