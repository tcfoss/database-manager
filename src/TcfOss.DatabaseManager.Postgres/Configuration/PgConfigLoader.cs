using System.IO.Abstractions;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using ConfigParsing = TcfOss.DatabaseManager.Core.Configuration.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Configuration;

public sealed partial class PgConfigLoader(ILogger logger, IFileSystem? fileSystem = null)
    : ConfigLoaderBase<PgConfig, PgSchemaMapping>(logger, fileSystem)
{
    public override PgConfig LoadConfig(
        string configDirectory,
        ConfigParsing.Config rawConfig,
        Dictionary<string, object> otherInformation,
        bool relaxed = false)
    {
        if (string.IsNullOrWhiteSpace(rawConfig.Catalog))
        {
            throw new ConfigurationException.MissingFieldException("Catalog");
        }

        QuoteStyle quoteStyle = rawConfig.QuoteStyle ?? QuoteStyle.Ansi;
        var catalog = new CatalogIdentifier(rawConfig.Catalog, quoteStyle);
        string projectDirectory = (rawConfig.ProjectDirectory ?? configDirectory).GetAbsolutePath(configDirectory);
        Dictionary<SchemaIdentifier, PgSchemaMapping> schemas =
            GetSchemaMappings(rawConfig.Schemas, catalog, quoteStyle, projectDirectory, otherInformation);

        return new PgConfig
        {
            ProjectDirectory = projectDirectory,
            Catalog = catalog,
            CatalogName = Handle.GetNamePart(catalog, NameHandling.Postgres),
            Dialect = rawConfig.Dialect,
            QuoteStyle = quoteStyle,
            DatabaseAvailable = (bool)otherInformation["DatabaseAvailable"],
            DatabaseCredentials = (PgDatabaseCredentials)otherInformation["DatabaseCredentials"],
            Version = (Version)otherInformation["Version"],
            ServerDefaults = (PgServerDefaults)otherInformation["ServerDefaults"],
            SearchPath = (SqlValueList<Identifier>)otherInformation["SearchPath"],
            AttributeDefaults = GetAttributeDefaults(rawConfig.AttributeDefaults),
            ValidationSettings = new ValidationSettings(),
            NormalizationSettings = rawConfig.ViewNormalizationSettings == null
                ? DefaultSettings.GetNormalizationDefaults()
                : MergeNormalizationSettings(DefaultSettings.GetNormalizationDefaults(), rawConfig.ViewNormalizationSettings),
            Formatting = rawConfig.Formatting ?? new(),
            DifferFormatting = rawConfig.DifferFormatting == null
                ? new()
                : MergeDifferFormattingSettings(new(), rawConfig.DifferFormatting),
            ParseSettings = rawConfig.ParseSettings ?? new(),
            NameHandling = NameHandling.Postgres,
            Logging = rawConfig.Logging,
            MinPoolSize = rawConfig.MinPoolSize,
            MaxPoolSize = rawConfig.MaxPoolSize,
            Schemas = schemas,
            DefaultOwner = GetDefaultOwner(rawConfig.DefaultOwner, quoteStyle)
        };
    }

    protected override (SchemaIdentifier, PgSchemaMapping) GetSchemaMapping(
        ConfigParsing.SchemaMapping rawSchema,
        CatalogIdentifier catalogId,
        QuoteStyle quoteStyle,
        string projectDirectory,
        Dictionary<string, object> otherInformation)
    {
        if (string.IsNullOrWhiteSpace(rawSchema.SchemaName))
        {
            throw new ConfigurationException.MissingFieldException("Schema.SchemaName");
        }
        if (string.IsNullOrWhiteSpace(rawSchema.RootPath))
        {
            throw new ConfigurationException.MissingFieldException("Schema.RootPath");
        }

        var schema = new SchemaIdentifier(rawSchema.SchemaName, catalogId, quoteStyle);
        string rootPath = rawSchema.RootPath.GetAbsolutePath(projectDirectory);
        DeployScript[] deployScripts = GetDeployScripts(rawSchema.DeployScripts, schema, new DirectoryInfo(rootPath));
        var mapping = new PgSchemaMapping
        {
            SchemaName = schema,
            RootPath = rootPath,
            IncludeFilePatterns = rawSchema.IncludeFilePatterns,
            ExcludeFilePatterns = rawSchema.ExcludeFilePatterns,
            ExcludeDatabaseObjectNames = rawSchema.ExcludeDatabaseObjectNames,
            Refactors = GetRefactors(schema, rootPath, rawSchema.RefactorFiles, quoteStyle),
            DeployScripts = deployScripts
        };
        return (schema, mapping);
    }

    /// <summary>
    /// Parses and normalizes <c>DefaultOwner</c> so that it compares equal to role names normalized by
    /// <c>PgDeclarativeAlterBuilder.NormalizeNamedRole</c>.
    /// </summary>
    private static Identifier? GetDefaultOwner(string? rawOwner, QuoteStyle quoteStyle)
    {
        if (rawOwner == null)
        {
            return null;
        }

        string trimmed = rawOwner.Trim();
        bool quoted = trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"';
        if (!quoted && !UnquotedRoleRegex().IsMatch(trimmed))
        {
            throw new ConfigurationException.InvalidDefaultOwner(rawOwner);
        }
        string name = quoted
            ? trimmed[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal)
            : trimmed.ToLowerInvariant();
        if (!quoted && name is "current_user" or "current_role" or "session_user"
            || name is "" or "public" or "none")
        {
            throw new ConfigurationException.InvalidDefaultOwner(rawOwner);
        }

        bool hasUppercase = name.AsSpan().ContainsAnyInRange('A', 'Z');
        bool needsQuotes = hasUppercase
            || !StandardIdentifierRegex().IsMatch(name)
            || new PgFunctionNameProvider().IsReservedKeyword(name);
        QuoteStyle ownerQuoteStyle = !needsQuotes ? QuoteStyle.None
            : quoteStyle != QuoteStyle.None ? quoteStyle
            : hasUppercase ? QuoteStyle.Ansi
            : QuoteStyle.None;
        return new Identifier(name, ownerQuoteStyle);
    }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_$]*$")]
    private static partial Regex UnquotedRoleRegex();

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex StandardIdentifierRegex();

    private static PgAttributeDefaults GetAttributeDefaults(ConfigParsing.AttributeDefaults? overrides)
    {
        PgAttributeDefaults defaults = DefaultSettings.GetAttributeDefaults();
        if (overrides == null)
        {
            return defaults;
        }

        return defaults with
        {
            IndexMethod = ResolveIndexMethod(overrides.IndexMethod, defaults.IndexMethod),
            ForeignKeyOnUpdate = ResolveReferentialAction(overrides.ForeignKeyOnUpdate, defaults.ForeignKeyOnUpdate, "ForeignKeyOnUpdate"),
            ForeignKeyOnDelete = ResolveReferentialAction(overrides.ForeignKeyOnDelete, defaults.ForeignKeyOnDelete, "ForeignKeyOnDelete"),
            FunctionDataRelation = ResolveSqlDataRelation(overrides.FunctionDataRelation, defaults.FunctionDataRelation, "FunctionDataRelation"),
            ProcedureDataRelation = ResolveSqlDataRelation(overrides.ProcedureDataRelation, defaults.ProcedureDataRelation, "ProcedureDataRelation"),
            FunctionSecurityContext = ResolveSecurityContext(overrides.FunctionSecurityContext ?? ConfigParsing.Attributes.SecurityContext.NotSet, defaults.FunctionSecurityContext, "FunctionSecurityContext"),
            ProcedureSecurityContext = ResolveSecurityContext(overrides.ProcedureSecurityContext ?? ConfigParsing.Attributes.SecurityContext.NotSet, defaults.ProcedureSecurityContext, "ProcedureSecurityContext"),
            ViewSecurityContext = ResolveSecurityContext(overrides.ViewSecurityContext ?? ConfigParsing.Attributes.SecurityContext.NotSet, defaults.ViewSecurityContext, "ViewSecurityContext"),
            FunctionParameterDirection = ResolveRoutineParameterDirection(overrides.FunctionParameterDirection, defaults.FunctionParameterDirection, "FunctionParameterDirection"),
            ProcedureParameterDirection = ResolveRoutineParameterDirection(overrides.ProcedureParameterDirection, defaults.ProcedureParameterDirection, "ProcedureParameterDirection")
        };
    }
}
