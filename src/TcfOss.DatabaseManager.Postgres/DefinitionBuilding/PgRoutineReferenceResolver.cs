using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgRoutineReferenceResolver(PgConfig config, PgDefinition definition, PgTypeResolutionManager types)
{
    private readonly PgConfig _config = config;
    private readonly PgDefinition _definition = definition;
    private readonly PgTypeResolutionManager _types = types;

    public ObjectHandle Resolve(AlterRoutine statement, SchemaIdentifier schema, SourceRef source)
    {
        DroppableObject kind = statement.Kind == PgRoutineKind.Function ? DroppableObject.Function : DroppableObject.Procedure;
        return Resolve(statement.Routine, kind, schema, source);
    }

    public IReadOnlyList<ObjectHandle> Resolve(DropRoutine statement, SchemaIdentifier schema, SourceRef source)
    {
        return statement.Routines.Select(routine => Resolve(routine, statement.ObjectType, schema, source)).ToArray();
    }

    public ObjectHandle Resolve(PgRoutineReference reference, DroppableObject kind, SchemaIdentifier schema, SourceRef source)
    {
        SourceRef location = reference.Name.Source is { } nameSource ? nameSource with { SourceId = source.SourceId } : source;
        ValueArray<string>? signature = reference.Parameters is { } parameters
            ? PgRoutineIdentityBuilder.GetSignature(parameters
                .Where(parameter => parameter.Direction != RoutineParameterDirection.Out)
                .Select(parameter => _types.Resolve(parameter.DataType, schema, source)))
            : null;

        ObjectHandle[] candidates = [.. GetCandidates(reference.Name, schema)];
        ObjectHandle? matched = signature is { } inputs ? FindExact(candidates, inputs) : FindVisible(candidates);

        // PostgreSQL also checks all arguments for PROCEDURE and ROUTINE when no modes were written.
        if ((kind == DroppableObject.Procedure || kind == DroppableObject.Routine) && signature is { Count: > 0 } allArguments
            && reference.Parameters is { } supplied && supplied.All(parameter => parameter.Direction == null))
        {
            ObjectHandle? allMatch = FindAllArguments(candidates, allArguments);
            if (allMatch is { } all && matched is { } input && all != input)
            {
                throw Ambiguous();
            }
            matched ??= allMatch;
        }

        if (matched is { } key && MatchesKind(key, kind))
        {
            return key;
        }
        throw new SqlSyntaxException.SelectIdentifierNotFound($"{kind} {reference.ToSql()}", location);

        ObjectHandle? FindVisible(IEnumerable<ObjectHandle> names)
        {
            var visible = new HashSet<ValueArray<string>?>();
            ObjectHandle? result = null;
            foreach (ObjectHandle candidate in names)
            {
                foreach (ObjectHandle key in _definition.Functions.Keys.Concat(_definition.Procedures.Keys))
                {
                    if ((key with { Parameters = null }) != candidate || !visible.Add(key.Parameters) || !MatchesKind(key, kind))
                    {
                        continue;
                    }
                    if (result != null)
                    {
                        throw Ambiguous();
                    }
                    result = key;
                }
            }
            return result;
        }

        ObjectHandle? FindAllArguments(IEnumerable<ObjectHandle> names, ValueArray<string> arguments)
        {
            foreach (ObjectHandle candidate in names)
            {
                ObjectHandle? result = null;
                foreach ((ObjectHandle key, PgStoredProcedure procedure) in _definition.Procedures)
                {
                    if ((key with { Parameters = null }) == candidate)
                    {
                        Consider(key, procedure.Parameters.Select(parameter => parameter.DataType));
                    }
                }
                foreach ((ObjectHandle key, PgStoredFunction function) in _definition.Functions)
                {
                    if ((key with { Parameters = null }) == candidate)
                    {
                        IEnumerable<DataType> parameters = function.Parameters.Select(parameter => parameter.DataType);
                        if (function.ReturnType is FunctionReturn.Table table)
                        {
                            parameters = parameters.Concat(table.Columns.Select(column => column.DataType));
                        }
                        Consider(key, parameters);
                    }
                }
                if (result is { } keyMatch)
                {
                    return MatchesKind(keyMatch, kind) ? keyMatch : null;
                }

                void Consider(ObjectHandle key, IEnumerable<DataType> parameters)
                {
                    if (!PgRoutineIdentityBuilder.GetSignature(parameters).Equals(arguments))
                    {
                        return;
                    }
                    if (result != null)
                    {
                        throw Ambiguous();
                    }
                    result = key;
                }
            }
            return null;
        }

        SqlSyntaxException.AmbiguousRoutine Ambiguous()
        {
            return new SqlSyntaxException.AmbiguousRoutine($"{kind} {reference.ToSql()}", location);
        }
    }

    private ObjectHandle? FindExact(IEnumerable<ObjectHandle> candidates, ValueArray<string> signature)
    {
        foreach (ObjectHandle candidate in candidates)
        {
            ObjectHandle key = candidate with { Parameters = signature };
            if (_definition.Functions.ContainsKey(key) || _definition.Procedures.ContainsKey(key))
            {
                return key;
            }
        }
        return null;
    }

    private bool MatchesKind(ObjectHandle key, DroppableObject kind)
    {
        return kind == DroppableObject.Routine
            || (kind == DroppableObject.Function && _definition.Functions.ContainsKey(key))
            || (kind == DroppableObject.Procedure && _definition.Procedures.ContainsKey(key));
    }

    private IEnumerable<ObjectHandle> GetCandidates(ObjectName name, SchemaIdentifier schema)
    {
        if (name.Values.Count == 1 && !_config.SearchPath.Any(item => Handle.GetNamePart(item, _config.NameHandling) == "pg_catalog"))
        {
            yield return ObjectHandle.Create(name, new SchemaIdentifier("pg_catalog", schema.Catalog), _config.NameHandling);
        }
        foreach (ObjectHandle candidate in _config.GetCandidateHandles(name, schema))
        {
            yield return candidate;
        }
    }
}
