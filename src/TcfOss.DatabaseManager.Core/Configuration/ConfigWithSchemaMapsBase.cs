using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Core.Configuration;

public record ConfigWithSchemaMapsBase<TSchemaMapping> : ConfigBase
    where TSchemaMapping : ISchemaMapping
{
    public Dictionary<SchemaIdentifier, TSchemaMapping> Schemas { get; init; } = [];
    public override IEnumerable<SchemaIdentifier> SchemaNames => Schemas.Keys;
}
