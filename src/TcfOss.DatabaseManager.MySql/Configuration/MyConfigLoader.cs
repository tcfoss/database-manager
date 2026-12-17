using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using ConfigParsing = TcfOss.DatabaseManager.Core.Configuration.Parsing;

namespace TcfOss.DatabaseManager.MySql.Configuration;

public class MyConfigLoader(ILogger logger, IFileSystem? fileSystem = null)
    : ConfigLoaderBase<MyConfig, MySchemaMapping>(logger, fileSystem), IConfigLoader<MyConfig, MySchemaMapping>
{
    public virtual Version DefaultVersion { get; } = new(8, 4, 6);

    public override MyConfig LoadConfig(
        string configDirectory,
        ConfigParsing.Config rawConfig,
        Dictionary<string, object> otherInformation,
        bool relaxed = false)
    {
        QuoteStyle quoteStyle = rawConfig.QuoteStyle ?? QuoteStyle.Backticks;
        var catalogIdentifier = new CatalogIdentifier(rawConfig.Catalog ?? "def", quoteStyle);
        string projectDirectory = (rawConfig.ProjectDirectory ?? configDirectory).GetAbsolutePath(configDirectory);

        SchemaDefaults serverDefaults = (SchemaDefaults)otherInformation["ServerDefaults"];

        Dictionary<string, CharacterSetSpec> characterSets = (Dictionary<string, CharacterSetSpec>)otherInformation["CharacterSets"];

        DatabaseCredentials credentials = (DatabaseCredentials)otherInformation["DatabaseCredentials"];

        bool databaseAvailable = (bool)otherInformation["DatabaseAvailable"];
        Version version = (Version)otherInformation["Version"];

        Dictionary<SchemaIdentifier, MySchemaMapping> schemaMappings = GetSchemaMappings(rawConfig.Schemas, catalogIdentifier, quoteStyle, projectDirectory, otherInformation);

        MyAttributeDefaults attributeDefaults = GetAttributeDefaults();
        if (rawConfig.AttributeDefaults != null)
        {
            attributeDefaults = MergeAttributeDefaults(attributeDefaults, rawConfig.AttributeDefaults);
        }

        ParseSettings parseSettings;
        if (rawConfig.ParseSettings != null)
        {
            parseSettings = rawConfig.ParseSettings;
        }
        else
        {
            parseSettings = new ParseSettings()
            {
                RemoveSlashesBeforeQuotesGenerationExpression = rawConfig.Dialect == SqlDialect.MySql,
                RemoveSlashesBeforeQuotesColumnDefault = rawConfig.Dialect == SqlDialect.MySql
            };
        }

        NormalizationSettings viewNormalizationSettings = GetViewNormalizationDefaults();
        if (rawConfig.ViewNormalizationSettings != null)
        {
            viewNormalizationSettings = MergeNormalizationSettings(viewNormalizationSettings, rawConfig.ViewNormalizationSettings);
        }

        DifferFormattingSettings differFormattingSettings = GetDifferFormattingDefaults();
        if (rawConfig.DifferFormatting != null)
        {
            differFormattingSettings = MergeDifferFormattingSettings(differFormattingSettings, rawConfig.DifferFormatting);
        }

        return new MyConfig
        {
            ProjectDirectory = projectDirectory,
            Catalog = catalogIdentifier,
            Dialect = rawConfig.Dialect,
            Version = version,
            QuoteStyle = quoteStyle,
            ServerDefaults = serverDefaults,
            Schemas = schemaMappings,
            CharacterSets = characterSets,
            Formatting = rawConfig.Formatting ?? new(),
            DifferFormatting = differFormattingSettings,
            DefaultDefiner = CreateDefiner(rawConfig.DefaultDefinerAccount, rawConfig.DefaultDefinerHost),
            DatabaseCredentials = credentials,
            ValidationSettings = relaxed ? GetRelaxedValidationSettings() : GetValidationSettings(),
            AttributeDefaults = attributeDefaults,
            ParseSettings = parseSettings,
            NormalizationSettings = viewNormalizationSettings,
            NameHandling = NameHandling.Lowercase,
            Logging = rawConfig.Logging,
            DatabaseAvailable = databaseAvailable,
            MinPoolSize = rawConfig.MinPoolSize,
            MaxPoolSize = rawConfig.MaxPoolSize
        };
    }

    protected override (SchemaIdentifier, MySchemaMapping) GetSchemaMapping(ConfigParsing.SchemaMapping rawSchema, CatalogIdentifier catalogId, QuoteStyle quoteStyle, string projectDirectory, Dictionary<string, object> otherInformation)
    {
        if (string.IsNullOrWhiteSpace(rawSchema.RootPath))
        {
            throw new ConfigurationException.MissingFieldException("Schema.RootPath");
        }
        if (string.IsNullOrWhiteSpace(rawSchema.SchemaName))
        {
            throw new ConfigurationException.MissingFieldException("Schema.SchemaName");
        }

        var schemaId = new SchemaIdentifier(rawSchema.SchemaName, catalogId, quoteStyle);
        string schemaRootPath = rawSchema.RootPath.GetAbsolutePath(projectDirectory);
        DeployScript[] deployScripts = GetDeployScripts(rawSchema.DeployScripts, schemaId, new DirectoryInfo(schemaRootPath));

        SchemaDefaults schemaDefaults = ((Dictionary<string, SchemaDefaults>)otherInformation["SchemaDefaults"])[rawSchema.SchemaName];

        var schemaMapping = new MySchemaMapping
        {
            SchemaName = new SchemaIdentifier(rawSchema.SchemaName, catalogId, quoteStyle),
            RootPath = schemaRootPath,
            IncludeFilePatterns = rawSchema.IncludeFilePatterns,
            ExcludeFilePatterns = rawSchema.ExcludeFilePatterns,
            ExcludeDatabaseObjectNames = rawSchema.ExcludeDatabaseObjectNames,
            Refactors = GetRefactors(schemaId, schemaRootPath, rawSchema.RefactorFiles, quoteStyle),
            DeployScripts = deployScripts,
            SchemaDefaults = schemaDefaults,
        };
        return (schemaId, schemaMapping);
    }

    protected virtual MyAttributeDefaults GetAttributeDefaults()
    {
        return new MyAttributeDefaults
        {
            NumericAttribute = MySqlNumericAttribute.Signed,
            SignedIntWidth = null,
            UnsignedIntWidth = null,
            SignedBigIntWidth = null,
            UnsignedBigIntWidth = null,
            SignedMediumIntWidth = null,
            UnsignedMediumIntWidth = null,
            SignedSmallIntWidth = null,
            UnsignedSmallIntWidth = null,
            SignedTinyIntWidth = null,
            UnsignedTinyIntWidth = null,
            DecimalPrecision = new NumericLength.PrecisionScale(10, 0),
            FloatPrecision = null,
            DoublePrecision = null,
            YearPrecision = null,
            ForeignKeyOnDelete = ReferentialAction.NoAction,
            ForeignKeyOnUpdate = ReferentialAction.NoAction,
            FunctionDataRelation = SqlDataRelation.ContainsSql,
            ProcedureDataRelation = SqlDataRelation.ContainsSql,
            FunctionParameterDirection = null,
            ProcedureParameterDirection = RoutineParameterDirection.In,
        };
    }

    private static MyAttributeDefaults MergeAttributeDefaults(
        MyAttributeDefaults baseDefaults,
        ConfigParsing.AttributeDefaults overrideDefaults)
    {
        return baseDefaults with
        {
            NumericAttribute = overrideDefaults.NumericAttribute switch
            {
                ConfigParsing.Attributes.MySqlNumericAttribute.Signed => MySqlNumericAttribute.Signed,
                ConfigParsing.Attributes.MySqlNumericAttribute.Unsigned => MySqlNumericAttribute.Unsigned,
                ConfigParsing.Attributes.MySqlNumericAttribute.Zerofill => MySqlNumericAttribute.Zerofill,
                _ => baseDefaults.NumericAttribute
            },
            SignedIntWidth = ApplyIntegerOverride(baseDefaults.SignedIntWidth, overrideDefaults.SignedIntWidth),
            UnsignedIntWidth = ApplyIntegerOverride(baseDefaults.UnsignedIntWidth, overrideDefaults.UnsignedIntWidth),
            SignedBigIntWidth = ApplyIntegerOverride(baseDefaults.SignedBigIntWidth, overrideDefaults.SignedBigIntWidth),
            UnsignedBigIntWidth = ApplyIntegerOverride(baseDefaults.UnsignedBigIntWidth, overrideDefaults.UnsignedBigIntWidth),
            SignedMediumIntWidth = ApplyIntegerOverride(baseDefaults.SignedMediumIntWidth, overrideDefaults.SignedMediumIntWidth),
            UnsignedMediumIntWidth = ApplyIntegerOverride(baseDefaults.UnsignedMediumIntWidth, overrideDefaults.UnsignedMediumIntWidth),
            SignedSmallIntWidth = ApplyIntegerOverride(baseDefaults.SignedSmallIntWidth, overrideDefaults.SignedSmallIntWidth),
            UnsignedSmallIntWidth = ApplyIntegerOverride(baseDefaults.UnsignedSmallIntWidth, overrideDefaults.UnsignedSmallIntWidth),
            SignedTinyIntWidth = ApplyIntegerOverride(baseDefaults.SignedTinyIntWidth, overrideDefaults.SignedTinyIntWidth),
            UnsignedTinyIntWidth = ApplyIntegerOverride(baseDefaults.UnsignedTinyIntWidth, overrideDefaults.UnsignedTinyIntWidth),
            DecimalPrecision = GetNumericLengthFromPrecisionAndScale(overrideDefaults.DecimalPrecision, overrideDefaults.DecimalScale, baseDefaults.DecimalPrecision, "Decimal"),
            FloatPrecision = GetNumericLengthFromPrecisionAndScale(overrideDefaults.FloatPrecision, overrideDefaults.FloatScale, baseDefaults.FloatPrecision, "Float"),
            DoublePrecision = GetNumericLengthFromPrecisionAndScale(overrideDefaults.DoublePrecision, overrideDefaults.DoubleScale, baseDefaults.DoublePrecision, "Double"),
            YearPrecision = ApplyIntegerOverride(baseDefaults.YearPrecision, overrideDefaults.YearPrecision),
            IndexMethod = ResolveIndexMethod(overrideDefaults.IndexMethod, baseDefaults.IndexMethod),
            ForeignKeyOnUpdate = ResolveReferentialAction(overrideDefaults.ForeignKeyOnUpdate, baseDefaults.ForeignKeyOnUpdate, "ForeignKeyOnUpdate"),
            ForeignKeyOnDelete = ResolveReferentialAction(overrideDefaults.ForeignKeyOnDelete, baseDefaults.ForeignKeyOnDelete, "ForeignKeyOnDelete"),
            FunctionDataRelation = ResolveSqlDataRelation(overrideDefaults.FunctionDataRelation, baseDefaults.FunctionDataRelation, "FunctionDataRelation"),
            ProcedureDataRelation = ResolveSqlDataRelation(overrideDefaults.ProcedureDataRelation, baseDefaults.ProcedureDataRelation, "ProcedureDataRelation"),
            FunctionSecurityContext = ResolveSecurityContext(overrideDefaults.FunctionSecurityContext, baseDefaults.FunctionSecurityContext, "FunctionSecurityContext"),
            ProcedureSecurityContext = ResolveSecurityContext(overrideDefaults.ProcedureSecurityContext, baseDefaults.ProcedureSecurityContext, "ProcedureSecurityContext"),
            ViewSecurityContext = ResolveSecurityContext(overrideDefaults.ViewSecurityContext, baseDefaults.ViewSecurityContext, "ViewSecurityContext"),
            FunctionParameterDirection = ResolveRoutineParameterDirection(overrideDefaults.FunctionParameterDirection, baseDefaults.FunctionParameterDirection, "FunctionParameterDirection"),
            ProcedureParameterDirection = ResolveRoutineParameterDirection(overrideDefaults.ProcedureParameterDirection, baseDefaults.ProcedureParameterDirection, "ProcedureParameterDirection"),
            EventEnabledStatus = overrideDefaults.EventEnabledStatus ?? baseDefaults.EventEnabledStatus
        };
    }

    private static uint? ApplyIntegerOverride(uint? baseValue, int? overrideValue)
    {
        if (overrideValue == null)
        {
            return null;
        }
        if (overrideValue >= 0)
        {
            return (uint)overrideValue.Value;
        }
        return baseValue;
    }

    private static NumericLength? GetNumericLengthFromPrecisionAndScale(
        int? precision,
        int? scale,
        NumericLength? defaultValue,
        string label)
    {
        int? finalPrecision = defaultValue is NumericLength.PrecisionScale precisionScale
            ? (int)precisionScale.Length
            : null;
        int? finalScale = defaultValue is NumericLength.PrecisionScale scaleValue
            ? (int)scaleValue.Scale
            : null;

        finalPrecision = precision switch
        {
            null => null,
            >= 0 => precision,
            _ => finalPrecision
        };
        finalScale = scale switch
        {
            null => null,
            >= 0 => scale,
            _ => finalScale
        };

        if (finalPrecision == null && finalScale == null)
        {
            return null;
        }
        if (finalPrecision == null)
        {
            throw new ConfigurationException.InvalidNumericScaleMissingPrecision(label);
        }
        if (finalScale == null)
        {
            return new NumericLength.Precision((uint)finalPrecision.Value);
        }
        if (finalScale > finalPrecision)
        {
            throw new ConfigurationException.InvalidNumericScaleGreaterThanPrecision(label, finalPrecision, finalScale);
        }
        return new NumericLength.PrecisionScale((uint)finalPrecision.Value, (uint)finalScale.Value);
    }

    protected virtual NormalizationSettings GetViewNormalizationDefaults()
    {
        return new NormalizationSettings
        {
            IdentifierQuotationHandling = IdentifierQuotationHandling.Always,
            CteDeclarationNameQuotationHandling = IdentifierQuotationHandling.Always,
            AccountQuoteStyle = ExtendedQuoteStyle.Backticks,
            CastConvertVarcharToChar = true,
            CastAddCharsetToType = true,
        };
    }

    private static DifferFormattingSettings GetDifferFormattingDefaults()
    {
        return new DifferFormattingSettings
        {
            UseDelimiterAroundPrograms = true
        };
    }

    protected virtual ValidationSettings GetValidationSettings()
    {
        return new ValidationSettings()
        {
            AllowCheckOnColumn = false,
            AllowUnnamedIndex = false,
        };
    }

    private static ValidationSettings GetRelaxedValidationSettings()
    {
        return new ValidationSettings
        {
            AllowUniqueOnColumn = true,
            AllowCheckOnColumn = true,

            AllowCreateTableAsSelect = true,
            AllowCreateTableNoColumns = true,
            AllowImplicitDefiner = true,
            AllowMissingDefiner = true,
            AllowMissingSecurityContext = true,
            AllowUnnamedIndex = true,
        };
    }

    private static Definer? CreateDefiner(string? definerAccount, string? definerHost)
    {
        definerAccount = string.IsNullOrWhiteSpace(definerAccount) ? null : definerAccount.Trim();
        definerHost = string.IsNullOrWhiteSpace(definerHost) ? null : definerHost.Trim();

        if (definerAccount == null)
        {
            if (definerHost != null)
            {
                throw new ConfigurationException.DefinerHostWithoutAccount();
            }
            return null;
        }

        if (definerHost != null)
        {
            return new Definer(new Account.IdentityWithHost(ConstructIdentifier(definerAccount), ConstructIdentifier(definerHost)));
        }
        return new Definer(new Account.Identity(ConstructIdentifier(definerAccount)));
    }

    private static ExtendedIdentifier ConstructIdentifier(string rawIdentifier)
    {
        if (rawIdentifier.StartsWith("CURRENT_USER", StringComparison.OrdinalIgnoreCase) ||
            rawIdentifier.StartsWith("CURRENT_ROLE", StringComparison.OrdinalIgnoreCase) ||
            rawIdentifier.StartsWith("SESSION_USER ", StringComparison.OrdinalIgnoreCase))
        {
            throw new ConfigurationException.ImplicitDefiner();
        }

        ExtendedQuoteStyle quote = ExtendedQuoteStyle.None;
        if (rawIdentifier.StartsWith('\''))
        {
            rawIdentifier = rawIdentifier.Trim('\'');
            quote = ExtendedQuoteStyle.SingleQuote;
        }
        else if (rawIdentifier.StartsWith('\"'))
        {
            rawIdentifier = rawIdentifier.Trim('\"');
            quote = ExtendedQuoteStyle.Ansi;
        }
        else if (rawIdentifier.StartsWith('`'))
        {
            rawIdentifier = rawIdentifier.Trim('`');
            quote = ExtendedQuoteStyle.Backticks;
        }
        else if (rawIdentifier.StartsWith('['))
        {
            rawIdentifier = rawIdentifier.Trim('[', ']');
            quote = ExtendedQuoteStyle.Brackets;
        }

        return new ExtendedIdentifier(rawIdentifier, quote);
    }
}
