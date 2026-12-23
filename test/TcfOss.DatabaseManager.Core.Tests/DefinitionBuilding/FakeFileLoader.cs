using Microsoft.Extensions.Logging;

using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Core.Tests.DefinitionBuilding;

public class FakeFileLoader<TSchemaMapping>(ConfigWithSchemaMapsBase<TSchemaMapping> config, ILogger<DefinitionFileLoader<TSchemaMapping>> logger, Dictionary<string, string> files) : DefinitionFileLoader<TSchemaMapping>(config, logger)
    where TSchemaMapping : ISchemaMapping
{
    private readonly Dictionary<string, string> _files = files;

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
