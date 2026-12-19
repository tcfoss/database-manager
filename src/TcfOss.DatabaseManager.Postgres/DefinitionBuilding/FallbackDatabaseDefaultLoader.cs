using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.Configuration.Attributes;
using static TcfOss.DatabaseManager.Postgres.Configuration.PgOperatorClassCatalog;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public partial class FallbackDatabaseDefaultLoader(ILogger logger)
{
    private static readonly PgOperatorClassCatalog s_operatorClasses = CreateOperatorClasses();

    public PgServerDefaults GetServerDefaults()
    {
        s_logUsingFallbackDatabaseDefaults(logger);
        return new PgServerDefaults
        {
            Float8PassByValue = true,
            TableAccessMethod = new Identifier("heap"),
            CatalogTablespace = new Identifier("pg_default"),
            Tablespace = null,
            DatabaseEncoding = "UTF8",
            DatabaseCollation = "C",
            DatabaseCharacterType = "C",
            OperatorClasses = s_operatorClasses
        };
    }

    private static PgOperatorClassCatalog CreateOperatorClasses()
    {
        string[] methods = ["btree", "hash"];
        (string Input, string Name)[] defaults =
        [
            ("int2", "int2_ops"), ("int4", "int4_ops"), ("int8", "int8_ops"), ("oid", "oid_ops"),
            ("bool", "bool_ops"), ("text", "text_ops"), ("bpchar", "bpchar_ops"),
            ("numeric", "numeric_ops"), ("float4", "float4_ops"), ("float8", "float8_ops"),
            ("bytea", "bytea_ops"), ("date", "date_ops"), ("timestamp", "timestamp_ops"),
            ("timestamptz", "timestamptz_ops"), ("uuid", "uuid_ops"), ("interval", "interval_ops"),
            ("time", "time_ops"), ("anyarray", "array_ops"), ("anyenum", "enum_ops")
        ];

        (string Input, string Name)[] gistDefaults =
        [
            ("box", "box_ops"), ("anyrange", "range_ops"), ("anymultirange", "multirange_ops"), ("tsvector", "tsvector_ops")
        ];

        return new PgOperatorClassCatalog(
            [.. defaults.SelectMany(entry => methods.Select(method =>
                new OperatorClass(method, SystemName(entry.Name), SystemName(entry.Input), true))),
                .. gistDefaults.Select(entry => new OperatorClass("gist", SystemName(entry.Name), SystemName(entry.Input), true))],
            [
                new CatalogType(SystemName("varchar"), TypeKind.Base, TypeCategory.StringTypes, false),
                new CatalogType(SystemName("bpchar"), TypeKind.Base, TypeCategory.StringTypes, false),
                new CatalogType(SystemName("text"), TypeKind.Base, TypeCategory.StringTypes, true)
            ],
            [
                new BinaryCast(SystemName("varchar"), SystemName("text")),
                new BinaryCast(SystemName("varchar"), SystemName("bpchar"))
            ],
            [
                .. defaults.Select(entry => new BinaryOperator(SystemName("="), SystemName(entry.Input))),
                new BinaryOperator(SystemName("&&"), SystemName("box")),
                new BinaryOperator(SystemName("&&"), SystemName("anyrange")),
                new BinaryOperator(SystemName("&&"), SystemName("anymultirange")),
                new BinaryOperator(SystemName("~="), SystemName("box"))
            ]);

        static SchemaQualifiedName SystemName(string name)
        {
            return new("pg_catalog", name);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Using fallback PostgreSQL defaults (64-bit values passed by value, heap table access method, pg_default catalog tablespace, no default_tablespace override, UTF8 encoding, C locale, and a subset of built-in operator classes). These may not match the actual server defaults.")]
    private static partial void s_logUsingFallbackDatabaseDefaults(ILogger logger);
}
