using TcfOss.DatabaseManager.Core.DefinitionMapping;
using TcfOss.DatabaseManager.Core.IO;

namespace TcfOss.DatabaseManager.Postgres.App;

public class PgChangeComputer : IComputeChanges
{
    public Task ExecuteAsync(string? outputFilePath, FileExistsAction fileExistsAction = FileExistsAction.Error, CancellationToken cancellationToken = default)
    {
        throw new NotImplementedException("PostgreSQL change computation is not implemented.");
    }
}
