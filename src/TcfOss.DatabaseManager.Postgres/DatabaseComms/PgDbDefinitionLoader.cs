using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseComms;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

public partial class PgDbDefinitionLoader(
    PgConfig config,
    IRetrievePgObjects repo,
    ILogger<PgDbDefinitionLoader> logger)
    : ILoadDbDefinition<PgDefinition>
{
    private readonly PgConfig _config = config;
    private readonly IRetrievePgObjects _repo = repo;
    private readonly ILogger<PgDbDefinitionLoader> _logger = logger;

    public async Task<PgDefinition> LoadDefinitionAsync(CancellationToken cancellationToken = default)
    {
        PgSchemaMapping[] schemaMappings = [.. _config.Schemas.Values
            .OrderBy(mapping => mapping.SchemaName.Name, StringComparer.Ordinal)];
        string[] schemaNames = [.. schemaMappings.Select(mapping => mapping.SchemaName.Name)];
        Dictionary<string, IReadOnlyCollection<string>> excludedNamesBySchema = schemaMappings
            .ToDictionary(
                mapping => mapping.SchemaName.Name,
                mapping => (IReadOnlyCollection<string>)[
                    .. mapping.ExcludeDatabaseObjectNames, StoredMetadataConstants.TableName],
                StringComparer.Ordinal);
        PgDbSnapshot snapshot = await _repo.GetSnapshotAsync(schemaNames, cancellationToken);
        var scope = new PgObjectScope(snapshot, excludedNamesBySchema);

        PgTableMappingResult tables = new PgTableMapper(_config, snapshot, scope).Map();
        PgViewMappingResult views = new PgViewMapper(_config, snapshot, scope).Map();
        PgTypeMappingResult types = new PgTypeMapper(_config, snapshot, scope).Map();
        DatabaseObjectDict<PgCollation> collations = new PgCollationMapper(_config, snapshot, scope).Map();
        PgRoutineMappingResult routines = new PgRoutineMapper(_config, snapshot, scope).Map();
        PgTriggerMappingResult triggers = new PgTriggerMapper(
            _config, snapshot, scope, tables.Tables, views.Views).Map();
        ValueDict<PgCommentTarget, string> comments = new PgCommentMapper(_config, snapshot, scope).Map();

        foreach (PgRoutineMappingDiagnostic diagnostic in routines.Diagnostics)
        {
            s_logUnsupportedRoutine(_logger, diagnostic.Kind, diagnostic.Name);
        }

        var definition = new PgDefinition
        {
            Tables = tables.Tables,
            Sequences = tables.Sequences,
            Views = views.Views,
            MaterializedViews = views.MaterializedViews,
            CustomTypes = types.Types,
            TypeIdentities = types.Identities,
            Collations = collations,
            Functions = routines.Functions,
            Procedures = routines.Procedures,
            Triggers = triggers.Triggers,
            Comments = comments
        };
        NormalizeViews(definition);
        s_logLoadedDefinition(
            _logger,
            new LogDelegateSerializationWrapper<PgDefinition>(
                definition, _logger.IsEnabled(LogLevel.Trace)));
        return definition;
    }

    private void NormalizeViews(PgDefinition definition)
    {
        var viewBuilder = new PgViewBuilder(_config, new PgComponentNormalizer(_config));
        List<PseudoTable> relations =
        [
            .. definition.Tables.Values.Select(table => table.ToPseudoTable()),
            .. definition.Views.Values.Select(view => view.ToPseudoTable()),
            .. definition.MaterializedViews.Values.Select(view => view.ToPseudoTable())
        ];

        foreach (ObjectHandle key in definition.Views.Keys.ToList())
        {
            PgView view = definition.Views[key];
            try
            {
                definition.Views[key] = viewBuilder.Normalize(
                    view, view.Body, relations.Where(relation => relation.Name != view.Name), new SourceRef(0, 0, 0));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to normalize PostgreSQL view '{view.Name}'.", ex);
            }
        }

        foreach (ObjectHandle key in definition.MaterializedViews.Keys.ToList())
        {
            PgMaterializedView view = definition.MaterializedViews[key];
            try
            {
                definition.MaterializedViews[key] = viewBuilder.Normalize(
                    view, view.Body, relations.Where(relation => relation.Name != view.Name), new SourceRef(0, 0, 0));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to normalize PostgreSQL materialized view '{view.Name}'.", ex);
            }
        }
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "Skipping unsupported PostgreSQL {Kind} {Name} while loading the database definition.")]
    private static partial void s_logUnsupportedRoutine(ILogger logger, string kind, ObjectIdentifier name);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Debug,
        Message = "Loaded PostgreSQL definition from database: {LoadedDefinition}")]
    private static partial void s_logLoadedDefinition(ILogger logger, LogDelegateSerializationWrapper<PgDefinition> loadedDefinition);
}
