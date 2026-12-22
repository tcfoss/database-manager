using Microsoft.Extensions.Logging;

using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Core.Tests.DefinitionBuilding;

public class FakeFileLoader<TSchemaMapping>(ConfigWithSchemaMapsBase<TSchemaMapping> config, ILogger<DefinitionFileLoader<TSchemaMapping>> logger, Dictionary<string, string> files) : DefinitionFileLoader<TSchemaMapping>(config, logger)
    where TSchemaMapping : ISchemaMapping
{
    private readonly Dictionary<string, string> _files = files;
    // private readonly List<string> _files = files;
    // private readonly Func<string, string> _getTextFunc = getTextFunc;

    // public FakeFileLoader(ConfigWithSchemaMapsBase<TSchemaMapping> config, ILogger<DefinitionFileLoader<TSchemaMapping>> logger)
    //     : this(config, logger, TestDataFileSystem.Files, TestDataFileSystem.GetText)
    // { }

    protected override IEnumerable<string> GetPathList(string rootDir)
    {
        foreach (var filePath in _files.Keys)
        {
            yield return filePath;
        }
    }

    protected override string LoadText(string filePath)
    {
        return _files[filePath];
    }
}
