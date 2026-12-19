using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseComms;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.App;

public partial class PgDownloadSchema(PgConfig config, ILogger<PgDownloadSchema> logger, ILoadDbDefinition<PgDefinition> dbLoader) : IDownloadSchema
{
    private readonly PgConfig _config = config;
    private readonly ILogger<PgDownloadSchema> _logger = logger;
    private readonly ILoadDbDefinition<PgDefinition> _dbLoader = dbLoader;

    public async Task ExecuteAsync()
    {
        s_logBeginningDownload(_logger, _config.ProjectDirectory);

        PgDefinition definition = await _dbLoader.LoadDefinitionAsync();

        var formatContext = new DifferFormatManager()
        {
            QuoteStyle = _config.QuoteStyle,
            AttributeDefaults = _config.AttributeDefaults,
            Formatting = _config.DifferFormatting,
        };

        foreach ((SchemaIdentifier schemaId, PgSchemaMapping schema) in _config.Schemas)
        {
            s_logSavingSchema(_logger, schemaId, schema.RootPath);

            WriteTables(schema.RootPath, definition, schemaId, formatContext);
        }
    }

    private void WriteTables(string rootDir, PgDefinition definition, SchemaIdentifier schemaId, DifferFormatManager formatContext)
    {
        foreach ((ObjectHandle objectKey, PgTable table) in definition.Tables.Where(x => x.Key.Schema == schemaId.Name).OrderBy(x => x.Key.Name))
        {
            string dirPath = Path.Combine(rootDir, "Tables");
            Directory.CreateDirectory(dirPath);

            string fpath = Path.Combine(dirPath, objectKey.Name + ".sql");

            DifferFormatManager subFormatContext = formatContext with { Table = table };

            s_logWritingObject(_logger, "table", objectKey, fpath);
            CreateTable stmt = table.ToCreateStatement(_config.Formatting.ObjectNamePrefixWithSchema, subFormatContext);

            using var fout = new StreamWriter(fpath);

            fout.WriteLine($"CREATE TABLE {stmt.Name.ToSql()}");
            fout.WriteLine("(");
            int i = 0;
            foreach (StatementColumn col in stmt.Columns)
            {
                fout.Write($"    {col.ToSql()}");
                if (i < stmt.Columns.Count - 1 || stmt.Constraints.Count > 0)
                {
                    fout.WriteLine(",");
                }
                else
                {
                    fout.WriteLine();
                }
                i++;
            }
            fout.WriteLine("    " + stmt.Constraints.ToSqlDelimited(",\n    "));
            fout.WriteLine(")");
            if (stmt.TableOptions.Count > 0)
            {
                fout.WriteLine($" {stmt.TableOptions.ToSqlDelimited(" ")}");
            }

            fout.WriteLine(";");
            fout.WriteLine();
        }
    }

    #region Log Delegates
    [LoggerMessage(EventId = 0, Level = LogLevel.Debug, Message = "Writing {ObjectType} '{ObjectKey}' to '{FilePath}'.")]
    private static partial void s_logWritingObject(ILogger logger, string objectType, ObjectHandle objectKey, string filePath);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Beginning definition download to '{RootDirectory}'.")]
    private static partial void s_logBeginningDownload(ILogger logger, string rootDirectory);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Saving schema '{SchemaName}' definition to '{SchemaDir}'.")]
    private static partial void s_logSavingSchema(ILogger logger, string schemaName, string schemaDir);

    #endregion Log Delegates
}
