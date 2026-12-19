using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.IO;

namespace TcfOss.DatabaseManager.MySql.Configuration;

public static class MySqlDifferFormatManagerExtensions
{
    public static MyAttributeDefaults GetMyAttributeDefaults(this DifferFormatManager manager)
    {
        return (MyAttributeDefaults)manager.AttributeDefaults;
    }
}
