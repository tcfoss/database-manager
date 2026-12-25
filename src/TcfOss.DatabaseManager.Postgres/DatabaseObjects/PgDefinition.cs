using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects;

public class PgDefinition : IHaveObjects, IHavePseudoTables
{
    public DatabaseObjectDict<PgTable> Tables { get; init; } = [];
    public DatabaseObjectDict<PgView> Views { get; init; } = [];
    public DatabaseObjectDict<PgMaterializedView> MaterializedViews { get; init; } = [];
    public DatabaseObjectDict<PgSequence> Sequences { get; init; } = [];
    public DatabaseObjectDict<PgCollation> Collations { get; init; } = [];
    public DatabaseObjectDict<PgCustomType> CustomTypes { get; init; } = [];
    public DatabaseObjectDict<PgTypeIdentity> TypeIdentities { get; init; } = [];
    public DatabaseObjectDict<PgStoredFunction> Functions { get; init; } = [];
    public DatabaseObjectDict<PgStoredProcedure> Procedures { get; init; } = [];
    public DatabaseObjectDict<DatabaseComponentDict<PgTrigger>> Triggers { get; init; } = [];
    public ValueDict<PgCommentTarget, string> Comments { get; init; } = [];

    TypeResolution? IHaveObjects.ResolveType(ObjectName name, IEnumerable<ObjectHandle> candidates, NameHandling nameHandling)
    {
        return PgObjectReferences.ResolveType(this, candidates, nameHandling);
    }

    CollationResolution IHaveObjects.ResolveCollation(ObjectName name, IEnumerable<ObjectHandle> candidates)
    {
        return PgObjectReferences.ResolveCollation(this, name, candidates);
    }

    /// <summary>
    /// Finds relations and routines by their keys. Handles in the <see cref="PgNameScopes.Type"/> scope find
    /// custom types, and handles in the <see cref="PgNameScopes.Collation"/> scope find collations; routine handles
    /// without parameters match any overload.
    /// </summary>
    public ObjectType? GetObjectType(ObjectHandle handle)
    {
        if (handle.NameScope == PgNameScopes.Type)
        {
            return CustomTypes.ContainsKey(handle) ? ObjectType.Type : null;
        }
        if (handle.NameScope == PgNameScopes.Collation)
        {
            return Collations.ContainsKey(handle) ? ObjectType.Collation : null;
        }
        if (handle.Parameters == null)
        {
            if (Tables.ContainsKey(handle))
            {
                return ObjectType.Table;
            }
            if (Views.ContainsKey(handle))
            {
                return ObjectType.View;
            }
            if (MaterializedViews.ContainsKey(handle))
            {
                return ObjectType.MaterializedView;
            }
            if (Sequences.ContainsKey(handle))
            {
                return ObjectType.Sequence;
            }
            return GetRoutineOverloads(handle).Select(GetObjectType).FirstOrDefault(type => type != null);
        }
        if (Functions.ContainsKey(handle))
        {
            return ObjectType.Function;
        }
        return Procedures.ContainsKey(handle) ? ObjectType.Procedure : null;
    }

    public ObjectType? GetObjectType(SqlValueList<Identifier> name, SchemaIdentifier activeSchema, NameHandling nameHandling)
    {
        return GetObjectType(ObjectHandle.Create(name, activeSchema, nameHandling));
    }

    public IEnumerable<ObjectHandle> GetRoutineOverloads(ObjectHandle name)
    {
        ObjectHandle unparameterized = name with { Parameters = null };
        return Functions.Keys.Concat(Procedures.Keys).Where(key => key with { Parameters = null } == unparameterized);
    }

    RoutineCallSelection IHaveObjects.SelectRoutineCallCandidates(IReadOnlyList<ObjectHandle> visibleOverloads,
        FunctionArguments arguments, bool procedureCall, ReferencedItemsManager context)
    {
        return PgRoutineCallResolver.SelectCandidates(this, visibleOverloads, arguments, procedureCall, context);
    }

    public PseudoTableSet ToPseudoTableSet(SchemaIdentifier? schemaId)
    {
        var sources = new List<PseudoTable>();
        foreach (PgTable table in Tables.Values)
        {
            sources.Add(table.ToPseudoTable());
        }
        foreach (PgView view in Views.Values)
        {
            sources.Add(view.ToPseudoTable());
        }
        foreach (PgMaterializedView matView in MaterializedViews.Values)
        {
            sources.Add(matView.ToPseudoTable());
        }

        return new PseudoTableSet(schemaId, sources);
    }
}
