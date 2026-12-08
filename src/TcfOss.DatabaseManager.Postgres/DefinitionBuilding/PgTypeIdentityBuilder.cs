using System.Text;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgTypeIdentityBuilder(
    PgConfig config,
    Dictionary<ObjectHandle, PgTypeIdentity> identities,
    INormalizeComponents componentNormalizer,
    SourceManager sources)
{
    private readonly Dictionary<ObjectHandle, PgTypeIdentity> _identities = identities;
    private readonly INormalizeComponents _componentNormalizer = componentNormalizer;
    private readonly SourceManager _sources = sources;
    private readonly PgConfig _config = config;

    public ObjectIdentifier AddMultirange(ObjectIdentifier rangeName, CreateType.PgRange statement, SourceRef source)
    {
        ObjectIdentifier name;
        if (statement.MultirangeTypeName != null)
        {
            name = _componentNormalizer.NormalizeObjectIdentifier(
                ObjectIdentifier.FromObjectName(statement.MultirangeTypeName, rangeName.Schema, null));
        }
        else
        {
            int position = rangeName.Name.IndexOf("range", StringComparison.Ordinal);
            string generated = position < 0
                ? ClipName(rangeName.Name, 52) + "_multirange"
                : rangeName.Name.Insert(position, "multi");
            name = MakeName(rangeName, ClipName(generated, 63));
        }
        Add(new PgTypeIdentity(name, new PgDataType.Custom(name), rangeName), source);
        return name;
    }

    public void AddArrays(IReadOnlySet<ObjectHandle> shells)
    {
        foreach ((ObjectHandle handle, PgTypeIdentity identity) in _identities.ToArray())
        {
            if (shells.Contains(handle))
            {
                continue;
            }
            ObjectIdentifier name = MakeName(identity.Name, ClipName("_" + identity.Name.Name, 63));
            Add(new PgTypeIdentity(name, new PgDataType.Array(identity.DataType), identity.Name), _sources.GetSourceRef(handle));
        }
    }

    private ObjectIdentifier MakeName(ObjectIdentifier owner, string name)
    {
        return _componentNormalizer.NormalizeObjectIdentifier(new ObjectIdentifier(name, owner.Schema, QuoteStyle.Ansi));
    }

    private void Add(PgTypeIdentity identity, SourceRef? source)
    {
        ObjectHandle handle = ObjectHandle.Create(identity.Name, _config.NameHandling, PgNameScopes.Type);
        if (_config.TryGetBuiltInType(handle, out _) || !_identities.TryAdd(handle, identity))
        {
            throw new SqlSyntaxException.DuplicateObject(identity.Name, source);
        }
        if (source.HasValue)
        {
            _sources.RegisterObject(handle, source.Value);
        }
    }

    private static string ClipName(string name, int maxBytes)
    {
        int bytes = 0;
        int characters = 0;
        foreach (Rune rune in name.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > maxBytes)
            {
                break;
            }
            bytes += rune.Utf8SequenceLength;
            characters += rune.Utf16SequenceLength;
        }
        return characters == name.Length ? name : name[..characters];
    }
}
