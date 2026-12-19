using Npgsql;

namespace TcfOss.DatabaseManager.Postgres.Configuration;

public sealed record PgDatabaseCredentials
{
    public required string Hostname { get; init; }
    public required int Port { get; init; }
    public required string Username { get; init; }
    public string? Password { get; init; }
    public required int ConnectionTimeout { get; init; }
    public required SslMode SslMode { get; init; }
    public required string DatabaseName { get; init; }

    public string ConnectionString => new NpgsqlConnectionStringBuilder
    {
        Host = Hostname,
        Port = Port,
        Username = Username,
        Password = Password,
        Timeout = ConnectionTimeout,
        SslMode = SslMode,
        Database = DatabaseName
    }.ConnectionString;
}
