using Microsoft.Extensions.Hosting;
using TcfOss.DatabaseManager.Core.Hosting;
using TcfOss.DatabaseManager.Postgres.Configuration;

namespace TcfOss.DatabaseManager.Postgres.Hosting;

public record PgStartResult(IHost host) : StartResultBase(host), IStartResult<PgConfig, PgAppServiceProvider>
{
    public required PgConfig Config { get; init; }
    public required PgAppServiceProvider ServiceProvider { get; init; }
    public bool UsingDefaultConfig { get; init; }
}
