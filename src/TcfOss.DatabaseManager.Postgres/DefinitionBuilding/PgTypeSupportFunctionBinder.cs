using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

internal sealed class PgTypeSupportFunctionBinder(PgConfig config, PgTypeDefaultsResolver defaults, SourceManager sources,
    DatabaseObjectDict<PgStoredFunction> functions, DatabaseObjectDict<PgStoredProcedure> procedures)
{
    private static readonly DataType s_cstring = new PgDataType.PseudoType(PgPseudoType.CString);
    private static readonly DataType s_internal = new PgDataType.PseudoType(PgPseudoType.Internal);
    private static readonly DataType s_int = new DataType.Int();
    private static readonly DataType s_oid = new PgDataType.PgOid();
    private static readonly DataType s_float8 = new PgDataType.PgDoublePrecision();
    private static readonly DataType s_bool = new DataType.Boolean();
    private static readonly DataType s_cstringArray = new PgDataType.Array(s_cstring);
    private static readonly Dictionary<ObjectHandle, DataType> s_builtIns = GetBuiltIns();

    private readonly PgConfig _config = config;
    private readonly PgTypeDefaultsResolver _defaults = defaults;
    private readonly SourceManager _sources = sources;
    private readonly DatabaseObjectDict<PgStoredFunction> _functions = functions;
    private readonly DatabaseObjectDict<PgStoredProcedure> _procedures = procedures;

    public void Bind(DatabaseObjectDict<PgCustomType> types)
    {
        foreach (ObjectHandle key in types.Keys)
        {
            PgCustomType type = types[key];
            SourceRef? source = _sources.GetSourceRef(key);
            types[key] = type switch
            {
                PgCustomType.Base baseType => baseType with { Options = BindBase(baseType, source) },
                PgCustomType.Range range => range with
                {
                    Canonical = BindCanonical(range, source),
                    SubtypeDiff = BindOptional(range.SubtypeDiff, range.Name, source, s_float8, [range.Subtype, range.Subtype])
                },
                _ => type
            };
        }
    }

    private PgTypeSupportFunction? BindCanonical(PgCustomType.Range range, SourceRef? source)
    {
        var type = new PgDataType.Custom(range.Name);
        return BindOptional(range.Canonical, range.Name, source, type, [type]);
    }

    private PgBaseTypeOptions BindBase(PgCustomType.Base type, SourceRef? source)
    {
        PgBaseTypeOptions options = type.Options;
        var typeRef = new PgDataType.Custom(type.Name);
        PgTypeSupportFunction? subscript = options.Subscript;
        if (subscript == null && options.Element is { } element)
        {
            if (options.InternalLength is not PgInternalTypeLength.Fixed { Value: > 0 }
                || options.PassedByValue != false || !_defaults.HasFixedLength(element))
            {
                throw new SqlSyntaxException.ElementTypeRequiresSubscript(type.Name, source);
            }
            // This is an engine-selected identity, not a name resolved through search_path.
            subscript = CreateReference(new ObjectHandle(type.Name.Schema.Catalog.Name, "pg_catalog", "raw_array_subscript_handler",
                Parameters: PgRoutineIdentityBuilder.GetSignature([s_internal])), type.Name);
        }
        else
        {
            subscript = BindOptional(subscript, type.Name, source, s_internal, [s_internal]);
        }

        return options with
        {
            Input = BindFunction(options.Input, type.Name, source, typeRef, [s_cstring], [s_cstring, s_oid, s_int]),
            Output = BindFunction(options.Output, type.Name, source, s_cstring, [typeRef]),
            Receive = BindOptional(options.Receive, type.Name, source, typeRef, [s_internal], [s_internal, s_oid, s_int]),
            Send = BindOptional(options.Send, type.Name, source, new PgDataType.PgBytea(), [typeRef]),
            TypmodIn = BindOptional(options.TypmodIn, type.Name, source, s_int, [s_cstringArray]),
            TypmodOut = BindOptional(options.TypmodOut, type.Name, source, s_cstring, [s_int]),
            Analyze = BindOptional(options.Analyze, type.Name, source, s_bool, [s_internal]),
            Subscript = subscript
        };
    }

    private PgTypeSupportFunction? BindOptional(PgTypeSupportFunction? reference, ObjectIdentifier owner, SourceRef? source,
        DataType resultType, DataType[] inputs, DataType[]? alternative = null)
    {
        return reference == null ? null : BindFunction(reference, owner, source, resultType, inputs, alternative);
    }

    private PgTypeSupportFunction BindFunction(PgTypeSupportFunction reference, ObjectIdentifier owner, SourceRef? source,
        DataType resultType, DataType[] inputs, DataType[]? alternative = null)
    {
        SourceRef? location = reference.Name.Source is { } nameSource && source is { } declarationSource
            ? nameSource with { SourceId = declarationSource.SourceId }
            : source;

        ValueArray<string> signature = PgRoutineIdentityBuilder.GetSignature(inputs);
        (ObjectHandle Handle, DataType? Result)? match = FindFunction(reference.Name, owner.Schema, signature);

        if (alternative != null && FindFunction(reference.Name, owner.Schema, PgRoutineIdentityBuilder.GetSignature(alternative)) is { } other)
        {
            if (match != null)
            {
                throw new SqlSyntaxException.AmbiguousTypeSupportFunction(reference.Name.ToSql(), location);
            }
            match = other;
        }
        if (match is not { } found)
        {
            throw new SqlSyntaxException.TypeSupportFunctionNotFound(reference.Name.ToSql(), string.Join(", ", signature), location);
        }
        if (found.Result == null
            || !PgRoutineIdentityBuilder.GetSignature([found.Result]).Equals(PgRoutineIdentityBuilder.GetSignature([resultType])))
        {
            throw new SqlSyntaxException.InvalidTypeSupportFunctionResult(found.Handle.ToString(), resultType, location);
        }
        return CreateReference(found.Handle, owner);
    }

    private (ObjectHandle Handle, DataType? Result)? FindFunction(ObjectName name, SchemaIdentifier schema, ValueArray<string> signature)
    {
        IEnumerable<ObjectHandle> candidates = _config.GetCandidateHandles(name, schema);
        if (name.Values.Count == 1
            && !_config.SearchPath.Any(item => Handle.GetNamePart(item, _config.NameHandling) == "pg_catalog"))
        {
            candidates = candidates.Prepend(ObjectHandle.Create(name, new SchemaIdentifier("pg_catalog", schema.Catalog), _config.NameHandling));
        }
        foreach (ObjectHandle candidate in candidates)
        {
            ObjectHandle key = candidate with { Parameters = signature };
            if (_functions.TryGetValue(key, out PgStoredFunction? function))
            {
                return (key, function.ReturnType switch
                {
                    FunctionReturn.DataTypeReturn result => result.DataType,
                    FunctionReturn.PseudoType result => new PgDataType.PseudoType(result.Type),
                    _ => null
                });
            }
            if (_procedures.ContainsKey(key))
            {
                return null;
            }
            if (key.Catalog == _config.CatalogName && s_builtIns.TryGetValue(key with { Catalog = "" }, out DataType? builtIn))
            {
                return (key, builtIn);
            }
        }
        return null;
    }

    private static PgTypeSupportFunction CreateReference(ObjectHandle handle, ObjectIdentifier owner)
    {
        var name = ObjectIdentifier.FromStrings(handle.Catalog, handle.Schema, handle.Name, QuoteStyle.Ansi);
        return new PgTypeSupportFunction(name.ToObjectName(handle.Catalog == owner.Schema.Catalog.Name ? 2 : 3), handle.Parameters);
    }

    private static Dictionary<ObjectHandle, DataType> GetBuiltIns()
    {
        var result = new Dictionary<ObjectHandle, DataType>();
        foreach ((string name, string subtype) in new (string, string)[]
        {
            ("int4range", "int4"), ("int8range", "int8"), ("numrange", "numeric"), ("daterange", "date"),
            ("tsrange", "timestamp"), ("tstzrange", "timestamptz")
        })
        {
            DataType type = PgBuiltInTypes.ByCatalogName[subtype];
            Add(name + "_subdiff", s_float8, type, type);
        }
        foreach (string name in new[] { "bpchar", "varchar", "time", "timetz", "timestamp", "timestamptz", "interval", "bit", "varbit", "numeric" })
        {
            Add(name + "typmodin", s_int, s_cstringArray);
            Add(name + "typmodout", s_cstring, s_int);
        }
        foreach (string name in new[] { "array", "ts", "range", "multirange" })
        {
            Add(name + "_typanalyze", s_bool, s_internal);
        }
        Add("raw_array_subscript_handler", s_internal, s_internal);
        Add("jsonb_subscript_handler", s_internal, s_internal);
        return result;

        void Add(string name, DataType resultType, params DataType[] inputs)
        {
            result.Add(new ObjectHandle("", "pg_catalog", name, Parameters: PgRoutineIdentityBuilder.GetSignature(inputs)), resultType);
        }
    }
}
