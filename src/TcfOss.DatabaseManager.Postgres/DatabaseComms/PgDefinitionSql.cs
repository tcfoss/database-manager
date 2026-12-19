namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

/// <summary>
/// Queries for definitions that PostgreSQL deparses from its internal representation.
/// </summary>
/// <remarks>
/// <para>
/// Run each query in a transaction after <see cref="DeparseSetup"/>, so PostgreSQL
/// schema-qualifies every name outside <c>pg_catalog</c>. The only parameter is
/// <c>@schemas</c>, a text array.
/// </para>
/// <para>
/// tools/dbman-dev extracts these constants with a regular expression and records their
/// output as test data. Keep each one a single literal, without interpolation or
/// concatenation, and keep percent signs out of the SQL, because psycopg would misread them.
/// </para>
/// <para>
/// Extension members are skipped: they are prerequisites rather than managed objects.
/// So are objects PostgreSQL creates implicitly, such as range constructors.
/// </para>
/// </remarks>
public static class PgDefinitionSql
{
    public const string DeparseSetup = "SET LOCAL search_path = pg_catalog";

    /// <summary>The type and default of each column of a table, foreign table, or composite type.</summary>
    public const string DeparsedColumns = """
        WITH relations AS (
            SELECT c.oid
            FROM pg_catalog.pg_class AS c
            INNER JOIN pg_catalog.pg_namespace AS n
                ON n.oid = c.relnamespace
            WHERE n.nspname = ANY (@schemas)
                AND c.relkind IN ('r', 'p', 'f', 'c')
                AND NOT EXISTS (
                    SELECT FROM pg_catalog.pg_depend AS e
                    WHERE e.deptype = 'e'
                        AND e.classid = 'pg_catalog.pg_class'::regclass
                        AND e.objid = c.oid
                )
        )
        SELECT
            a.attrelid AS relation_id,
            a.attnum AS column_number,
            pg_catalog.format_type(a.atttypid, a.atttypmod) AS type_definition,
            pg_catalog.pg_get_expr(d.adbin, d.adrelid) AS default_definition
        FROM relations AS r
        INNER JOIN pg_catalog.pg_attribute AS a
            ON a.attrelid = r.oid
        LEFT JOIN pg_catalog.pg_attrdef AS d
            ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE a.attnum > 0 AND NOT a.attisdropped
        ORDER BY relation_id, column_number
        """;

    /// <summary>
    /// Per-relation definitions: index definitions, view queries, partition keys and bounds,
    /// and storage options from a materialized view's TOAST relation.
    /// </summary>
    public const string DeparsedRelations = """
        WITH relations AS (
            SELECT
                c.oid,
                c.relkind,
                c.relispartition,
                c.relpartbound,
                c.reltoastrelid
            FROM pg_catalog.pg_class AS c
            INNER JOIN pg_catalog.pg_namespace AS n
                ON n.oid = c.relnamespace
            WHERE n.nspname = ANY (@schemas)
                AND c.relkind IN ('r', 'p', 'f', 'v', 'm', 'i', 'I')
                AND NOT EXISTS (
                    SELECT FROM pg_catalog.pg_depend AS e
                    WHERE e.deptype = 'e'
                        AND e.classid = 'pg_catalog.pg_class'::regclass
                        AND e.objid = c.oid
                )
        ),
        definitions AS (
            SELECT
                r.oid AS relation_id,
                CASE WHEN r.relkind IN ('i', 'I')
                    THEN pg_catalog.pg_get_indexdef(r.oid) END
                        AS index_definition,
                CASE WHEN r.relkind IN ('v', 'm')
                    THEN pg_catalog.pg_get_viewdef(r.oid) END
                        AS view_query,
                CASE WHEN r.relkind = 'p'
                    THEN pg_catalog.pg_get_partkeydef(r.oid) END
                        AS partition_key,
                CASE WHEN r.relispartition AND r.relkind IN ('r', 'p', 'f')
                    THEN pg_catalog.pg_get_expr(r.relpartbound, r.oid) END
                        AS partition_bound,
                toast.reloptions AS toast_storage_options
            FROM relations AS r
            LEFT JOIN pg_catalog.pg_class AS toast
                ON r.relkind = 'm' AND toast.oid = r.reltoastrelid
        )
        SELECT relation_id, index_definition, view_query, partition_key, partition_bound, toast_storage_options
        FROM definitions
        WHERE index_definition IS NOT NULL
            OR view_query IS NOT NULL
            OR partition_key IS NOT NULL
            OR partition_bound IS NOT NULL
        ORDER BY relation_id
        """;

