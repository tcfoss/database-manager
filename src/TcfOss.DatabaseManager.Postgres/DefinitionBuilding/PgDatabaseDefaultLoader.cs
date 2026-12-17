using Npgsql;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Postgres.Configuration;
using static TcfOss.DatabaseManager.Postgres.Configuration.PgOperatorClassCatalog;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public sealed class PgDatabaseDefaultLoader(NpgsqlConnection connection)
{
    public Version GetVersion()
    {
        using var command = new NpgsqlCommand("SELECT pg_catalog.current_setting('server_version_num')::integer", connection);
        int versionNumber = (int)(command.ExecuteScalar()
            ?? throw new InvalidOperationException("PostgreSQL did not return server_version_num."));

        int major = versionNumber / 10_000;
        int minor = versionNumber % 10_000;
        return new Version(major, minor);
    }

    public SqlValueList<Identifier> GetSearchPath()
    {
        using var command = new NpgsqlCommand("SELECT pg_catalog.current_schemas(false)", connection);
        string[] schemas = command.ExecuteScalar() as string[]
            ?? throw new InvalidOperationException("PostgreSQL did not return the effective search path.");
        return [.. schemas.Select(schema => new Identifier(schema, QuoteStyle.Ansi))];
    }

    public void SetSearchPath(SqlValueList<Identifier> searchPath)
    {
        string value = string.Join(", ", searchPath.Select(QuoteSearchPathIdentifier));
        using var command = new NpgsqlCommand("SELECT pg_catalog.set_config('search_path', @searchPath, false)", connection);
        command.Parameters.AddWithValue("searchPath", value);
        command.ExecuteScalar();
    }

    public PgServerDefaults GetServerDefaults()
    {
        bool float8PassByValue;
        string tableAccessMethod;
        string catalogTablespace;
        string? tablespace;
        string encoding;
        string collation;
        string characterType;

        using (var command = new NpgsqlCommand("""
            SELECT t.typbyval,
                pg_catalog.current_setting('default_table_access_method'),
                s.spcname,
                NULLIF(pg_catalog.current_setting('default_tablespace'), ''),
                pg_catalog.pg_encoding_to_char(d.encoding),
                d.datcollate,
                d.datctype
            FROM pg_catalog.pg_database AS d
            INNER JOIN pg_catalog.pg_tablespace AS s
                ON s.oid = d.dattablespace
            CROSS JOIN pg_catalog.pg_type AS t
            WHERE d.datname = pg_catalog.current_database()
                AND t.oid = 'pg_catalog.float8'::pg_catalog.regtype;
            """, connection))
        using (NpgsqlDataReader reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                throw new InvalidOperationException("PostgreSQL did not return server defaults for the current database.");
            }
            float8PassByValue = reader.GetBoolean(0);
            tableAccessMethod = reader.GetString(1);
            catalogTablespace = reader.GetString(2);
            tablespace = reader.IsDBNull(3) ? null : reader.GetString(3);
            encoding = reader.GetString(4);
            collation = reader.GetString(5);
            characterType = reader.GetString(6);
        }

        var classes = new List<OperatorClass>();
        using (var command = new NpgsqlCommand("""
            SELECT am.amname, n.nspname, c.opcname, tn.nspname, t.typname, c.opcdefault
            FROM pg_catalog.pg_opclass AS c
            INNER JOIN pg_catalog.pg_am AS am
                ON am.oid = c.opcmethod
            INNER JOIN pg_catalog.pg_namespace AS n
                ON n.oid = c.opcnamespace
            INNER JOIN pg_catalog.pg_type AS t
                ON t.oid = c.opcintype
            INNER JOIN pg_catalog.pg_namespace AS tn
                ON tn.oid = t.typnamespace;
            """, connection))
        using (NpgsqlDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                classes.Add(new OperatorClass(reader.GetString(0), ReadName(reader, 1), ReadName(reader, 3), reader.GetBoolean(5)));
            }
        }

        var types = new List<CatalogType>();
        using (var command = new NpgsqlCommand("""
            SELECT n.nspname, t.typname, t.typtype::pg_catalog.text, t.typcategory::pg_catalog.text, t.typispreferred,
                bn.nspname, b.typname, an.nspname, a.typname, en.nspname, e.typname
            FROM pg_catalog.pg_type AS t
            INNER JOIN pg_catalog.pg_namespace AS n
                ON n.oid = t.typnamespace
            LEFT JOIN pg_catalog.pg_type AS b
                ON b.oid = t.typbasetype
            LEFT JOIN pg_catalog.pg_namespace AS bn
                ON bn.oid = b.typnamespace
            LEFT JOIN pg_catalog.pg_type AS a
                ON a.oid = t.typarray
            LEFT JOIN pg_catalog.pg_namespace AS an
                ON an.oid = a.typnamespace
            LEFT JOIN pg_catalog.pg_type AS e
                ON e.oid = t.typelem
                AND t.typsubscript = 'pg_catalog.array_subscript_handler'::pg_catalog.regproc
            LEFT JOIN pg_catalog.pg_namespace AS en
                ON en.oid = e.typnamespace;
            """, connection))
        using (NpgsqlDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                types.Add(new CatalogType(
                    ReadName(reader, 0),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetBoolean(4),
                    reader.IsDBNull(5) ? null : ReadName(reader, 5),
                    reader.IsDBNull(7) ? null : ReadName(reader, 7),
                    reader.IsDBNull(9) ? null : ReadName(reader, 9)));
            }
        }

        var casts = new List<BinaryCast>();
        using (var command = new NpgsqlCommand("""
            SELECT sn.nspname, s.typname, tn.nspname, t.typname
            FROM pg_catalog.pg_cast AS c
            INNER JOIN pg_catalog.pg_type AS s
                ON s.oid = c.castsource
            INNER JOIN pg_catalog.pg_namespace AS sn
                ON sn.oid = s.typnamespace
            INNER JOIN pg_catalog.pg_type AS t
                ON t.oid = c.casttarget
            INNER JOIN pg_catalog.pg_namespace AS tn
                ON tn.oid = t.typnamespace
            WHERE c.castmethod = 'b' AND c.castcontext = 'i';
            """, connection))
        using (NpgsqlDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                casts.Add(new BinaryCast(ReadName(reader, 0), ReadName(reader, 2)));
            }
        }

        var operators = new List<BinaryOperator>();
        using (var command = new NpgsqlCommand("""
            SELECT n.nspname, o.oprname, tn.nspname, t.typname
            FROM pg_catalog.pg_operator AS o
            INNER JOIN pg_catalog.pg_namespace AS n
                ON n.oid = o.oprnamespace
            INNER JOIN pg_catalog.pg_type AS t
                ON t.oid = o.oprleft
            INNER JOIN pg_catalog.pg_namespace AS tn
                ON tn.oid = t.typnamespace
            WHERE o.oprleft = o.oprright;
            """, connection))
        using (NpgsqlDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                operators.Add(new BinaryOperator(ReadName(reader, 0), ReadName(reader, 2)));
            }
        }

        return new PgServerDefaults
        {
            Float8PassByValue = float8PassByValue,
            TableAccessMethod = new Identifier(tableAccessMethod),
            CatalogTablespace = new Identifier(catalogTablespace),
            Tablespace = tablespace == null ? null : new Identifier(tablespace),
            DatabaseEncoding = encoding,
            DatabaseCollation = collation,
            DatabaseCharacterType = characterType,
            OperatorClasses = new PgOperatorClassCatalog(classes.AsReadOnly(), types.AsReadOnly(), casts.AsReadOnly(), operators.AsReadOnly())
        };
    }

    private static SchemaQualifiedName ReadName(NpgsqlDataReader reader, int index)
    {
        return new SchemaQualifiedName(reader.GetString(index), reader.GetString(index + 1));
    }

    private static string QuoteSearchPathIdentifier(Identifier identifier)
    {
        return $"\"{identifier.Name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
