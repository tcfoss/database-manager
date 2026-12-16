using System.Collections.Frozen;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using static TcfOss.DatabaseManager.Postgres.BuiltIn.PgDataType;

namespace TcfOss.DatabaseManager.Postgres.BuiltIn;

public static class PgBuiltInTypes
{
    public static FrozenDictionary<string, DataType> ByCatalogName { get; } = CreateTypes();

    internal static bool IsCatalogTypeName(string name)
    {
        // pg_type.dat also contains types that can be named in expressions but have no canonical model yet.
        return ByCatalogName.ContainsKey(name)
            || name is "pg_node_tree" or "pg_ndistinct" or "pg_dependencies" or "pg_mcv_list"
                or "pg_brin_bloom_summary" or "pg_brin_minmax_multi_summary"
            || (name.StartsWith('_') ? name.AsSpan(1) : name.AsSpan()) is
                "char" or "name" or "int2vector" or "oidvector" or "tid" or "xid" or "xid8" or "cid" or "aclitem"
                or "refcursor" or "regproc" or "regprocedure" or "regoper" or "regoperator" or "regclass"
                or "regcollation" or "regtype" or "regrole" or "regnamespace" or "regconfig" or "regdictionary"
                or "gtsvector";
    }

    private static FrozenDictionary<string, DataType> CreateTypes()
    {
        var types = new Dictionary<string, DataType>(StringComparer.Ordinal)
        {
            ["bool"] = new DataType.Boolean(),
            ["int2"] = new PgSmallInt(),
            ["int4"] = new DataType.Int(),
            ["int8"] = new DataType.BigInt(),
            ["float4"] = new PgReal(),
            ["float8"] = new PgDoublePrecision(),
            ["numeric"] = new PgNumeric(),
            ["money"] = new PgMoney(),
            ["text"] = new DataType.Text(),
            ["bpchar"] = new PgBpchar(),
            ["varchar"] = new PgVarchar(),
            ["bytea"] = new PgBytea(),
            ["oid"] = new PgOid(),
            ["bit"] = new PgBit(),
            ["varbit"] = new PgVarbit(),
            ["date"] = new PgDate(),
            ["time"] = new PgTime(),
            ["timetz"] = new PgTime(WithTimeZone: true),
            ["timestamp"] = new PgTimestamp(),
            ["timestamptz"] = new PgTimestamp(WithTimeZone: true),
            ["interval"] = new PgInterval(),
            ["uuid"] = new PgUuid(),
            ["xml"] = new PgXml(),
            ["json"] = new PgJson(),
            ["jsonb"] = new PgJsonb(),
            ["jsonpath"] = new PgJsonPath(),
            ["inet"] = new PgInet(),
            ["cidr"] = new PgCidr(),
            ["macaddr"] = new PgMacAddr(),
            ["macaddr8"] = new PgMacAddr8(),
            ["point"] = new PgPoint(),
            ["line"] = new PgLine(),
            ["lseg"] = new PgLSeg(),
            ["box"] = new PgBox(),
            ["path"] = new PgPath(),
            ["polygon"] = new PgPolygon(),
            ["circle"] = new PgCircle(),
            ["tsvector"] = new PgTsVector(),
            ["tsquery"] = new PgTsQuery(),
            ["pg_lsn"] = new PgLsn(),
            ["pg_snapshot"] = new PgSnapshot(),
            ["txid_snapshot"] = new PgTxidSnapshot(),
            ["int4range"] = new PgInt4Range(),
            ["int8range"] = new PgInt8Range(),
            ["numrange"] = new PgNumRange(),
            ["tsrange"] = new PgTsRange(),
            ["tstzrange"] = new PgTstzRange(),
            ["daterange"] = new PgDateRange(),
            ["int4multirange"] = new PgInt4Multirange(),
            ["int8multirange"] = new PgInt8Multirange(),
            ["nummultirange"] = new PgNumMultirange(),
            ["tsmultirange"] = new PgTsMultirange(),
            ["tstzmultirange"] = new PgTstzMultirange(),
            ["datemultirange"] = new PgDateMultirange()
        };
        foreach ((string name, DataType type) in types.ToArray())
        {
            types.Add("_" + name, new PgDataType.Array(type));
        }
        foreach (string name in PgPseudoType.AllowedValues)
        {
            types.Add(name.ToLowerInvariant(), new PseudoType(PgPseudoType.Parse(name)));
        }
        types.Add("_record", new PgDataType.Array(new PseudoType(PgPseudoType.Record)));
        types.Add("_cstring", new PgDataType.Array(new PseudoType(PgPseudoType.CString)));
        return types.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
