using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Parsing;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.Lexing;
using TcfOss.DatabaseManager.Postgres.Parsing;

namespace TcfOss.DatabaseManager.Postgres.Tests.DatabaseComms;

public class PgRoutineMappingTests(PgContextFixture fixture) : IClassFixture<PgContextFixture>
{
    private readonly PgContextFixture _fixture = fixture;
    private readonly PgConfig _config = PgTestConfig.GetTestConfig();

    [Fact]
    public async Task MapsFunctionsProceduresAndTheirParsedBodies()
    {
        (PgDbSnapshot snapshot, PgObjectScope scope) = await _fixture.GetLibrarySnapshotAndScopeAsync();

        PgRoutineMappingResult result = new PgRoutineMapper(_config, snapshot, scope).Map();

        Assert.Equal(10, result.Functions.Count);
        Assert.Single(result.Procedures);

        PgStoredFunction search = result.Functions.Values.Single(function => function.Name.Name == "search_available_books");
        Assert.Equal("search_term", search.Parameters[0].Name?.Name);
        Assert.Equal("VARCHAR", search.Parameters[0].DataType.ToSql());
        FunctionReturn.Table tableReturn = Assert.IsType<FunctionReturn.Table>(search.ReturnType);
        Assert.Equal(["book_id", "full_title", "title", "description", "authors", "genres"],
            tableReturn.Columns.Select(column => column.Name.Name));
        PgRoutineBody.StatementBody searchBody = Assert.IsType<PgRoutineBody.StatementBody>(search.Body);
        Assert.IsType<Select>(searchBody.Body);
        Assert.Equal("sql", search.Options?.Language.Name);
        Assert.Equal(PgRoutineVolatility.Stable, search.Options?.Volatility);
        Assert.Equal(1000f, search.Options?.Rows);

        PgStoredFunction standardBody = result.Functions.Values.Single(function => function.Name.Name == "title_similarity");
        Assert.IsType<Return>(standardBody.Body);
        Assert.Equal(PgRoutineVolatility.Immutable, standardBody.Options?.Volatility);

        PgStoredProcedure procedure = Assert.Single(result.Procedures.Values);
        Assert.Equal("refresh_book_rental_totals", procedure.Name.Name);
        Assert.IsType<PgRoutineBody.StatementBody>(procedure.Body);
        Assert.Equal("plpgsql", procedure.Options?.Language.Name);
    }

    [Fact]
    public async Task MapsDefaultsLeakproofAndRoutineSettingsFromCatalogAndDeparsedMetadata()
    {
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        RoutineEntity row = snapshot.RoutinesById.Values.Single(routine => routine.Name == "get_late_charge");
        DeparsedObjectEntity definition = snapshot.DeparsedObjectsByObject[(PgSystemTableIds.Routine, row.RoutineId)];
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Routines =
            [
                .. rows.Routines.Select(routine => routine.RoutineId == row.RoutineId
                    ? Copy(routine, defaultCount: 1, leakproof: true, settings: ["search_path=library_activity"])
                    : routine)
            ],
            Deparsed = snapshot.Deparsed with
            {
                Objects =
                [
                    .. snapshot.Deparsed.Objects.Select(item => item.ObjectId == row.RoutineId
                        ? item with
                        {
                            Definition = definition.Definition.Replace(
                                "p_lateness_rate numeric)",
                                "p_lateness_rate numeric DEFAULT 1)",
                                StringComparison.Ordinal)
                        }
                        : item)
                ]
            }
        });

        PgRoutineMappingResult result = new PgRoutineMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map();
        PgStoredFunction function = result.Functions.Values.Single(item => item.Name.Name == "get_late_charge");

        Assert.NotNull(function.Parameters[1].DefaultExpression);
        Assert.True(function.Options?.Leakproof);
        string sql = function.ToCreateStatement(includeSchema: true).ToSql();
        Assert.Contains("LEAKPROOF", sql, StringComparison.Ordinal);
        var parser = new PgParser();
        CreateFunction parsed = Assert.IsType<CreateFunction>(
            parser.ParseStatement(new ParserState(parser.Grammar, [.. new PgLexer().Tokenize(sql)])));
        Assert.Contains(parsed.PgOptionsBeforeBody!, option => option is PgStatementRoutineOption.Leakproof);
        PgRoutineSetting.ToValues setting = Assert.IsType<PgRoutineSetting.ToValues>(
            Assert.Single(function.Options!.Settings));
        Assert.Equal("search_path", setting.Name.Values[0].Name);
        Assert.Equal("library_activity", Assert.IsType<Value.SingleQuotedString>(Assert.Single(setting.Values)).GetDecodedText());
    }

    [Fact]
    public async Task SkipsAggregateAndWindowRoutinesWithDiagnostics()
    {
        (PgDbSnapshot snapshot, _) = await _fixture.GetLibrarySnapshotAndScopeAsync();
        PgDbRows rows = snapshot.ToRows();
        snapshot = new PgDbSnapshot(rows with
        {
            Routines =
            [
                .. rows.Routines,
                new RoutineEntity
                {
                    RoutineId = 900_001,
                    Name = "user_aggregate",
                    SchemaId = _fixture.SchemaId("library_catalog"),
                    RoutineKind = 'a',
                    InputParameterTypeIds = [],
                    BodySource = ""
                },
                new RoutineEntity
                {
                    RoutineId = 900_002,
                    Name = "user_window",
                    SchemaId = _fixture.SchemaId("library_catalog"),
                    RoutineKind = 'w',
                    InputParameterTypeIds = [],
                    BodySource = ""
                }
            ]
        });

        PgRoutineMappingResult result = new PgRoutineMapper(_config, snapshot, PgContextFixture.CreateLibraryScope(snapshot)).Map();

        Assert.Collection(result.Diagnostics,
            diagnostic => Assert.Equal(("user_aggregate", "aggregate"), (diagnostic.Name.Name, diagnostic.Kind)),
            diagnostic => Assert.Equal(("user_window", "window function"), (diagnostic.Name.Name, diagnostic.Kind)));
    }

    private static RoutineEntity Copy(RoutineEntity routine, short defaultCount, bool leakproof, string[] settings)
    {
        return new RoutineEntity
        {
            RoutineId = routine.RoutineId,
            Name = routine.Name,
            SchemaId = routine.SchemaId,
            OwnerId = routine.OwnerId,
            LanguageId = routine.LanguageId,
            EstimatedCost = routine.EstimatedCost,
            EstimatedRows = routine.EstimatedRows,
            VariadicTypeId = routine.VariadicTypeId,
            SupportFunctionId = routine.SupportFunctionId,
            RoutineKind = routine.RoutineKind,
            SecurityDefiner = routine.SecurityDefiner,
            IsLeakproof = leakproof,
            IsStrict = routine.IsStrict,
            ReturnsSet = routine.ReturnsSet,
            Volatility = routine.Volatility,
            ParallelSafety = routine.ParallelSafety,
            ParameterDefaultCount = defaultCount,
            ReturnTypeId = routine.ReturnTypeId,
            InputParameterTypeIds = routine.InputParameterTypeIds,
            AllParameterTypeIds = routine.AllParameterTypeIds,
            ParameterModes = routine.ParameterModes,
            ParameterNames = routine.ParameterNames,
            TransformTypeIds = routine.TransformTypeIds,
            BodySource = routine.BodySource,
            LibraryName = routine.LibraryName,
            Settings = settings
        };
    }
}
