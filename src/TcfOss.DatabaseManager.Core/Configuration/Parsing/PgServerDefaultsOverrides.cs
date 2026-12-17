namespace TcfOss.DatabaseManager.Core.Configuration.Parsing;

public class PgServerDefaultsOverrides
{
    public bool? Float8PassByValue { get; set; }
    public string? TableAccessMethod { get; set; }
    public string? CatalogTablespace { get; set; }
    public string? Tablespace { get; set; }
    public string? DatabaseEncoding { get; set; }
    public string? DatabaseCollation { get; set; }
    public string? DatabaseCharacterType { get; set; }
}
