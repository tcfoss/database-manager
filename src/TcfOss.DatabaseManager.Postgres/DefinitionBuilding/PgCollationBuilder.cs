using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

/// <summary>Applies PostgreSQL's <c>DefineCollation</c> defaults and validation to a declared collation.</summary>
internal static class PgCollationBuilder
{
    public static PgCollation Build(Declaration<CreateCollation.Defined> declaration)
    {
        (ObjectIdentifier name, CreateCollation.Defined statement, SourceRef source) = declaration;

        var seen = new BuilderDuplicateGuard("collation", name);
        PgCollationProvider provider = PgCollationProvider.Libc;
        string? locale = null;
        string? lcCollate = null;
        string? lcCtype = null;
        bool deterministic = true;
        string? rules = null;
        string? version = null;

        foreach (PgStatementCollationOption option in statement.Options)
        {
            seen.AddGuarded(option.Name.Text, source);
            switch (option)
            {
                case PgStatementCollationOption.Provider value:
                    provider = value.Value;
                    break;
                case PgStatementCollationOption.Locale value:
                    locale = value.Text;
                    break;
                case PgStatementCollationOption.LcCollate value:
                    lcCollate = value.Text;
                    break;
                case PgStatementCollationOption.LcCtype value:
                    lcCtype = value.Text;
                    break;
                case PgStatementCollationOption.Deterministic value:
                    deterministic = value.Value;
                    break;
                case PgStatementCollationOption.Rules value:
                    rules = value.Text;
                    break;
                case PgStatementCollationOption.Version value:
                    version = value.Text;
                    break;
            }
        }

        if (locale != null && (lcCollate != null || lcCtype != null))
        {
            throw new DefinitionException.InvalidCollation(name, "LOCALE cannot be specified together with LC_COLLATE or LC_CTYPE", source);
        }
        if (provider == PgCollationProvider.Libc)
        {
            lcCollate ??= locale ?? throw MissingOption(name, provider, PgCollationOptionName.LcCollate, source);
            lcCtype ??= locale ?? throw MissingOption(name, provider, PgCollationOptionName.LcCtype, source);
            locale = null;
        }
        else
        {
            // PostgreSQL stores these for other providers, but they have no effect and pg_dump cannot reproduce them.
            if (lcCollate != null || lcCtype != null)
            {
                throw new DefinitionException.InvalidCollation(name,
                    $"LC_COLLATE and LC_CTYPE require the {PgCollationProvider.Libc} provider; use LOCALE instead", source);
            }
            if (locale == null)
            {
                throw MissingOption(name, provider, PgCollationOptionName.Locale, source);
            }
            if (provider == PgCollationProvider.BuiltIn)
            {
                locale = CanonicalizeBuiltinLocale(name, locale, source);
            }
        }
        if (!deterministic && provider != PgCollationProvider.Icu)
        {
            throw new DefinitionException.InvalidCollation(name,
                $"nondeterministic collations require the {PgCollationProvider.Icu} provider", source);
        }
        if (rules != null && provider != PgCollationProvider.Icu)
        {
            throw new DefinitionException.InvalidCollation(name, $"RULES requires the {PgCollationProvider.Icu} provider", source);
        }

        return new PgCollation(name, provider, locale, lcCollate, lcCtype)
        {
            Deterministic = deterministic,
            Rules = rules,
            Version = version,
        };
    }

    private static string CanonicalizeBuiltinLocale(ObjectIdentifier name, string locale, SourceRef source)
    {
        return locale switch
        {
            "C" => "C",
            "C.UTF-8" or "C.UTF8" => "C.UTF-8",
            "PG_UNICODE_FAST" => "PG_UNICODE_FAST",
            _ => throw new DefinitionException.InvalidCollation(name,
                $"'{locale}' is not a locale of the {PgCollationProvider.BuiltIn} provider (use 'C', 'C.UTF-8', or 'PG_UNICODE_FAST')", source),
        };
    }

    private static DefinitionException.InvalidCollation MissingOption(ObjectIdentifier name, PgCollationProvider provider,
        PgCollationOptionName option, SourceRef source)
    {
        return new DefinitionException.InvalidCollation(name, $"{option} must be specified for the {provider} provider", source);
    }
}
