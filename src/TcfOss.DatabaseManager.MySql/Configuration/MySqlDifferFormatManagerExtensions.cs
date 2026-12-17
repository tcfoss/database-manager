using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.IO;

namespace TcfOss.DatabaseManager.MySql.Configuration;

public static class MySqlDifferFormatManagerExtensions
{
    public static MyAttributeDefaults GetMyAttributeDefaults(this DifferFormatManager manager)
    {
        return manager.AttributeDefaults as MyAttributeDefaults
            ?? throw new InvalidOperationException("MySQL formatting requires MyAttributeDefaults.");
    }
}
