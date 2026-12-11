using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgTypeDefaultsResolver(
    PgConfig config,
    PgTypeResolutionManager typeResolver,
    DatabaseObjectDict<PgCustomType> types,
    ComponentNormalizer componentNormalizer,
    SourceManager sources)
{
    private readonly PgConfig _config = config;
    private readonly PgTypeResolutionManager _typeResolver = typeResolver;
    private readonly DatabaseObjectDict<PgCustomType> _types = types;
    private readonly ComponentNormalizer _componentNormalizer = componentNormalizer;
    private readonly SourceManager _sources = sources;

    private readonly Dictionary<ObjectHandle, Metadata> _metadata = [];
    private readonly List<ObjectHandle> _resolving = [];
    private readonly PgExpressionNormalizer _expressionNormalizer = new(config, componentNormalizer);

    public PgColumnStorageMode GetStorage(DataType type)
    {
        return Resolve(type).Storage;
    }

    public bool HasFixedLength(DataType type)
    {
        return Resolve(type).Length is PgInternalTypeLength.Fixed;
    }

    public ObjectName? GetCollation(DataType type, ObjectName? explicitCollation = null)
    {
        return explicitCollation == null
            ? Resolve(type).Collation
            : PgColumnDefaults.GetCollation(type, explicitCollation);
    }

    public bool IsDomain(DataType type)
    {
        return type is PgDataType.Custom custom
            && _types.TryGetValue(ObjectHandle.Create(custom.Name, _config.NameHandling, PgNameScopes.Type), out PgCustomType? declaration)
            && declaration is PgCustomType.Domain;
    }

    public DatabaseObjectDict<PgCustomType> FinalizeTypes()
    {
        var result = new DatabaseObjectDict<PgCustomType>(_config.NameHandling);
        foreach ((ObjectHandle handle, PgCustomType type) in _types)
        {
            Metadata metadata = Resolve(new PgDataType.Custom(type.Name));
            PgCustomType finalized = type switch
            {
                PgCustomType.Base baseType => baseType with
                {
                    Options = baseType.Options with
                    {
                        Like = null,
                        InternalLength = metadata.Length,
                        PassedByValue = metadata.ByValue,
                        Alignment = metadata.Alignment,
                        Storage = metadata.Storage
                    }
                },
                PgCustomType.Domain domain => domain with
                {
                    Collation = _componentNormalizer.NormalizeObjectNameNullable(metadata.Collation),
                    Default = metadata.Default,
                    NormalizedDefault = metadata.Default == null ? null : _expressionNormalizer.NormalizeExpression(metadata.Default)
                },
                PgCustomType.Composite composite => composite with
                {
                    Attributes = composite.Attributes.Map(field => field with
                    {
                        Collation = _componentNormalizer.NormalizeObjectNameNullable(GetCollation(field.DataType, field.Collation))
                    })
                },
                PgCustomType.Range range => range with
                {
                    Collation = _componentNormalizer.NormalizeObjectNameNullable(GetCollation(range.Subtype, range.Collation))
                },
                _ => type
            };
            result.Add(handle, finalized);
        }
        return result;
    }

    private Metadata Resolve(DataType type)
    {
        if (type is PgDataType.Array array)
        {
            Metadata element = Resolve(array.GetBaseDataType());
            return new Metadata(new PgInternalTypeLength.Variable(), false,
                element.Alignment == PgTypeAlignment.Double ? PgTypeAlignment.Double : PgTypeAlignment.Int4,
                PgColumnStorageMode.Extended, element.Collation);
        }
        if (type is not PgDataType.Custom custom)
        {
            return ResolveBuiltIn(type);
        }

        ObjectHandle handle = ObjectHandle.Create(custom.Name, _config.NameHandling, PgNameScopes.Type);
        if (_metadata.TryGetValue(handle, out Metadata? cached))
        {
            return cached;
        }
        int cycleStart = _resolving.IndexOf(handle);
        if (cycleStart >= 0)
        {
            ObjectIdentifier[] cycle = [.. _resolving.Skip(cycleStart).Append(handle).Select(_typeResolver.GetName)];
            throw new SqlSyntaxException.CyclicTypeDependency(cycle, _sources.GetSourceRef(handle));
        }

        _resolving.Add(handle);
        try
        {
            Metadata metadata;
            if (_types.TryGetValue(handle, out PgCustomType? declaration))
            {
                metadata = declaration switch
                {
                    PgCustomType.Base baseType => ResolveBase(baseType),
                    PgCustomType.Domain domain => ResolveDomain(domain),
                    PgCustomType.Enumerated => Fixed(4, true, PgTypeAlignment.Int4),
                    PgCustomType.Composite => Variable(PgTypeAlignment.Double, PgColumnStorageMode.Extended),
                    PgCustomType.Range range => ResolveRange(range),
                    _ => throw new DefensiveGuardException("PostgreSQL type defaults", declaration.GetType())
                };
            }
            else if (_typeResolver.TypeIdentities.TryGetValue(handle, out PgTypeIdentity? identity))
            {
                metadata = identity.Owner == null
                    ? Variable(PgTypeAlignment.Double, PgColumnStorageMode.Extended)
                    : Resolve(new PgDataType.Custom(identity.Owner)) with { Collation = null, Default = null };
            }
            else
            {
                throw new DefensiveGuardException("PostgreSQL type identity", handle.ToString());
            }
            _metadata.Add(handle, metadata);
            return metadata;
        }
        finally
        {
            _resolving.RemoveAt(_resolving.Count - 1);
        }
    }

    private Metadata ResolveBase(PgCustomType.Base type)
    {
        PgBaseTypeOptions options = type.Options;
        Metadata inherited = options.Like == null
            ? Variable(PgTypeAlignment.Int4, PgColumnStorageMode.Plain)
            : Resolve(options.Like);
        Expression? defaultValue = options.Default == null ? null : new Cast(
            new LiteralValue(Value.SingleQuotedString.FromDecoded(options.Default)),
            new DataTypeReference.Named(type.Name.ToObjectName(2)))
        {
            UsePostgresCastSyntax = true
        };
        return new Metadata(options.InternalLength ?? inherited.Length,
            options.PassedByValue ?? inherited.ByValue,
            options.Alignment ?? inherited.Alignment,
            options.Storage ?? inherited.Storage,
            options.Collatable ? PgColumnDefaults.GetCollation(new DataType.Text()) : null,
            defaultValue);
    }

    private Metadata ResolveDomain(PgCustomType.Domain domain)
    {
        Metadata inherited = Resolve(domain.BaseType);
        Expression? defaultValue = domain.Default ?? inherited.Default;
        if (domain.NormalizedDefault is LiteralValue { Value: Value.Null } && !IsDomain(domain.BaseType))
        {
            defaultValue = null;
        }
        return inherited with
        {
            Collation = GetCollation(domain.BaseType, domain.Collation),
            Default = defaultValue
        };
    }

    private Metadata ResolveRange(PgCustomType.Range range)
    {
        Metadata subtype = Resolve(range.Subtype);
        return Variable(subtype.Alignment == PgTypeAlignment.Double ? PgTypeAlignment.Double : PgTypeAlignment.Int4,
            PgColumnStorageMode.Extended);
    }

    private Metadata ResolveBuiltIn(DataType type)
    {
        bool byValue64 = _config.ServerDefaults.Float8PassByValue;
        PgColumnStorageMode storage = PgColumnDefaults.GetStorage(type)
            ?? throw new DefensiveGuardException("PostgreSQL built-in storage", type.GetType());

        Metadata representation = type switch
        {
            DataType.Boolean => Fixed(1, true, PgTypeAlignment.Char),
            PgDataType.PgSmallInt or PgDataType.PgSmallSerial => Fixed(2, true, PgTypeAlignment.Int2),
            DataType.Int or PgDataType.PgSerial or PgDataType.PgReal or PgDataType.PgDate or PgDataType.PgOid => Fixed(4, true, PgTypeAlignment.Int4),
            DataType.BigInt or PgDataType.PgBigSerial or PgDataType.PgDoublePrecision or PgDataType.PgMoney
                or PgDataType.PgTimestamp or PgDataType.PgLsn => Fixed(8, byValue64, PgTypeAlignment.Double),
            PgDataType.PgTime { WithTimeZone: true } => Fixed(12, false, PgTypeAlignment.Double),
            PgDataType.PgTime => Fixed(8, byValue64, PgTypeAlignment.Double),
            PgDataType.PgUuid => Fixed(16, false, PgTypeAlignment.Char),
            PgDataType.PgMacAddr => Fixed(6, false, PgTypeAlignment.Int4),
            PgDataType.PgMacAddr8 => Fixed(8, false, PgTypeAlignment.Int4),
            PgDataType.PgInterval or PgDataType.PgPoint => Fixed(16, false, PgTypeAlignment.Double),
            PgDataType.PgLine or PgDataType.PgCircle => Fixed(24, false, PgTypeAlignment.Double),
            PgDataType.PgLSeg or PgDataType.PgBox => Fixed(32, false, PgTypeAlignment.Double),
            PgDataType.PgPath or PgDataType.PgPolygon or PgDataType.PgSnapshot or PgDataType.PgTxidSnapshot
                or PgDataType.PgTsRange or PgDataType.PgTstzRange or PgDataType.PgInt8Range
                or PgDataType.PgTsMultirange or PgDataType.PgTstzMultirange or PgDataType.PgInt8Multirange
                => Variable(PgTypeAlignment.Double, storage),
            DataType.Text or PgDataType.PgLengthType or PgDataType.PgNumeric or PgDataType.PgInet or PgDataType.PgCidr
                or PgDataType.PgBytea or PgDataType.PgXml or PgDataType.PgJson or PgDataType.PgJsonb
                or PgDataType.PgJsonPath or PgDataType.PgTsVector or PgDataType.PgTsQuery
                or PgDataType.PgInt4Range or PgDataType.PgNumRange or PgDataType.PgDateRange
                or PgDataType.PgInt4Multirange or PgDataType.PgNumMultirange or PgDataType.PgDateMultirange
                => Variable(PgTypeAlignment.Int4, storage),
            _ => throw new DefensiveGuardException("PostgreSQL built-in type defaults", type.GetType())
        };
        return representation with { Collation = PgColumnDefaults.GetCollation(type) };
    }

    private static Metadata Fixed(uint length, bool byValue, PgTypeAlignment alignment)
    {
        return new Metadata(new PgInternalTypeLength.Fixed(length), byValue, alignment, PgColumnStorageMode.Plain);
    }

    private static Metadata Variable(PgTypeAlignment alignment, PgColumnStorageMode storage)
    {
        return new Metadata(new PgInternalTypeLength.Variable(), false, alignment, storage);
    }

    private sealed record Metadata(PgInternalTypeLength Length, bool ByValue, PgTypeAlignment Alignment,
        PgColumnStorageMode Storage, ObjectName? Collation = null, Expression? Default = null);
}
