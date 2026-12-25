using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.MySql.Configuration;
using TcfOss.DatabaseManager.MySql.DatabaseObjects;

namespace TcfOss.DatabaseManager.MySql.DefinitionBuilding;

public partial class MyFsDefinitionLoader(
    MyConfig config,
    IReadSchemaMapFiles fileLoader,
    IParseText textParser,
    SourceManager sourceManager,
    IFunctionNameProvider functionNameProvider,
    ILoggerFactory loggerFactory
) : FsDefinitionLoaderBase<MyDefinitionBuilder, MyDefinition, MyConfig, MySchemaMapping>(
    config,
    fileLoader,
    textParser,
    sourceManager,
    functionNameProvider,
    loggerFactory)
{
    protected override MyDefinitionBuilder GetBuilder(bool relaxed)
    {
        if (relaxed)
        {
            return new MyRelaxedDefinitionBuilder(Config, SourceManager, FunctionNameProvider, LoggerFactory.CreateLogger<MyRelaxedDefinitionBuilder>());
        }
        else
        {
            return new MyDefinitionBuilder(Config, SourceManager, FunctionNameProvider, LoggerFactory.CreateLogger<MyDefinitionBuilder>());
        }
    }

    protected override MyDefinition GetSortedDefinition(MyDefinition definition)
    {
        return DefinitionHelpers.SortDefinition(definition);
    }
}