    /// <summary>The base type and default of each domain.</summary>
    public const string DeparsedDomains = """
        SELECT
            t.oid AS type_id,
            pg_catalog.format_type(t.typbasetype, t.typtypmod) AS base_type,
            pg_catalog.pg_get_expr(t.typdefaultbin, 0) AS default_definition
        FROM pg_catalog.pg_type AS t
        INNER JOIN pg_catalog.pg_namespace AS n
            ON n.oid = t.typnamespace
        WHERE n.nspname = ANY (@schemas)
            AND t.typtype = 'd'
            AND NOT EXISTS (
                SELECT FROM pg_catalog.pg_depend AS e
                WHERE e.deptype = 'e'
                    AND e.classid = 'pg_catalog.pg_type'::regclass
                    AND e.objid = t.oid
            )
        ORDER BY type_id
        """;

    /// <summary>
    /// The definitions of constraints, triggers, and routines other than aggregates. The
    /// class ID is the OID of the catalog holding the object, as in <c>pg_depend.classid</c>.
    /// </summary>
    public const string DeparsedObjects = """
        WITH scoped_namespaces AS (
            SELECT oid
            FROM pg_catalog.pg_namespace
            WHERE nspname = ANY (@schemas)
        ),
        extension_members AS (
            SELECT
                classid,
                objid
            FROM pg_catalog.pg_depend
            WHERE deptype = 'e'
        ),
        relations AS (
            SELECT c.oid
            FROM pg_catalog.pg_class AS c
            INNER JOIN scoped_namespaces AS n
                ON n.oid = c.relnamespace
            WHERE NOT EXISTS (
                SELECT FROM extension_members AS e
                WHERE e.classid = 'pg_catalog.pg_class'::regclass
                    AND e.objid = c.oid
            )
        ),
        types AS (
            SELECT t.oid
            FROM pg_catalog.pg_type AS t
            INNER JOIN scoped_namespaces AS n
                ON n.oid = t.typnamespace
            WHERE NOT EXISTS (
                SELECT FROM extension_members AS e
                WHERE e.classid = 'pg_catalog.pg_type'::regclass
                    AND e.objid = t.oid
            )
        )
        SELECT
            'pg_catalog.pg_constraint'::regclass::oid AS class_id,
            k.oid AS object_id,
            pg_catalog.pg_get_constraintdef(k.oid) AS definition
        FROM pg_catalog.pg_constraint AS k
        INNER JOIN scoped_namespaces AS n
            ON n.oid = k.connamespace
        WHERE (k.conrelid = 0 OR k.conrelid IN (SELECT oid FROM relations))
            AND (k.contypid = 0 OR k.contypid IN (SELECT oid FROM types))
        UNION ALL
        SELECT
            'pg_catalog.pg_trigger'::regclass::oid,
            g.oid,
            pg_catalog.pg_get_triggerdef(g.oid)
        FROM pg_catalog.pg_trigger AS g
        WHERE g.tgrelid IN (SELECT oid FROM relations)
            AND NOT g.tgisinternal
        UNION ALL
        SELECT
            'pg_catalog.pg_proc'::regclass::oid,
            p.oid,
            pg_catalog.pg_get_functiondef(p.oid)
        FROM pg_catalog.pg_proc AS p
        INNER JOIN scoped_namespaces AS n
            ON n.oid = p.pronamespace
        WHERE p.prokind <> 'a'
            AND NOT EXISTS (
                SELECT FROM pg_catalog.pg_depend AS d
                WHERE d.deptype IN ('e', 'i')
                    AND d.classid = 'pg_catalog.pg_proc'::regclass
                    AND d.objid = p.oid
            )
        ORDER BY class_id, object_id
        """;

    /// <summary>The <c>USING</c> and <c>WITH CHECK</c> expressions of each row-level security policy.</summary>
    public const string DeparsedPolicies = """
        SELECT
            p.oid AS policy_id,
            pg_catalog.pg_get_expr(p.polqual, p.polrelid) AS using_definition,
            pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid) AS check_definition
        FROM pg_catalog.pg_policy AS p
        INNER JOIN pg_catalog.pg_class AS c
            ON c.oid = p.polrelid
        INNER JOIN pg_catalog.pg_namespace AS n
            ON n.oid = c.relnamespace
        WHERE n.nspname = ANY (@schemas)
            AND NOT EXISTS (
                SELECT FROM pg_catalog.pg_depend AS e
                WHERE e.deptype = 'e'
                    AND e.classid = 'pg_catalog.pg_class'::regclass
                    AND e.objid = c.oid
            )
        ORDER BY policy_id
        """;
}
