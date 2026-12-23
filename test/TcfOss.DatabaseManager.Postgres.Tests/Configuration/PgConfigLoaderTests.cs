using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Tests.Fixtures;
using ConfigParsing = TcfOss.DatabaseManager.Core.Configuration.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Tests.Configuration;

public class PgConfigLoaderTests
{
    [Fact]
    public void LoadConfig_OmittedQuoteStyleAndProjectDirectoryUseDefaults()
    {
        ConfigParsing.Config rawConfig = CreateRawConfig();
        rawConfig.QuoteStyle = null;
        rawConfig.ProjectDirectory = null;
        string configDirectory = Path.GetFullPath(Path.GetTempPath());

        PgConfig config = PgConfigHelpers.GetPgConfigLoader().LoadConfig(
            configDirectory, rawConfig, CreateOtherInformation());

        Assert.Equal(QuoteStyle.Ansi, config.QuoteStyle);
        Assert.Equal(configDirectory, config.ProjectDirectory);
    }

    [Fact]
    public void LoadConfig_MergesNormalizationAndDifferFormattingOverrides()
    {
        ConfigParsing.Config rawConfig = CreateRawConfig();
        rawConfig.ViewNormalizationSettings = new ConfigParsing.NormalizationSettings
        {
            IdentifierQuotationHandling = IdentifierQuotationHandling.Always
        };
        rawConfig.DifferFormatting = new ConfigParsing.DifferFormattingSettings { TerminateStatements = false };

        PgConfig config = PgConfigHelpers.GetPgConfigLoader().LoadConfig(
            Path.GetTempPath(), rawConfig, CreateOtherInformation());

        Assert.Equal(IdentifierQuotationHandling.Always, config.NormalizationSettings.IdentifierQuotationHandling);
        Assert.False(config.DifferFormatting.TerminateStatements);
        Assert.Equal(new DifferFormattingSettings().OmitModifiersIfDefault, config.DifferFormatting.OmitModifiersIfDefault);
    }

    [Fact]
    public void LoadConfig_UsesConfiguredFormattingAndParseSettings()
    {
        ConfigParsing.Config rawConfig = CreateRawConfig();
        var formatting = new FormattingSettings { ObjectNamePrefixWithSchema = true };
        var parseSettings = new ParseSettings { RemoveSlashesBeforeQuotesColumnDefault = true };
        rawConfig.Formatting = formatting;
        rawConfig.ParseSettings = parseSettings;

        PgConfig config = PgConfigHelpers.GetPgConfigLoader().LoadConfig(
            Path.GetTempPath(), rawConfig, CreateOtherInformation());

        Assert.Same(formatting, config.Formatting);
        Assert.Same(parseSettings, config.ParseSettings);
    }

    [Theory]
    [InlineData("Admin", "Admin", QuoteStyle.Ansi)]
    [InlineData("select", "select", QuoteStyle.None)]
    public void LoadConfig_UnquotedProjectDefaultOwnerNeedingQuotesUsesAnsiOnlyForUppercase(
        string rawOwner, string expectedName, QuoteStyle expectedQuoteStyle)
    {
        ConfigParsing.Config rawConfig = CreateRawConfig();
        rawConfig.QuoteStyle = QuoteStyle.None;
        rawConfig.DefaultOwner = $"\"{rawOwner}\"";

        PgConfig config = PgConfigHelpers.GetPgConfigLoader().LoadConfig(
            Path.GetTempPath(), rawConfig, CreateOtherInformation());

        Assert.Equal(new Identifier(expectedName, expectedQuoteStyle), config.DefaultOwner);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void LoadConfig_RejectsMissingCatalog(string? catalog)
    {
        ConfigParsing.Config rawConfig = CreateRawConfig();
        rawConfig.Catalog = catalog;

        var error = Assert.Throws<ConfigurationException.MissingFieldException>(() =>
            PgConfigHelpers.GetPgConfigLoader().LoadConfig(Path.GetTempPath(), rawConfig, CreateOtherInformation()));

        Assert.Contains("Catalog", error.Message);
    }

    [Theory]
    [InlineData(" ", "library", "Schema.SchemaName")]
    [InlineData("library", " ", "Schema.RootPath")]
    public void LoadConfig_RejectsSchemaMappingWithMissingField(string schemaName, string rootPath, string fieldName)
    {
        ConfigParsing.Config rawConfig = CreateRawConfig();
        rawConfig.Schemas = [new ConfigParsing.SchemaMapping { SchemaName = schemaName, RootPath = rootPath }];

        var error = Assert.Throws<ConfigurationException.MissingFieldException>(() =>
            PgConfigHelpers.GetPgConfigLoader().LoadConfig(Path.GetTempPath(), rawConfig, CreateOtherInformation()));

        Assert.Contains(fieldName, error.Message);
    }

    private static ConfigParsing.Config CreateRawConfig()
    {
        return new PgConfigurationBuilder().GetDefaultConfig(Path.GetTempPath());
    }

    private static Dictionary<string, object> CreateOtherInformation()
    {
        return new Dictionary<string, object>
        {
            ["DatabaseCredentials"] = new PgDatabaseCredentials
            {
                Hostname = "localhost",
                Port = 5432,
                Username = "postgres",
                ConnectionTimeout = 1,
                SslMode = SslMode.Disable,
                DatabaseName = "postgres"
            },
            ["DatabaseAvailable"] = false,
            ["Version"] = new Version(18, 0),
            ["ServerDefaults"] = new FallbackDatabaseDefaultLoader(NullLogger.Instance).GetServerDefaults(),
            ["SearchPath"] = new SqlValueList<Identifier>([new Identifier("public")])
        };
    }
}
