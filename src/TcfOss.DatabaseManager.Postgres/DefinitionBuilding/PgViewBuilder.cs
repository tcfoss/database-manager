using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

internal sealed class PgViewBuilder(PgConfig config, ComponentNormalizer componentNormalizer)
{
    public PgView Prepare(CreateView statement, ObjectIdentifier name, SourceRef source, out Select comparisonBody)
    {
        if (statement.Definer != null
                || statement.ViewAlgorithm != null
                || statement.SecurityContext != null
                || statement.IfNotExists || statement.MsOptions != null
                || statement.Body.SelectInto != null
                || statement.Body.Body.HasSelectInto()
                || (statement.Recursive
                    && (statement.Columns is not { Count: > 0 } || statement.ViewCheckOption != null)))
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "CREATE VIEW options", source);
        }

        SqlValueList<Identifier>? declaredColumns = statement.Columns?.Map(componentNormalizer.NormalizeSingleIdentifier);
        (comparisonBody, SqlValueList<Identifier> output) = PrepareQuery(statement.Body, declaredColumns, name, source);
        (ViewCheckOptionScope? checkOption, bool barrier, bool invoker) = GetOptions(statement, name, source);
        return new PgView(name, statement.Body)
        {
            OutputColumns = output,
            DeclaredColumns = declaredColumns,
            Recursive = statement.Recursive,
            CheckOption = checkOption,
            SecurityBarrier = barrier,
            SecurityInvoker = invoker,
            DeclaredOptions = statement.PgOptions,
            DeclaredCheckOption = statement.ViewCheckOption
        };
    }

    public PgMaterializedView Prepare(CreateMaterializedView statement, ObjectIdentifier name, SourceRef source, out Select comparisonBody)
    {
        if (statement.Body.SelectInto != null || statement.Body.Body.HasSelectInto())
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "SELECT INTO in CREATE MATERIALIZED VIEW", source);
        }

        SqlValueList<Identifier>? declaredColumns = statement.Columns?.Map(componentNormalizer.NormalizeSingleIdentifier);
        (comparisonBody, SqlValueList<Identifier> output) = PrepareQuery(statement.Body, declaredColumns, name, source);
        var storageParameters = new SortedDictionary<string, ObjectNameKvp>(StringComparer.Ordinal);
        foreach (ObjectNameKvp parameter in statement.StorageParameters ?? [])
        {
            ObjectName parameterName = componentNormalizer.NormalizeObjectName(parameter.Name);
            string key = parameterName.ToSql();
            if (!storageParameters.TryAdd(key, new ObjectNameKvp(parameterName,
                componentNormalizer.NormalizeValue(parameter.Value ?? new Value.Boolean(true)))))
            {
                SourceRef parameterSource = SourceRef.FromIdentifiers(parameter.Name.Values) is { } span
                    ? new SourceRef(source.SourceId, span.Start, span.End) : source;
                throw new SqlSyntaxException.SpecifiedMoreThanOnce(key, "materialized view storage parameters", name, parameterSource);
            }
        }

        return new PgMaterializedView(name, statement.Body)
        {
            OutputColumns = output,
            DeclaredColumns = declaredColumns,
            AccessMethod = componentNormalizer.NormalizeSingleIdentifier(statement.AccessMethod ?? config.ServerDefaults.TableAccessMethod),
            Tablespace = componentNormalizer.NormalizeSingleIdentifier(statement.Tablespace
                ?? config.ServerDefaults.Tablespace ?? config.ServerDefaults.CatalogTablespace),
            StorageParameters = [.. storageParameters.Values],
            WithData = statement.WithData ?? true
        };
    }

    private (Select Query, SqlValueList<Identifier> Columns) PrepareQuery(Select query,
        SqlValueList<Identifier>? declaredColumns, ObjectIdentifier name, SourceRef source)
    {
        var output = new SqlValueList<Identifier>();
        var uniqueNames = new HashSet<string>(StringComparer.Ordinal);
        (SelectBody body, _) = PrepareOutput(query.Body, namesOutput: true);
        return (query with { Body = body }, output);

        (SelectBody Body, int Width) PrepareOutput(SelectBody term, bool namesOutput)
        {
            switch (term)
            {
                case SelectBody.SetOperation set:
                    (SelectBody left, int leftWidth) = PrepareOutput(set.Left, namesOutput);
                    (SelectBody right, int rightWidth) = PrepareOutput(set.Right, namesOutput: false);
                    if (leftWidth != rightWidth)
                    {
                        throw new DefinitionException.ViewQueryColumnCount(name, source);
                    }
                    return (set with { Left = left, Right = right }, leftWidth);

                case SelectBody.Nested nested:
                    (SelectBody inner, int width) = PrepareOutput(nested.Query.Body, namesOutput);
                    return (nested with { Query = nested.Query with { Body = inner } }, width);

                case SelectBody.ValuesQuery values:
                    int valueWidth = values.Values.Rows.FirstOrDefault()?.Count ?? 0;
                    if (values.Values.Rows.Any(row => row.Count != valueWidth))
                    {
                        throw new DefinitionException.ViewQueryColumnCount(name, source);
                    }
                    if (namesOutput)
                    {
                        CheckDeclaredWidth(valueWidth);
                        for (int index = 0; index < valueWidth; index++)
                        {
                            AddColumn(index, null, source);
                        }
                    }
                    return (term, valueWidth);

                case SelectBody.SimpleSelectQuery select:
                    if (namesOutput)
                    {
                        CheckDeclaredWidth(select.Query.Selections.Count);
                    }
                    var selections = new SqlValueList<SimpleSelectItem>();
                    foreach (SimpleSelectItem item in select.Query.Selections)
                    {
                        SourceRef itemSource = item.Meta is { Start: int start, End: int end }
                            ? new SourceRef(source.SourceId, start, end) : source;

                        (Expression expression, Identifier? alias) = item switch
                        {
                            SimpleSelectItem.ExpressionWithAlias aliasItem => (aliasItem.Expression, aliasItem.Alias),
                            SimpleSelectItem.UnnamedExpression unnamed => (unnamed.Expression, unnamed.Expression switch
                            {
                                SingleIdentifier single => single.Identifier,
                                CompoundIdentifier compound => compound.Identifiers.LastOrDefault(),
                                _ => null
                            }),
                            SimpleSelectItem.Wildcard or SimpleSelectItem.QualifiedWildcard =>
                                throw new DefinitionException.ViewSelectWildcard(name, itemSource),
                            _ => throw new DefinitionException.ViewSelectUnexpectedItem(name.ToString(), item, itemSource)
                        };

                        if (expression is Wildcard or QualifiedWildcard)
                        {
                            throw new DefinitionException.ViewSelectWildcard(name, itemSource);
                        }

                        if (namesOutput)
                        {
                            Identifier column = AddColumn(selections.Count, alias, itemSource);
                            selections.Add(new SimpleSelectItem.ExpressionWithAlias(expression, alias ?? column) { Meta = item.Meta });
                        }
                        else
                        {
                            selections.Add(item);
                        }
                    }

                    return (select with { Query = select.Query with { Selections = selections } }, selections.Count);

                default:
                    throw new DefensiveGuardException("view query term", term.GetType());
            }
        }

        void CheckDeclaredWidth(int width)
        {
            if (declaredColumns is { Count: var count } && count > width)
            {
                throw new DefinitionException.ViewOutputColumnCount(name, count, width, source);
            }
        }

        Identifier AddColumn(int index, Identifier? alias, SourceRef itemSource)
        {
            Identifier column = declaredColumns != null && index < declaredColumns.Count ? declaredColumns[index]
                : alias == null ? throw new DefinitionException.ViewSelectWithoutAlias(name, itemSource)
                : componentNormalizer.NormalizeSingleIdentifier(alias);

            if (!uniqueNames.Add(column.Name))
            {
                SourceRef duplicateSource = column.Source is { } span
                    ? new SourceRef(source.SourceId, span.Start, span.End)
                    : itemSource;
                throw new DefinitionException.ViewNonUniqueSelectionName(name.ToString(), column.Name, duplicateSource);
            }
            output.Add(column);
            return column;
        }
    }

    public PgView Normalize(PgView view, Select comparisonBody, IEnumerable<PseudoTable> relations, SourceRef source)
    {
        return view with
        {
            NormalizedBody = NormalizeQuery(view.Name, view.OutputColumns, comparisonBody, relations, source,
                view.Recursive ? view.ToPseudoTable() : null)
        };
    }

    public PgMaterializedView Normalize(PgMaterializedView view, Select comparisonBody, IEnumerable<PseudoTable> relations, SourceRef source)
    {
        return view with { NormalizedBody = NormalizeQuery(view.Name, view.OutputColumns, comparisonBody, relations, source) };
    }

    private Select NormalizeQuery(ObjectIdentifier name, SqlValueList<Identifier> outputColumns, Select comparisonBody,
        IEnumerable<PseudoTable> relations, SourceRef source, PseudoTable? recursiveSource = null)
    {
        string[] searchPath = [.. config.SearchPath.Select(schema => Handle.GetNamePart(schema, config.NameHandling))];
        if (!searchPath.Contains("pg_catalog", StringComparer.Ordinal))
        {
            searchPath = ["pg_catalog", .. searchPath];
        }

        var context = new PseudoTableSet(name.Schema, relations, searchPath: searchPath);
        if (recursiveSource != null)
        {
            context.AddExternalSource(name.Name, recursiveSource);
        }

        var normalizer = new PgExpressionNormalizer(config, componentNormalizer);
        Select normalized = normalizer.NormalizeSelect(comparisonBody, name.Schema, context, name, source);
        return normalized with { Body = ApplyOutputNames(normalized.Body) };

        SelectBody ApplyOutputNames(SelectBody body)
        {
            return body switch
            {
                SelectBody.Nested nested => nested with { Query = nested.Query with { Body = ApplyOutputNames(nested.Query.Body) } },
                SelectBody.SetOperation set => set with { Left = ApplyOutputNames(set.Left) },
                SelectBody.SimpleSelectQuery select => select with
                {
                    Query = select.Query with
                    {
                        Selections = [.. select.Query.Selections.Select((selection, index) =>
                            selection is SimpleSelectItem.ExpressionWithAlias alias
                                ? alias with { Alias = outputColumns[index] } : selection)]
                    }
                },
                _ => body
            };
        }
    }

    private (ViewCheckOptionScope? CheckOption, bool Barrier, bool Invoker) GetOptions(CreateView statement, ObjectIdentifier view, SourceRef source)
    {
        bool barrier = false;
        bool invoker = false;
        ViewCheckOptionScope? check = null;

        foreach (ObjectNameKvp option in statement.PgOptions ?? [])
        {
            string name = option.Name.Values.Count == 1
                ? Handle.GetNamePart(option.Name.Values[0], config.NameHandling)
                : option.Name.ToString();

            SourceRef optionSource = SourceRef.FromIdentifiers(option.Name.Values) is { } span
                ? new SourceRef(source.SourceId, span.Start, span.End)
                : source;

            switch (name)
            {
                case "security_barrier":
                    barrier = ReadBoolean(option.Value, name, optionSource);
                    break;
                case "security_invoker":
                    invoker = ReadBoolean(option.Value, name, optionSource);
                    break;
                case "check_option":
                    check = (option.Value as Value.SingleQuotedString)?.GetDecodedText() switch
                    {
                        "local" => ViewCheckOptionScope.Local,
                        "cascaded" => ViewCheckOptionScope.Cascaded,
                        _ => throw new DefinitionException.ViewInvalidOptionValue(view, name, optionSource)
                    };
                    break;
                default:
                    throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"view option {name}", optionSource);
            }
        }

        check = statement.ViewCheckOption switch
        {
            null => check,
            ViewCheckOption.Specified specified => specified.Scope,
            ViewCheckOption.Unspecified => ViewCheckOptionScope.Cascaded,
            _ => throw new DefensiveGuardException("view check option", statement.ViewCheckOption.GetType())
        };
        return (check, barrier, invoker);

        bool ReadBoolean(Value? value, string option, SourceRef optionSource)
        {
            return value switch
            {
                null => true,
                Value.Boolean boolean => boolean.Value,
                Value.StringBasedValue text => (value is Value.SingleQuotedString quoted ? quoted.GetDecodedText() : text.Value)
                    .ToUpperInvariant() switch
                {
                    "TRUE" or "TRU" or "TR" or "T" or "YES" or "YE" or "Y" or "ON" or "1" => true,
                    "FALSE" or "FALS" or "FAL" or "FA" or "F" or "NO" or "N" or "OFF" or "OF" or "0" => false,
                    _ => throw new DefinitionException.ViewInvalidOptionValue(view, option, optionSource)
                },
                _ => throw new DefinitionException.ViewInvalidOptionValue(view, option, optionSource)
            };
        }
    }
}
