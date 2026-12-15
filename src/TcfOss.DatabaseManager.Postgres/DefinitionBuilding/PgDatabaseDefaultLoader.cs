// using Npgsql;
// using TcfOss.DatabaseManager.Core.Common;
// using TcfOss.DatabaseManager.Postgres.Configuration;
// using static TcfOss.DatabaseManager.Postgres.Configuration.PgOperatorClassCatalog;

// namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

// /// <summary>Reads installation-dependent defaults from an open PostgreSQL connection.</summary>
// public sealed class PgDatabaseDefaultLoader(NpgsqlConnection connection)
// {
//     public PgServerDefaults GetServerDefaults()
//     {
//         using var command = new NpgsqlCommand("""
//             SELECT t.typbyval, pg_catalog.current_setting('default_table_access_method'),
//                 s.spcname, pg_catalog.current_setting('default_tablespace')
//             FROM pg_catalog.pg_database AS d
//             JOIN pg_catalog.pg_tablespace AS s ON s.oid = d.dattablespace
//             CROSS JOIN pg_catalog.pg_type AS t
//             WHERE d.datname = pg_catalog.current_database() AND t.oid = 'pg_catalog.float8'::pg_catalog.regtype;

//             SELECT am.amname, n.nspname, c.opcname, tn.nspname, t.typname, c.opcdefault
//             FROM pg_catalog.pg_opclass AS c
//             JOIN pg_catalog.pg_am AS am ON am.oid = c.opcmethod
//             JOIN pg_catalog.pg_namespace AS n ON n.oid = c.opcnamespace
//             JOIN pg_catalog.pg_type AS t ON t.oid = c.opcintype
//             JOIN pg_catalog.pg_namespace AS tn ON tn.oid = t.typnamespace
//             WHERE am.amname IN ('btree', 'hash');

//             SELECT n.nspname, t.typname, t.typtype::pg_catalog.text, t.typcategory::pg_catalog.text, t.typispreferred,
//                 bn.nspname, b.typname, an.nspname, a.typname, en.nspname, e.typname
//             FROM pg_catalog.pg_type AS t
//             JOIN pg_catalog.pg_namespace AS n ON n.oid = t.typnamespace
//             LEFT JOIN pg_catalog.pg_type AS b ON b.oid = t.typbasetype
//             LEFT JOIN pg_catalog.pg_namespace AS bn ON bn.oid = b.typnamespace
//             LEFT JOIN pg_catalog.pg_type AS a ON a.oid = t.typarray
//             LEFT JOIN pg_catalog.pg_namespace AS an ON an.oid = a.typnamespace
//             LEFT JOIN pg_catalog.pg_type AS e ON e.oid = t.typelem
//                 AND t.typsubscript = 'pg_catalog.array_subscript_handler'::pg_catalog.regproc
//             LEFT JOIN pg_catalog.pg_namespace AS en ON en.oid = e.typnamespace;

//             SELECT sn.nspname, s.typname, tn.nspname, t.typname
//             FROM pg_catalog.pg_cast AS c
//             JOIN pg_catalog.pg_type AS s ON s.oid = c.castsource
//             JOIN pg_catalog.pg_namespace AS sn ON sn.oid = s.typnamespace
//             JOIN pg_catalog.pg_type AS t ON t.oid = c.casttarget
//             JOIN pg_catalog.pg_namespace AS tn ON tn.oid = t.typnamespace
//             WHERE c.castmethod = 'b' AND c.castcontext = 'i';
//             """, connection);
//         using NpgsqlDataReader reader = command.ExecuteReader();
//         if (!reader.Read())
//         {
//             throw new InvalidOperationException("PostgreSQL did not return server defaults for the current catalog.");
//         }
//         bool float8PassByValue = reader.GetBoolean(0);
//         string tableAccessMethod = reader.GetString(1);
//         string catalogTablespace = reader.GetString(2);
//         string tablespace = reader.GetString(3);

//         var classes = new List<OperatorClass>();
//         reader.NextResult();
//         while (reader.Read())
//         {
//             classes.Add(new OperatorClass(reader.GetString(0), ReadName(1), ReadName(3), reader.GetBoolean(5)));
//         }
//         var types = new List<CatalogType>();
//         reader.NextResult();
//         while (reader.Read())
//         {
//             types.Add(new CatalogType(ReadName(0), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4),
//                 reader.IsDBNull(5) ? null : ReadName(5), reader.IsDBNull(7) ? null : ReadName(7),
//                 reader.IsDBNull(9) ? null : ReadName(9)));
//         }
//         var casts = new List<BinaryCast>();
//         reader.NextResult();
//         while (reader.Read())
//         {
//             casts.Add(new BinaryCast(ReadName(0), ReadName(2)));
//         }
//         return new PgServerDefaults
//         {
//             Float8PassByValue = float8PassByValue,
//             TableAccessMethod = new Identifier(tableAccessMethod),
//             CatalogTablespace = new Identifier(catalogTablespace),
//             Tablespace = tablespace.Length == 0 ? null : new Identifier(tablespace),
//             OperatorClasses = new PgOperatorClassCatalog(classes.AsReadOnly(), types.AsReadOnly(), casts.AsReadOnly(), [])
//         };

//         SchemaQualifiedName ReadName(int offset)
//         {
//             return new SchemaQualifiedName(reader.GetString(offset), reader.GetString(offset + 1));
//         }
//     }
// }
