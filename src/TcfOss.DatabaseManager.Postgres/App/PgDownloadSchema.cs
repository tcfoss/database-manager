using System.Text;
using Microsoft.Extensions.Logging;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.App;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseComms;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.App;

public partial class PgDownloadSchema(
    PgConfig config,
    ILogger<PgDownloadSchema> logger,
    ILoadDbDefinition<PgDefinition> dbLoader,
    IWriteFiles fileWriter,
    IParseText textParser,
    IFunctionNameProvider functionNameProvider) : IDownloadSchema
{
    private readonly PgConfig _config = config;
    private readonly ILogger<PgDownloadSchema> _logger = logger;
    private readonly ILoadDbDefinition<PgDefinition> _dbLoader = dbLoader;
    private readonly IWriteFiles _fileWriter = fileWriter;
    private readonly IParseText _textParser = textParser;
    private readonly IFunctionNameProvider _functionNameProvider = functionNameProvider;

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
        using var formatter = new Formatter(_config, _textParser, _functionNameProvider);
        var writer = new SchemaWriter(this, definition, formatContext, formatter);

        foreach ((SchemaIdentifier schemaId, PgSchemaMapping schema) in _config.Schemas)
        {
            s_logSavingSchema(_logger, schemaId, schema.RootPath);
            writer.WriteSchema(schema.RootPath, schemaId);
        }

        foreach (PgCommentTarget target in writer.Comments.Keys)
        {
            s_logUnwrittenComment(_logger, target.ToStatementTarget().ToString());
        }
    }

    private sealed class SchemaWriter(PgDownloadSchema downloader, PgDefinition definition, DifferFormatManager formatContext,
        Formatter formatter)
    {
        private readonly PgDownloadSchema _downloader = downloader;
        private readonly PgDefinition _definition = definition;
        private readonly DifferFormatManager _formatContext = formatContext;
        private readonly Formatter _formatter = formatter;
        private readonly bool _includeSchema = downloader._config.Formatting.ObjectNamePrefixWithSchema;
        private readonly bool _omitDefaults = downloader._config.DifferFormatting.OmitModifiersIfDefault;
        private readonly PgServerDefaults _serverDefaults = downloader._config.ServerDefaults;

        /// <summary>Comments that have not yet been written to an object's file.</summary>
        public Dictionary<PgCommentTarget, string> Comments { get; } = [with(definition.Comments)];

        public void WriteSchema(string rootDir, SchemaIdentifier schemaId)
        {
            WriteFiles(rootDir, "Tables", "table", [.. InSchema(_definition.Tables, schemaId)
                .Select(entry => (entry.Value.Name, GetTableStatements(entry.Key, entry.Value)))]);
            WriteFiles(rootDir, "Views", "view", [.. InSchema(_definition.Views, schemaId)
                .Select(entry => (entry.Value.Name, GetViewStatements(entry.Key, entry.Value)))]);
            WriteFiles(rootDir, "MaterializedViews", "materialized view", [.. InSchema(_definition.MaterializedViews, schemaId)
                .Select(entry => (entry.Value.Name, GetMaterializedViewStatements(entry.Value)))]);
            WriteFiles(rootDir, "Functions", "function", [.. InSchema(_definition.Functions, schemaId)
                .GroupBy(entry => entry.Key.Name, StringComparer.Ordinal)
                .Select(group => (group.First().Value.Name, group.SelectMany(entry => GetFunctionStatements(entry.Value)).ToList()))]);
            WriteFiles(rootDir, "Procedures", "procedure", [.. InSchema(_definition.Procedures, schemaId)
                .GroupBy(entry => entry.Key.Name, StringComparer.Ordinal)
                .Select(group => (group.First().Value.Name, group.SelectMany(entry => GetProcedureStatements(entry.Value)).ToList()))]);
            PgCustomType[] types = [.. InSchema(_definition.CustomTypes, schemaId).Select(entry => entry.Value)];
            WriteFiles(rootDir, "Types", "type", [.. types
                .Where(type => type is not PgCustomType.Domain)
                .Select(type => (type.Name, GetTypeStatements(type)))]);
            WriteFiles(rootDir, "Domains", "domain", [.. types
                .OfType<PgCustomType.Domain>()
                .Select(type => (type.Name, GetTypeStatements(type)))]);
            WriteFiles(rootDir, "Sequences", "sequence", [.. InSchema(_definition.Sequences, schemaId)
                .Select(entry => (entry.Value.Name, GetSequenceStatements(entry.Value)))]);
            WriteFiles(rootDir, "Collations", "collation", [.. InSchema(_definition.Collations, schemaId)
                .Select(entry => (entry.Value.Name, GetCollationStatements(entry.Value)))]);
        }

        private List<Statement> GetTableStatements(ObjectHandle key, PgTable table)
        {
            DifferFormatManager tableContext = _formatContext with { Table = table };
            PgTrigger[] triggers = GetTriggers(key);
            List<Statement> statements = [OmitDefaults(table, table.ToCreateStatement(_includeSchema, tableContext))];
            statements.AddRange(table.ToCreateIndexStatements(_includeSchema, tableContext).Select(OmitDefaults));
            statements.AddRange(table.ToAddIndexConstraintStatements(_includeSchema));
            statements.AddRange(table.ToAttachIndexStatements(_includeSchema));
            AddIfPresent(statements, table.ToAlterStateStatement(_includeSchema));
            statements.AddRange(table.ToCreatePolicyStatements(_includeSchema));
            statements.AddRange(triggers.Select(trigger => trigger.ToCreateStatement(_includeSchema, _formatContext)));

            statements.AddRange(TakeObjectComments(table.Name, PgCommentObjectType.Table));
            statements.AddRange(TakeColumnComments(table.Name, table.Columns.Select(column => column.Name)));
            statements.AddRange(TakeIndexComments(table.Name, GetIndexNames(table)));
            statements.AddRange(TakeTriggerComments(table.Name, triggers));
            return statements;
        }

        private List<Statement> GetViewStatements(ObjectHandle key, PgView view)
        {
            PgTrigger[] triggers = GetTriggers(key);
            List<Statement> statements = [view.ToCreateStatement(_includeSchema, _formatContext)];
            AddIfPresent(statements, view.ToAlterOwnerStatement(_includeSchema));
            statements.AddRange(triggers.Select(trigger => trigger.ToCreateStatement(_includeSchema, _formatContext)));

            statements.AddRange(TakeObjectComments(view.Name, PgCommentObjectType.View));
            statements.AddRange(TakeColumnComments(view.Name, view.OutputColumns));
            statements.AddRange(TakeTriggerComments(view.Name, triggers));
            return statements;
        }

        private List<Statement> GetMaterializedViewStatements(PgMaterializedView view)
        {
            List<Statement> statements = [OmitDefaults(view.ToCreateStatement(_includeSchema, _formatContext))];
            AddIfPresent(statements, view.ToAlterOwnerStatement(_includeSchema));
            statements.AddRange(view.ToCreateIndexStatements(_includeSchema, _formatContext).Select(OmitDefaults));

            statements.AddRange(TakeObjectComments(view.Name, PgCommentObjectType.MaterializedView));
            statements.AddRange(TakeColumnComments(view.Name, view.OutputColumns));
            statements.AddRange(TakeIndexComments(view.Name, view.Indexes.Values.Select(index => index.Name)));
            return statements;
        }

        private List<Statement> GetFunctionStatements(PgStoredFunction function)
        {
            List<Statement> statements = [function.ToCreateStatement(_includeSchema, _formatContext)];
            AddIfPresent(statements, function.ToAlterOwnerStatement(_includeSchema));
            statements.AddRange(TakeRoutineComments(function.Name, function.Identity, PgCommentObjectType.Function));
            return statements;
        }

        private List<Statement> GetProcedureStatements(PgStoredProcedure procedure)
        {
            List<Statement> statements = [procedure.ToCreateStatement(_includeSchema, _formatContext)];
            AddIfPresent(statements, procedure.ToAlterOwnerStatement(_includeSchema));
            statements.AddRange(TakeRoutineComments(procedure.Name, procedure.Identity, PgCommentObjectType.Procedure));
            return statements;
        }

        private List<Statement> GetTypeStatements(PgCustomType type)
        {
            List<Statement> statements = [type.ToCreateStatement(_includeSchema, _formatContext)];
            AddIfPresent(statements, type.ToAlterOwnerStatement(_includeSchema));

            statements.AddRange(TakeObjectComments(type.Name, PgCommentObjectType.Type, PgCommentObjectType.Domain));
            if (type is PgCustomType.Composite composite)
            {
                statements.AddRange(TakeColumnComments(type.Name, composite.Attributes.Select(field => field.Name)));
            }
            return statements;
        }

        private List<Statement> GetSequenceStatements(PgSequence sequence)
        {
            List<Statement> statements = [sequence.ToCreateStatement(_includeSchema, _formatContext)];
            AddIfPresent(statements, sequence.ToAlterOwnerStatement(_includeSchema));
            statements.AddRange(TakeObjectComments(sequence.Name, PgCommentObjectType.Sequence));
            return statements;
        }

        private List<Statement> GetCollationStatements(PgCollation collation)
        {
            List<Statement> statements = [collation.ToCreateStatement(_includeSchema, _formatContext)];
            AddIfPresent(statements, collation.ToAlterOwnerStatement(_includeSchema));
            return statements;
        }

        private PgTrigger[] GetTriggers(ObjectHandle relation)
        {
            if (!_definition.Triggers.TryGetValue(relation, out DatabaseComponentDict<PgTrigger>? triggers))
            {
                return [];
            }
            return [.. triggers.Values.OrderBy(trigger => trigger.Name.Name, StringComparer.Ordinal)];
        }

        private static IEnumerable<Identifier> GetIndexNames(PgTable table)
        {
            foreach (PgIndex index in table.Indexes.Values)
            {
                yield return index.Name;
            }
            if (table.PrimaryKey is { } primaryKey)
            {
                yield return primaryKey.BackingIndex.Name ?? primaryKey.Name;
            }
            foreach (PgTableConstraint.Unique unique in table.UniqueConstraints.Values)
            {
                yield return unique.BackingIndex.Name ?? unique.Name;
            }
            foreach (PgTableConstraint.Exclusion exclusion in table.Exclusions.Values)
            {
                yield return exclusion.BackingIndex.Name ?? exclusion.Name;
            }
        }

        #region Default Omission

        private CreateTable OmitDefaults(PgTable table, CreateTable statement)
        {
            if (!_omitDefaults || statement.PgOptions is not { } options)
            {
                return statement;
            }

            PgTable? parent = table.PartitionOf is { } partitionOf
                && _definition.Tables.TryGetValue(partitionOf.Parent, out PgTable? parentTable) ? parentTable : null;
            bool partitioned = table.PartitionBy != null;
            return statement with
            {
                PgOptions = options with
                {
                    AccessMethod = OmitIfDefault(options.AccessMethod,
                        PgStorageDefaults.GetTableAccessMethod(_serverDefaults, partitioned, parent)),
                    Tablespace = OmitIfDefault(options.Tablespace,
                        PgStorageDefaults.GetTableTablespace(_serverDefaults, partitioned, parent)),
                },
            };
        }

        private CreateMaterializedView OmitDefaults(CreateMaterializedView statement)
        {
            if (!_omitDefaults)
            {
                return statement;
            }
            return statement with
            {
                AccessMethod = OmitIfDefault(statement.AccessMethod, PgStorageDefaults.GetMaterializedViewAccessMethod(_serverDefaults)),
                Tablespace = OmitIfDefault(statement.Tablespace, PgStorageDefaults.GetMaterializedViewTablespace(_serverDefaults)),
            };
        }

        private CreateIndex OmitDefaults(CreateIndex statement)
        {
            if (!_omitDefaults || statement.PgOptions is not { } options)
            {
                return statement;
            }
            return statement with
            {
                PgOptions = options with
                {
                    Tablespace = OmitIfDefault(options.Tablespace, PgStorageDefaults.GetIndexTablespace(_serverDefaults)),
                },
            };
        }

        private static Identifier? OmitIfDefault(Identifier? value, Identifier? defaultValue)
        {
            return value != null && string.Equals(value.Name, defaultValue?.Name, StringComparison.Ordinal) ? null : value;
        }

        #endregion Default Omission

        #region Comments

        private List<CommentOn> TakeObjectComments(ObjectIdentifier name, params PgCommentObjectType[] objectTypes)
        {
            return TakeComments(target => target is PgCommentTarget.DatabaseObject item
                && objectTypes.Contains(item.ObjectType) && SameName(item.Name, name));
        }

        private List<CommentOn> TakeColumnComments(ObjectIdentifier relation, IEnumerable<Identifier> columns)
        {
            return [.. columns.SelectMany(column => TakeComments(target => target is PgCommentTarget.Column item
                && SameName(item.Table, relation) && item.Name.Name == column.Name))];
        }

        private List<CommentOn> TakeIndexComments(ObjectIdentifier relation, IEnumerable<Identifier> indexes)
        {
            return [.. indexes.SelectMany(index => TakeComments(target => target is PgCommentTarget.DatabaseObject item
                && item.ObjectType == PgCommentObjectType.Index && item.Name.Name == index.Name
                && item.Name.Schema.Name == relation.Schema.Name))];
        }

        private List<CommentOn> TakeTriggerComments(ObjectIdentifier relation, IEnumerable<PgTrigger> triggers)
        {
            return [.. triggers.SelectMany(trigger => TakeComments(target => target is PgCommentTarget.Trigger item
                && SameName(item.Table, relation) && item.Name.Name == trigger.Name.Name))];
        }

        private List<CommentOn> TakeRoutineComments(ObjectIdentifier name, ObjectHandle identity, PgCommentObjectType objectType)
        {
            return TakeComments(target => target is PgCommentTarget.Routine item
                && item.ObjectType == objectType && SameName(item.Name, name)
                && identity.Parameters is { } parameters
                && parameters.Equals(PgRoutineIdentityBuilder.GetSignature(item.ArgumentTypes)));
        }

        private List<CommentOn> TakeComments(Func<PgCommentTarget, bool> predicate)
        {
            List<CommentOn> statements = [];
            foreach ((PgCommentTarget target, string text) in Comments.Where(entry => predicate(entry.Key)).ToList())
            {
                Comments.Remove(target);
                statements.Add(new CommentOn(target.ToStatementTarget(), Value.SingleQuotedString.FromDecoded(text)));
            }
            return statements;
        }

        private static bool SameName(ObjectIdentifier left, ObjectIdentifier right)
        {
            return left.Name == right.Name && left.Schema.Name == right.Schema.Name;
        }

        #endregion Comments

        private void WriteFiles(string rootDir, string subdirectory, string objectType,
            IReadOnlyList<(ObjectIdentifier Name, List<Statement> Statements)> files)
        {
            if (files.Count == 0)
            {
                return;
            }

            string dirPath = Path.Combine(rootDir, subdirectory);
            _downloader._fileWriter.CreateDirectory(dirPath);
            foreach ((ObjectIdentifier name, List<Statement> statements) in files)
            {
                string fpath = Path.Combine(dirPath, name.Name + ".sql");
                s_logWritingObject(_downloader._logger, objectType, name, fpath);
                _downloader._fileWriter.WriteTextToFile(fpath, FormatStatements(statements) + Environment.NewLine,
                    FileExistsAction.Overwrite);
            }
        }

        /// <summary>Separates statements with blank lines, keeping consecutive comments on adjacent lines.</summary>
        private string FormatStatements(List<Statement> statements)
        {
            var text = new StringBuilder();
            for (int i = 0; i < statements.Count; i++)
            {
                if (i > 0)
                {
                    text.Append(Environment.NewLine);
                    if (statements[i - 1] is not CommentOn || statements[i] is not CommentOn)
                    {
                        text.Append(Environment.NewLine);
                    }
                }
                text.Append(_formatter.GetFormatted(statements[i]));
            }
            return text.ToString();
        }

        private static IEnumerable<KeyValuePair<ObjectHandle, T>> InSchema<T>(DatabaseObjectDict<T> objects, SchemaIdentifier schemaId)
            where T : IEquatable<T>
        {
            return objects.Where(entry => entry.Key.Schema == schemaId.Name).OrderBy(entry => entry.Key);
        }

        private static void AddIfPresent(List<Statement> statements, Statement? statement)
        {
            if (statement != null)
            {
                statements.Add(statement);
            }
        }
    }

    #region Log Delegates
    [LoggerMessage(EventId = 0, Level = LogLevel.Debug, Message = "Writing {ObjectType} '{ObjectKey}' to '{FilePath}'.")]
    private static partial void s_logWritingObject(ILogger logger, string objectType, ObjectIdentifier objectKey, string filePath);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Beginning definition download to '{RootDirectory}'.")]
    private static partial void s_logBeginningDownload(ILogger logger, string rootDirectory);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Saving schema '{SchemaName}' definition to '{SchemaDir}'.")]
    private static partial void s_logSavingSchema(ILogger logger, string schemaName, string schemaDir);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Comment on {CommentTarget} was not written: its object is not in a downloaded file.")]
    private static partial void s_logUnwrittenComment(ILogger logger, string commentTarget);

    #endregion Log Delegates
}
