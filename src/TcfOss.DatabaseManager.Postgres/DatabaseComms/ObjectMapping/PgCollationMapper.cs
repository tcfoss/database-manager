using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>Maps declared collation rows in a snapshot to canonical collations.</summary>
public sealed class PgCollationMapper(PgConfig config, PgDbSnapshot snapshot, PgObjectScope scope)
{
    private readonly PgConfig _config = config;
    private readonly PgDbSnapshot _snapshot = snapshot;
    private readonly PgObjectScope _scope = scope;
    private readonly ConstructionHelper _helper = new(config, snapshot.SchemasById);

    public DatabaseObjectDict<PgCollation> Map()
    {
        var collations = new DatabaseObjectDict<PgCollation>(_config.NameHandling);
        foreach (CollationEntity row in _scope.SelectManaged(
            _snapshot.CollationsById.Values,
            PgSystemTableIds.Collation,
            collation => collation.CollationId,
            collation => collation.SchemaId,
            collation => collation.Name))
        {
            PgCollationProvider provider = row.Provider switch
            {
                'b' => PgCollationProvider.BuiltIn,
                'i' => PgCollationProvider.Icu,
                'c' => PgCollationProvider.Libc,
                _ => throw new InvalidOperationException(
                    $"Unsupported PostgreSQL collation provider '{row.Provider}' for {row.Name}.")
            };

            var name = ObjectIdentifier.FromStrings(
                _config.CatalogName,
                _snapshot.SchemasById[row.SchemaId].Name,
                row.Name,
                _config.QuoteStyle);
            var collation = new PgCollation(
                name,
                provider,
                provider == PgCollationProvider.Libc ? null : row.Locale,
                provider == PgCollationProvider.Libc ? row.CollateLocale : null,
                provider == PgCollationProvider.Libc ? row.CharacterClassificationLocale : null)
            {
                Owner = _helper.ResolveRole(row.OwnerId, _snapshot.RolesById),
                Deterministic = row.IsDeterministic,
                Rules = row.IcuRules,
                Version = row.Version,
            };
            collations.Add(collation.GetHandle(_config.NameHandling), collation);
        }

        return collations;
    }
}
