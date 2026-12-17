using System.Collections.Immutable;
using TcfOss.DatabaseManager.Core.BuiltIn;

namespace TcfOss.DatabaseManager.Postgres.BuiltIn;

public class PgFunctionNameProvider : IFunctionNameProvider
{
    private static readonly FunctionNameProvider s_sharedProvider = new();
    private static readonly ImmutableHashSet<string> s_functionsWithoutParentheses = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP", "LOCALTIME", "LOCALTIMESTAMP",
        "CURRENT_ROLE", "CURRENT_USER", "SESSION_USER", "SYSTEM_USER", "USER",
        "CURRENT_CATALOG", "CURRENT_SCHEMA");

    // Grammar constructs that PostgreSQL maps to pg_catalog routines (or to dedicated nodes) rather than resolving
    // by name. SUBSTRING and OVERLAY are omitted: their plain argument-list forms are ordinary routine lookups.
    private static readonly ImmutableHashSet<string> s_keywordFunctions = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "COALESCE", "GREATEST", "LEAST", "NULLIF", "EXTRACT", "NORMALIZE", "TREAT", "TRIM", "GROUPING",
        "MERGE_ACTION", "XMLCONCAT", "XMLELEMENT", "XMLEXISTS", "XMLFOREST", "XMLPARSE", "XMLPI", "XMLROOT",
        "XMLSERIALIZE", "JSON", "JSON_ARRAY", "JSON_ARRAYAGG", "JSON_EXISTS", "JSON_OBJECT", "JSON_OBJECTAGG",
        "JSON_QUERY", "JSON_SCALAR", "JSON_SERIALIZE", "JSON_VALUE");

    // A curated subset of pg_catalog routines. Names that are also common identifiers (geometric, network, and
    // similar functions) are deliberately omitted because the formatter quotes identifiers that match built-ins.
    private static readonly ImmutableHashSet<string> s_functionNames = [
        /* Mathematical functions */
        "ABS", "CBRT", "CEIL", "CEILING", "DEGREES", "DIV", "EXP", "FACTORIAL", "FLOOR", "GCD", "LCM", "LN",
        "LOG", "LOG10", "MIN_SCALE", "MOD", "PI", "POWER", "RADIANS", "RANDOM", "RANDOM_NORMAL", "ROUND", "SCALE",
        "SETSEED", "SIGN", "SQRT", "TRIM_SCALE", "TRUNC", "WIDTH_BUCKET", "ACOS", "ACOSD", "ASIN", "ASIND",
        "ATAN", "ATAN2", "ATAN2D", "ATAND", "COS", "COSD", "COSH", "ACOSH", "COT", "COTD", "SIN", "SIND", "SINH",
        "ASINH", "TAN", "TAND", "TANH", "ATANH",

        /* String and binary functions */
        "ASCII", "BIT_COUNT", "BIT_LENGTH", "BTRIM", "CASEFOLD", "CHAR_LENGTH", "CHARACTER_LENGTH", "CHR",
        "CONCAT", "CONCAT_WS", "CONVERT", "CONVERT_FROM", "CONVERT_TO", "CRC32", "CRC32C", "DECODE", "ENCODE",
        "FORMAT", "GET_BIT", "GET_BYTE", "INITCAP", "LEFT", "LENGTH", "LOWER", "LPAD", "LTRIM", "MD5",
        "OCTET_LENGTH", "OVERLAY", "PARSE_IDENT", "QUOTE_IDENT", "QUOTE_LITERAL", "QUOTE_NULLABLE",
        "REGEXP_COUNT", "REGEXP_INSTR", "REGEXP_LIKE", "REGEXP_MATCH", "REGEXP_MATCHES", "REGEXP_REPLACE",
        "REGEXP_SPLIT_TO_ARRAY", "REGEXP_SPLIT_TO_TABLE", "REGEXP_SUBSTR", "REPEAT", "REPLACE", "REVERSE",
        "RIGHT", "RPAD", "RTRIM", "SET_BIT", "SET_BYTE", "SHA224", "SHA256", "SHA384", "SHA512", "SPLIT_PART",
        "STARTS_WITH", "STRING_TO_ARRAY", "STRING_TO_TABLE", "STRPOS", "SUBSTR", "SUBSTRING", "TO_ASCII",
        "TO_BIN", "TO_HEX", "TO_OCT", "TRANSLATE", "UNISTR", "UPPER",

        /* Date/time and formatting functions */
        "AGE", "CLOCK_TIMESTAMP", "DATE_ADD", "DATE_BIN", "DATE_PART", "DATE_SUBTRACT", "DATE_TRUNC", "ISFINITE",
        "JUSTIFY_DAYS", "JUSTIFY_HOURS", "JUSTIFY_INTERVAL", "MAKE_DATE", "MAKE_INTERVAL", "MAKE_TIME",
        "MAKE_TIMESTAMP", "MAKE_TIMESTAMPTZ", "NOW", "PG_SLEEP", "PG_SLEEP_FOR", "PG_SLEEP_UNTIL",
        "STATEMENT_TIMESTAMP", "TIMEOFDAY", "TO_CHAR", "TO_DATE", "TO_NUMBER", "TO_TIMESTAMP",
        "TRANSACTION_TIMESTAMP",

        /* Aggregate functions */
        "ANY_VALUE", "ARRAY_AGG", "AVG", "BIT_AND", "BIT_OR", "BIT_XOR", "BOOL_AND", "BOOL_OR", "CORR", "COUNT",
        "COVAR_POP", "COVAR_SAMP", "EVERY", "JSON_AGG", "JSON_AGG_STRICT", "JSON_OBJECT_AGG", "JSONB_AGG",
        "JSONB_AGG_STRICT", "JSONB_OBJECT_AGG", "MAX", "MIN", "MODE", "PERCENTILE_CONT", "PERCENTILE_DISC",
        "RANGE_AGG", "RANGE_INTERSECT_AGG", "REGR_AVGX", "REGR_AVGY", "REGR_COUNT", "REGR_INTERCEPT", "REGR_R2",
        "REGR_SLOPE", "REGR_SXX", "REGR_SXY", "REGR_SYY", "STDDEV", "STDDEV_POP", "STDDEV_SAMP", "STRING_AGG",
        "SUM", "VAR_POP", "VAR_SAMP", "VARIANCE", "XMLAGG",

        /* Window functions */
        "CUME_DIST", "DENSE_RANK", "FIRST_VALUE", "LAG", "LAST_VALUE", "LEAD", "NTH_VALUE", "NTILE",
        "PERCENT_RANK", "RANK", "ROW_NUMBER",

        /* Array and set-returning functions */
        "ARRAY_APPEND", "ARRAY_CAT", "ARRAY_DIMS", "ARRAY_FILL", "ARRAY_LENGTH", "ARRAY_LOWER", "ARRAY_NDIMS",
        "ARRAY_POSITION", "ARRAY_POSITIONS", "ARRAY_PREPEND", "ARRAY_REMOVE", "ARRAY_REPLACE", "ARRAY_REVERSE",
        "ARRAY_SAMPLE", "ARRAY_SHUFFLE", "ARRAY_SORT", "ARRAY_TO_STRING", "ARRAY_UPPER", "CARDINALITY",
        "GENERATE_SERIES", "GENERATE_SUBSCRIPTS", "TRIM_ARRAY", "UNNEST",

        /* JSON functions */
        "ARRAY_TO_JSON", "JSON_ARRAY_ELEMENTS", "JSON_ARRAY_ELEMENTS_TEXT", "JSON_ARRAY_LENGTH",
        "JSON_BUILD_ARRAY", "JSON_BUILD_OBJECT", "JSON_EACH", "JSON_EACH_TEXT", "JSON_EXTRACT_PATH",
        "JSON_EXTRACT_PATH_TEXT", "JSON_OBJECT_KEYS", "JSON_POPULATE_RECORD", "JSON_POPULATE_RECORDSET",
        "JSON_STRIP_NULLS", "JSON_TO_RECORD", "JSON_TO_RECORDSET", "JSON_TYPEOF", "JSONB_ARRAY_ELEMENTS",
        "JSONB_ARRAY_ELEMENTS_TEXT", "JSONB_ARRAY_LENGTH", "JSONB_BUILD_ARRAY", "JSONB_BUILD_OBJECT",
        "JSONB_EACH", "JSONB_EACH_TEXT", "JSONB_EXTRACT_PATH", "JSONB_EXTRACT_PATH_TEXT", "JSONB_INSERT",
        "JSONB_OBJECT", "JSONB_OBJECT_KEYS", "JSONB_PATH_EXISTS", "JSONB_PATH_MATCH", "JSONB_PATH_QUERY",
        "JSONB_PATH_QUERY_ARRAY", "JSONB_PATH_QUERY_FIRST", "JSONB_POPULATE_RECORD", "JSONB_POPULATE_RECORDSET",
        "JSONB_PRETTY", "JSONB_SET", "JSONB_SET_LAX", "JSONB_STRIP_NULLS", "JSONB_TO_RECORD",
        "JSONB_TO_RECORDSET", "JSONB_TYPEOF", "ROW_TO_JSON", "TO_JSON", "TO_JSONB",

        /* Sequence functions */
        "CURRVAL", "LASTVAL", "NEXTVAL", "SETVAL",

        /* Text search functions */
        "ARRAY_TO_TSVECTOR", "PHRASETO_TSQUERY", "PLAINTO_TSQUERY", "SETWEIGHT", "TO_TSQUERY", "TO_TSVECTOR",
        "TS_HEADLINE", "TS_RANK", "TS_RANK_CD", "TS_REWRITE", "TSVECTOR_TO_ARRAY", "WEBSEARCH_TO_TSQUERY",

        /* Range functions */
        "LOWER_INC", "LOWER_INF", "UPPER_INC", "UPPER_INF",

        /* UUID and comparison functions */
        "GEN_RANDOM_UUID", "NUM_NONNULLS", "NUM_NULLS", "UUID_EXTRACT_TIMESTAMP", "UUID_EXTRACT_VERSION",
        "UUIDV4", "UUIDV7",

        /* System information and administration functions */
        "COL_DESCRIPTION", "CURRENT_DATABASE", "CURRENT_QUERY", "CURRENT_SCHEMAS", "CURRENT_SETTING",
        "FORMAT_TYPE", "HAS_FUNCTION_PRIVILEGE", "HAS_SCHEMA_PRIVILEGE", "HAS_TABLE_PRIVILEGE",
        "INET_CLIENT_ADDR", "OBJ_DESCRIPTION", "PG_BACKEND_PID", "PG_COLUMN_SIZE", "PG_CURRENT_XACT_ID",
        "PG_GET_CONSTRAINTDEF", "PG_GET_EXPR", "PG_GET_FUNCTIONDEF", "PG_GET_INDEXDEF", "PG_GET_SERIAL_SEQUENCE",
        "PG_GET_VIEWDEF", "PG_POSTMASTER_START_TIME", "PG_RELATION_SIZE", "PG_SIZE_PRETTY",
        "PG_TOTAL_RELATION_SIZE", "PG_TYPEOF", "SET_CONFIG", "TXID_CURRENT", "VERSION",

        /* XML functions */
        "QUERY_TO_XML", "TABLE_TO_XML", "XML_IS_WELL_FORMED", "XMLCOMMENT", "XMLTEXT", "XPATH", "XPATH_EXISTS",
    ];

    public bool BuiltInNamesTakePrecedence => false;

    public bool IsBuiltInFunction(string name)
    {
        return IsKeywordFunction(name) || s_functionNames.Contains(name.ToUpperInvariant());
    }

    public bool IsReservedKeyword(string name)
    {
        return IsKeywordFunction(name) || s_sharedProvider.IsReservedKeyword(name);
    }

    public bool IsCatalogSchema(string schema)
    {
        return schema == "pg_catalog";
    }

    bool IFunctionNameProvider.IsKeywordFunction(string name)
    {
        return IsKeywordFunction(name);
    }

    public static bool AllowsFunctionCallWithoutParentheses(string name)
    {
        return s_functionsWithoutParentheses.Contains(name);
    }

    public static bool IsKeywordFunction(string name)
    {
        return AllowsFunctionCallWithoutParentheses(name) || s_keywordFunctions.Contains(name);
    }
}
