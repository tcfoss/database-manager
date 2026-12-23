using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.Configuration.Parsing;
using TcfOss.DatabaseManager.MySql.Configuration;
using TcfOss.DatabaseManager.MySql.Tests.Fixtures;

namespace TcfOss.DatabaseManager.MySql.Tests.DefinitionMapping;

// ReSharper disable once UnusedMember.Global
public class MyDifferTests : MyDifferTestsBase
{
    protected override SqlDialect Dialect => SqlDialect.MySql;

    protected override MyConfig LoadConfig(Config rawConfig, ILogger logger)
    {
        var otherData = GetOtherData(rawConfig);
        return MyConfigHelpers.GetMyConfigLoader().LoadConfig("/home/username/database", rawConfig, otherData);
    }
}
