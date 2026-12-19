using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

public class ConstructionHelper(PgConfig config, IReadOnlyDictionary<uint, SchemaEntity> schemas)
{
    private readonly PgConfig _config = config;
    private readonly IReadOnlyDictionary<uint, SchemaEntity> _schemas = schemas;
    private readonly PgLexer _lexer = new();
    private readonly PgParser _parser = new();
    private readonly PgComponentNormalizer _componentNormalizer = new(config);

    public Identifier CreateIdentifier(string name)
    {
        return new Identifier(name, _config.QuoteStyle);
    }

    public ObjectIdentifier CreateObjectIdentifier(string name, uint schemaId)
    {
        return ObjectIdentifier.FromStrings(_config.CatalogName, _schemas[schemaId].Name, name, _config.QuoteStyle);
    }

    public Statement ParseStatement(string sql)
    {
        var state = new ParserState(_parser.Grammar, [.. _lexer.Tokenize(sql)]);
        return _parser.ParseStatement(state);
    }

    public Statement ParseRoutineBody(string sql)
    {
        var state = new ParserState(_parser.Grammar, [.. _lexer.Tokenize(sql)]);
        SqlValueList<Statement> statements = _parser.Parse(state, null);
        Statement[] bodyStatements = [.. statements.Where(statement => statement is not InertOnly)];
        return bodyStatements.Length == 1
            ? bodyStatements[0]
            : throw new InvalidOperationException(
                $"Routine body contains {bodyStatements.Length} top-level statements; expected one.");
    }

    internal Identifier ResolveTablespace(uint tablespaceId, IReadOnlyDictionary<uint, TablespaceEntity> tablespaces)
    {
        return tablespaceId == 0
            ? _config.ServerDefaults.CatalogTablespace
            : CreateIdentifier(GetRequired(tablespaces, tablespaceId, "tablespace").Name);
    }

    internal Identifier ResolveRole(uint roleId, IReadOnlyDictionary<uint, RoleEntity> roles)
    {
        RoleEntity role = GetRequired(roles, roleId, "role");
        string name = role.Name ?? throw new InvalidOperationException($"Role OID {roleId} has no name.");
        return PgDeclarativeAlterBuilder.NormalizeNamedRole(new Identifier(name, QuoteStyle.Ansi), _componentNormalizer)
            ?? throw new InvalidOperationException($"Role OID {roleId} has the reserved name '{name}'.");
    }

    internal static TValue GetRequired<TValue>(
        IReadOnlyDictionary<uint, TValue> dictionary, uint oid, string itemName)
    {
        return dictionary.TryGetValue(oid, out TValue? value)
            ? value
            : throw new InvalidOperationException($"Referenced {itemName} OID {oid} is absent from the snapshot.");
    }
}
