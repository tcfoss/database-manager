namespace TcfOss.DatabaseManager.Core.Configuration.Parsing;

public class PgSettings
{
    public string[]? SearchPath { get; set; }
    public PgServerDefaultsOverrides? ServerDefaults { get; set; }
}
