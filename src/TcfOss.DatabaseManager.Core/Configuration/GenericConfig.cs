namespace TcfOss.DatabaseManager.Core.Configuration;

public record GenericConfig : ConfigWithSchemaMapsBase<SchemaMappingBase>
{
    public GenericAttributeDefaults AttributeDefaults { get; init; } = new();
}
