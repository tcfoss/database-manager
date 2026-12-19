using System.Globalization;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>Maps view relations and their deparsed queries to canonical objects.</summary>
public sealed class PgViewMapper(PgConfig config, PgDbSnapshot snapshot, PgObjectScope scope)
{
    private readonly PgConfig _config = config;
    private readonly PgDbSnapshot _snapshot = snapshot;
    private readonly PgObjectScope _scope = scope;
    private readonly PgViewBuilder _viewBuilder = new(config, new PgComponentNormalizer(config));
    private readonly ConstructionHelper _helper = new(config, snapshot.SchemasById);

    public PgViewMappingResult Map()
    {
        var views = new DatabaseObjectDict<PgView>(_config.NameHandling);
        var materializedViews = new DatabaseObjectDict<PgMaterializedView>(_config.NameHandling);
        var indexMapper = new PgIndexMapper(_config, _snapshot, _scope);
        IEnumerable<RelationEntity> relationRows = _snapshot.RelationsById.Values
            .Where(relation => relation.RelationKind is RelationKind.View or RelationKind.MaterializedView);

        foreach (RelationEntity relation in _scope.SelectManaged(
            relationRows,
            PgSystemTableIds.Relation,
            row => row.RelationId,
            row => row.SchemaId,
            row => row.Name))
        {
            ObjectIdentifier name = _helper.CreateObjectIdentifier(relation.Name, relation.SchemaId);
            if (!_snapshot.DeparsedRelationsByRelationId.TryGetValue(relation.RelationId, out DeparsedRelationEntity? deparsed)
                || deparsed.ViewQuery is not { } queryText)
            {
                throw new InvalidOperationException($"View {relation.Name} has no deparsed query.");
            }
            Select query = _helper.ParseStatement(queryText) as Select
                ?? throw new InvalidOperationException($"Deparsed query for view {relation.Name} did not parse as SELECT.");
            SqlValueList<Identifier> columns = GetOutputColumns(relation);
            SourceRef source = new(0, 0, 0);

            if (relation.RelationKind == RelationKind.View)
            {
                CreateView statement = new(name.ToObjectName(2), query)
                {
                    Columns = columns,
                    PgOptions = ParseViewOptions(relation.StorageOptions)
                };
                PgView view = _viewBuilder.Prepare(statement, name, source, out _);
                views.Add(ObjectHandle.Create(name, _config.NameHandling), view with
                {
                    Owner = _helper.ResolveRole(relation.OwnerId, _snapshot.RolesById)
                });
                continue;
            }

            CreateMaterializedView materializedStatement = new(name.ToObjectName(2), query)
            {
                Columns = columns,
                AccessMethod = GetAccessMethod(relation),
                StorageParameters = ParseStorageParameters(relation.StorageOptions, deparsed.ToastStorageOptions),
                Tablespace = _helper.ResolveTablespace(relation.TablespaceId, _snapshot.TablespacesById),
                WithData = relation.IsPopulated
            };
            PgMaterializedView materializedView = _viewBuilder.Prepare(materializedStatement, name, source, out _);
            materializedViews.Add(ObjectHandle.Create(name, _config.NameHandling), materializedView with
            {
                Owner = _helper.ResolveRole(relation.OwnerId, _snapshot.RolesById),
                Indexes = indexMapper.MapMaterializedViewIndexes(relation.RelationId, name)
            });
        }

        return new PgViewMappingResult(views, materializedViews);
    }

    private SqlValueList<Identifier> GetOutputColumns(RelationEntity relation)
    {
        if (!_snapshot.ColumnsByRelationId.TryGetValue(relation.RelationId, out IReadOnlyList<ColumnEntity>? columns))
        {
            throw new InvalidOperationException($"View {relation.Name} has no output columns.");
        }

        return [.. columns.Select(column => _helper.CreateIdentifier(column.Name))];
    }

    private SqlValueList<ObjectNameKvp>? ParseViewOptions(string[]? options)
    {
        if (options == null)
        {
            return null;
        }

        return [.. options.Select(option =>
        {
            (string name, string? value) = SplitOption(option);
            return new ObjectNameKvp(ParseOptionName(name),
                value == null ? null : Value.SingleQuotedString.FromDecoded(value));
        })];
    }

    private SqlValueList<ObjectNameKvp>? ParseStorageParameters(string[]? options, string[]? toastOptions)
    {
        if (options == null && toastOptions == null)
        {
            return null;
        }

        return [.. (options ?? []).Concat((toastOptions ?? []).Select(option => $"toast.{option}")).Select(option =>
        {
            (string name, string? text) = SplitOption(option);
            Value? value = text switch
            {
                null => null,
                "true" => new Value.Boolean(true),
                "false" => new Value.Boolean(false),
                _ when decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) =>
                    new Value.Number(text, IsLong: false),
                _ => Value.SingleQuotedString.FromDecoded(text)
            };
            return new ObjectNameKvp(ParseOptionName(name), value);
        })];
    }

    private static (string Name, string? Value) SplitOption(string option)
    {
        int separator = option.IndexOf('=');
        return separator < 0
            ? (option, null)
            : (option[..separator], option[(separator + 1)..]);
    }

    private ObjectName ParseOptionName(string name)
    {
        string[] parts = name.Split('.');
        if (parts.Any(string.IsNullOrEmpty))
        {
            throw new InvalidOperationException($"Catalog relation option name '{name}' is invalid.");
        }
        return new ObjectName([.. parts.Select(_helper.CreateIdentifier)]);
    }

    private Identifier GetAccessMethod(RelationEntity relation)
    {
        return relation.AccessMethodId == 0
            ? _config.ServerDefaults.TableAccessMethod
            : _helper.CreateIdentifier(ConstructionHelper.GetRequired(_snapshot.AccessMethodsById, relation.AccessMethodId, "access method").Name);
    }
}
