using System.IO.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;

namespace TcfOss.DatabaseManager.Core.Hosting;

public static class CommonServiceRegistration
{
    public static void RegisterCommonServices(this IServiceCollection builder, ConfigBase config, IFileSystem fileSystem)
    {
        builder.AddScoped<ConfigBase>(_ => config);
        builder.AddSingleton(_ => fileSystem);
        builder.AddScoped<IParseText, TextParser>();
        builder.AddSingleton<IWriteFiles, FileWriter>();
        builder.AddSingleton<EnvironmentVariableReaderBase, EnvironmentVariableReader>();
        builder.AddSingleton<SourceManager>();
    }
}
